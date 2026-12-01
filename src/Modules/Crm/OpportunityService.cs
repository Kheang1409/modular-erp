using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Organization;
using Erp.Abstractions.Persistence;
using Erp.Abstractions.Observability;
using Erp.Modules.Contacts.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;
using static Microsoft.EntityFrameworkCore.EF;

namespace Erp.Modules.Crm;

public interface IOpportunityService
{
    Task<IReadOnlyList<PipelineStageDto>> GetStagesAsync(bool includeInactive, CancellationToken token);
    Task<PipelineStageDto> SaveStageAsync(Guid? id, PipelineStageRequest request, CancellationToken token);
    Task<OpportunityPage> SearchAsync(OpportunityQuery query, CancellationToken token);
    Task<OpportunityDto?> GetAsync(Guid id, CancellationToken token);
    Task<OpportunityDto> CreateAsync(OpportunityRequest request, CancellationToken token);
    Task<OpportunityDto> UpdateAsync(Guid id, OpportunityRequest request, CancellationToken token);
    Task<OpportunityDto> MoveAsync(Guid id, OpportunityStageRequest request, CancellationToken token);
    Task<OpportunityDto> AssignAsync(Guid id, OpportunityAssignmentRequest request, CancellationToken token);
    Task<OpportunityDto> SetArchivedAsync(Guid id, string concurrencyStamp, bool archived, CancellationToken token);
}

public sealed class OpportunityService(CrmDbContext database, ITenantContext tenant, ICompanyContext company,
    IContactDirectory contacts, ICompanyUserDirectory users, IClock clock, IAuditLogWriter audit, IHttpContextAccessor http,
    IBusinessTransactionCoordinator transactions, ILogger<OpportunityService> logger) : IOpportunityService
{
    // Compiled queries for hot search paths (MED-05) - base entity queries
    private static readonly Func<CrmDbContext, Guid, Guid, bool, IQueryable<Opportunity>> CompiledSearchAllBase =
        CompileQuery((CrmDbContext db, Guid tenantId, Guid companyId, bool includeArchived) =>
            db.Opportunities.AsNoTracking()
                .Where(o => o.TenantId == tenantId && o.CompanyId == companyId && (includeArchived || !o.IsArchived))
                .OrderByDescending(o => o.UpdatedAtUtc).ThenBy(o => o.Id));

    private static readonly Func<CrmDbContext, Guid, Guid, bool, OpportunityState, IQueryable<Opportunity>> CompiledSearchByStateBase =
        CompileQuery((CrmDbContext db, Guid tenantId, Guid companyId, bool includeArchived, OpportunityState state) =>
            db.Opportunities.AsNoTracking()
                .Where(o => o.TenantId == tenantId && o.CompanyId == companyId && (includeArchived || !o.IsArchived) && o.State == state)
                .OrderByDescending(o => o.UpdatedAtUtc).ThenBy(o => o.Id));

    private static readonly Func<CrmDbContext, Guid, Guid, bool, Guid, IQueryable<Opportunity>> CompiledSearchByStageBase =
        CompileQuery((CrmDbContext db, Guid tenantId, Guid companyId, bool includeArchived, Guid stageId) =>
            db.Opportunities.AsNoTracking()
                .Where(o => o.TenantId == tenantId && o.CompanyId == companyId && (includeArchived || !o.IsArchived) && o.StageId == stageId)
                .OrderByDescending(o => o.UpdatedAtUtc).ThenBy(o => o.Id));

    private static readonly Func<CrmDbContext, Guid, Guid, bool, Guid, IQueryable<Opportunity>> CompiledSearchByAssignedUserBase =
        CompileQuery((CrmDbContext db, Guid tenantId, Guid companyId, bool includeArchived, Guid assignedUserId) =>
            db.Opportunities.AsNoTracking()
                .Where(o => o.TenantId == tenantId && o.CompanyId == companyId && (includeArchived || !o.IsArchived) && o.AssignedUserId == assignedUserId)
                .OrderByDescending(o => o.UpdatedAtUtc).ThenBy(o => o.Id));

    private static readonly Func<CrmDbContext, Guid, Guid, bool, OpportunityState, Guid, IQueryable<Opportunity>> CompiledSearchByStateAndStageBase =
        CompileQuery((CrmDbContext db, Guid tenantId, Guid companyId, bool includeArchived, OpportunityState state, Guid stageId) =>
            db.Opportunities.AsNoTracking()
                .Where(o => o.TenantId == tenantId && o.CompanyId == companyId && (includeArchived || !o.IsArchived) && o.State == state && o.StageId == stageId)
                .OrderByDescending(o => o.UpdatedAtUtc).ThenBy(o => o.Id));

    private static readonly Func<CrmDbContext, Guid, Guid, bool, OpportunityState, Guid, IQueryable<Opportunity>> CompiledSearchByStateAndAssignedUserBase =
        CompileQuery((CrmDbContext db, Guid tenantId, Guid companyId, bool includeArchived, OpportunityState state, Guid assignedUserId) =>
            db.Opportunities.AsNoTracking()
                .Where(o => o.TenantId == tenantId && o.CompanyId == companyId && (includeArchived || !o.IsArchived) && o.State == state && o.AssignedUserId == assignedUserId)
                .OrderByDescending(o => o.UpdatedAtUtc).ThenBy(o => o.Id));

    private static readonly Func<CrmDbContext, Guid, Guid, bool, Guid, Guid, IQueryable<Opportunity>> CompiledSearchByStageAndAssignedUserBase =
        CompileQuery((CrmDbContext db, Guid tenantId, Guid companyId, bool includeArchived, Guid stageId, Guid assignedUserId) =>
            db.Opportunities.AsNoTracking()
                .Where(o => o.TenantId == tenantId && o.CompanyId == companyId && (includeArchived || !o.IsArchived) && o.StageId == stageId && o.AssignedUserId == assignedUserId)
                .OrderByDescending(o => o.UpdatedAtUtc).ThenBy(o => o.Id));

    private static readonly Func<CrmDbContext, Guid, Guid, bool, OpportunityState, Guid, Guid, IQueryable<Opportunity>> CompiledSearchByStateAndStageAndAssignedUserBase =
        CompileQuery((CrmDbContext db, Guid tenantId, Guid companyId, bool includeArchived, OpportunityState state, Guid stageId, Guid assignedUserId) =>
            db.Opportunities.AsNoTracking()
                .Where(o => o.TenantId == tenantId && o.CompanyId == companyId && (includeArchived || !o.IsArchived) && o.State == state && o.StageId == stageId && o.AssignedUserId == assignedUserId)
                .OrderByDescending(o => o.UpdatedAtUtc).ThenBy(o => o.Id));

    public async Task<IReadOnlyList<PipelineStageDto>> GetStagesAsync(bool includeInactive, CancellationToken token) =>
        await database.PipelineStages.AsNoTracking().Where(x => includeInactive || x.IsActive).OrderBy(x => x.Sequence)
            .Select(x => StageDto(x)).ToListAsync(token);

    public async Task<PipelineStageDto> SaveStageAsync(Guid? id, PipelineStageRequest request, CancellationToken token)
    {
        using var activity = ActivitySources.Crm.StartActivity("crm.stage.save", ActivityKind.Internal);
        try
        {
            var value = ValidateStage(request, id.HasValue);
            await using var transaction = await transactions.BeginAsync(database, token);
            var txDb = transaction.GetEnlistedContext<CrmDbContext>();
            PipelineStage stage;
            if (id is null) { stage = new() { Id = Guid.NewGuid(), TenantId = Tenant(), CompanyId = Company(), Name = value.Name!, ConcurrencyStamp = Stamp() }; txDb.PipelineStages.Add(stage); }
            else { stage = await txDb.PipelineStages.SingleOrDefaultAsync(x => x.Id == id, token) ?? throw new KeyNotFoundException(); Check(stage.ConcurrencyStamp, value.ConcurrencyStamp!); }
            stage.Name = value.Name!; stage.Sequence = value.Sequence; stage.DefaultProbability = value.DefaultProbability;
            stage.IsWon = value.IsWon; stage.IsLost = value.IsLost; stage.IsActive = value.IsActive; stage.ConcurrencyStamp = Stamp();
            await Save(txDb, token); await Audit(id is null ? "crm.stage.created" : "crm.stage.updated", "PipelineStage", stage.Id, stage, token);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.stage_id", stage.Id.ToString());
            activity?.SetTag("erp.is_new", id is null);

            if (id is null)
            {
                CrmLog.StageCreated(logger, stage.Id);
                CrmMetrics.StagesCreated.Add(1);
            }
            else
            {
                CrmLog.StageUpdated(logger, stage.Id, User());
                CrmMetrics.StagesUpdated.Add(1);
            }
            var result = StageDto(stage);
            await transaction.CommitAsync(token);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public async Task<OpportunityPage> SearchAsync(OpportunityQuery query, CancellationToken token)
    {
        if (query.Page < 1 || query.PageSize is < 1 or > 100) throw Validation("page", "Invalid page or page size.");

        var tenantId = Tenant();
        var companyId = Company();
        var includeArchived = query.IncludeArchived;

        // Use compiled query for base filtering, then apply search and sorting
        IQueryable<Opportunity> source;

        if (query.State is not null && query.StageId is not null && query.AssignedUserId is not null)
        {
            source = CompiledSearchByStateAndStageAndAssignedUserBase(database, tenantId, companyId, includeArchived, query.State.Value, query.StageId.Value, query.AssignedUserId.Value);
        }
        else if (query.State is not null && query.StageId is not null)
        {
            source = CompiledSearchByStateAndStageBase(database, tenantId, companyId, includeArchived, query.State.Value, query.StageId.Value);
        }
        else if (query.State is not null && query.AssignedUserId is not null)
        {
            source = CompiledSearchByStateAndAssignedUserBase(database, tenantId, companyId, includeArchived, query.State.Value, query.AssignedUserId.Value);
        }
        else if (query.StageId is not null && query.AssignedUserId is not null)
        {
            source = CompiledSearchByStageAndAssignedUserBase(database, tenantId, companyId, includeArchived, query.StageId.Value, query.AssignedUserId.Value);
        }
        else if (query.State is not null)
        {
            source = CompiledSearchByStateBase(database, tenantId, companyId, includeArchived, query.State.Value);
        }
        else if (query.StageId is not null)
        {
            source = CompiledSearchByStageBase(database, tenantId, companyId, includeArchived, query.StageId.Value);
        }
        else if (query.AssignedUserId is not null)
        {
            source = CompiledSearchByAssignedUserBase(database, tenantId, companyId, includeArchived, query.AssignedUserId.Value);
        }
        else
        {
            source = CompiledSearchAllBase(database, tenantId, companyId, includeArchived);
        }

        // Apply search filter (cannot be compiled due to dynamic search term)
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var search = query.Search.Trim();
            source = source.Where(x => EF.Functions.ILike(x.Title, $"%{search}%"));
        }

        var total = await source.CountAsync(token);

        var sort = query.Sort?.ToLowerInvariant() ?? "updatedAt";
        var descending = query.Descending;
        source = (sort, descending) switch
        {
            ("updatedAt", true) => source.OrderByDescending(x => x.UpdatedAtUtc),
            ("updatedAt", false) => source.OrderBy(x => x.UpdatedAtUtc),
            ("createdAt", true) => source.OrderByDescending(x => x.CreatedAtUtc),
            ("createdAt", false) => source.OrderBy(x => x.CreatedAtUtc),
            ("title", true) => source.OrderByDescending(x => x.Title),
            ("title", false) => source.OrderBy(x => x.Title),
            ("expectedRevenue", true) => source.OrderByDescending(x => x.ExpectedRevenue),
            ("expectedRevenue", false) => source.OrderBy(x => x.ExpectedRevenue),
            ("probability", true) => source.OrderByDescending(x => x.Probability),
            ("probability", false) => source.OrderBy(x => x.Probability),
            ("plannedCloseDate", true) => source.OrderByDescending(x => x.PlannedCloseDate ?? DateOnly.MinValue),
            ("plannedCloseDate", false) => source.OrderBy(x => x.PlannedCloseDate ?? DateOnly.MaxValue),
            _ => source.OrderByDescending(x => x.UpdatedAtUtc)
        };

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 100);

        var items = await source.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(token);
        return new(page, pageSize, total, await Map(items, token));
    }
    public async Task<OpportunityDto?> GetAsync(Guid id, CancellationToken token)
    { var item = await database.Opportunities.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token); return item is null ? null : (await Map([item], token))[0]; }

    public async Task<OpportunityDto> CreateAsync(OpportunityRequest request, CancellationToken token)
    {
        using var activity = ActivitySources.Crm.StartActivity("crm.opportunity.create", ActivityKind.Internal);
        try
        {
            var value = ValidateOpportunity(request, false);
            await using var transaction = await transactions.BeginAsync(database, token);
            var txDb = transaction.GetEnlistedContext<CrmDbContext>();
            var stage = await ActiveStage(txDb, value.StageId, token); EnsureOpen(stage);
            var contact = await Contact(txDb, value.ContactId, token); var now = clock.UtcNow;
            var item = new Opportunity
            {
                Id = Guid.NewGuid(),
                TenantId = Tenant(),
                CompanyId = Company(),
                Title = value.Title!,
                ContactId = value.ContactId,
                StageId = stage.Id,
                ExpectedRevenue = value.ExpectedRevenue,
                Probability = stage.DefaultProbability,
                AssignedUserId = null,
                PlannedCloseDate = value.PlannedCloseDate,
                Notes = value.Notes,
                State = OpportunityState.Open,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                CreatedBy = User(),
                UpdatedBy = User(),
                ConcurrencyStamp = Stamp()
            };
            txDb.Opportunities.Add(item); await Save(txDb, token); await Audit("crm.opportunity.created", "Opportunity", item.Id, item, token);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.opportunity_id", item.Id.ToString());
            activity?.SetTag("erp.stage_id", stage.Id.ToString());
            activity?.SetTag("erp.expected_revenue", item.ExpectedRevenue);

            CrmLog.OpportunityCreated(logger, item.Id);
            CrmMetrics.OpportunitiesCreated.Add(1);
            CrmMetrics.OpportunityExpectedRevenue.Record((double)item.ExpectedRevenue);
            var result = Dto(item, stage, contact?.DisplayName);
            await transaction.CommitAsync(token);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<OpportunityDto> UpdateAsync(Guid id, OpportunityRequest request, CancellationToken token)
    {
        using var activity = ActivitySources.Crm.StartActivity("crm.opportunity.update", ActivityKind.Internal);
        try
        {
            var value = ValidateOpportunity(request, true);
            await using var transaction = await transactions.BeginAsync(database, token);
            var txDb = transaction.GetEnlistedContext<CrmDbContext>();
            var item = await Find(txDb, id, token); Check(item.ConcurrencyStamp, value.ConcurrencyStamp!);
            if (item.State != OpportunityState.Open) throw Validation("state", "Won or lost opportunities cannot be edited.");
            var stage = await ActiveStage(txDb, value.StageId, token); EnsureOpen(stage); var contact = await Contact(txDb, value.ContactId, token);
            item.Title = value.Title!; item.ContactId = value.ContactId; item.StageId = stage.Id; item.ExpectedRevenue = value.ExpectedRevenue;
            item.Probability = stage.DefaultProbability; item.PlannedCloseDate = value.PlannedCloseDate; item.Notes = value.Notes; Touch(item);
            await Save(txDb, token); await Audit("crm.opportunity.updated", "Opportunity", item.Id, item, token);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.opportunity_id", item.Id.ToString());
            activity?.SetTag("erp.stage_id", stage.Id.ToString());

            CrmLog.OpportunityUpdated(logger, item.Id, User());
            CrmMetrics.OpportunitiesUpdated.Add(1);
            var result = Dto(item, stage, contact?.DisplayName);
            await transaction.CommitAsync(token);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<OpportunityDto> MoveAsync(Guid id, OpportunityStageRequest request, CancellationToken token)
    {
        using var activity = ActivitySources.Crm.StartActivity("crm.opportunity.move", ActivityKind.Internal);
        try
        {
            await using var transaction = await transactions.BeginAsync(database, token);
            var txDb = transaction.GetEnlistedContext<CrmDbContext>();
            var item = await Find(txDb, id, token); Check(item.ConcurrencyStamp, request.ConcurrencyStamp); var stage = await ActiveStage(txDb, request.StageId, token);
            if (item.State == OpportunityState.Won) throw Validation("state", "Won opportunities are terminal.");
            if (item.State == OpportunityState.Lost && (stage.IsWon || stage.IsLost)) throw Validation("state", "Lost opportunities must reopen through an open stage.");
            if (stage.IsLost && string.IsNullOrWhiteSpace(request.LostReason)) throw Validation("lostReason", "A lost reason is required.");
            item.StageId = stage.Id; item.State = stage.IsWon ? OpportunityState.Won : stage.IsLost ? OpportunityState.Lost : OpportunityState.Open;
            item.Probability = stage.IsWon ? 100 : stage.IsLost ? 0 : stage.DefaultProbability; item.LostReason = stage.IsLost ? request.LostReason!.Trim() : null; Touch(item);
            await Save(txDb, token); await Audit($"crm.opportunity.{item.State.ToString().ToLowerInvariant()}", "Opportunity", item.Id, item, token);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.opportunity_id", item.Id.ToString());
            activity?.SetTag("erp.stage_id", stage.Id.ToString());
            activity?.SetTag("erp.new_state", item.State.ToString());

            CrmLog.OpportunityMoved(logger, item.Id, stage.Name, User());
            CrmMetrics.OpportunitiesMoved.Add(1);
            if (item.State == OpportunityState.Won)
            {
                CrmLog.OpportunityWon(logger, item.Id, User());
                CrmMetrics.OpportunitiesWon.Add(1);
            }
            else if (item.State == OpportunityState.Lost)
            {
                CrmLog.OpportunityLost(logger, item.Id, User(), request.LostReason!.Trim());
                CrmMetrics.OpportunitiesLost.Add(1);
            }
            var result = Dto(item, stage, null);
            await transaction.CommitAsync(token);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<OpportunityDto> AssignAsync(Guid id, OpportunityAssignmentRequest request, CancellationToken token)
    {
        using var activity = ActivitySources.Crm.StartActivity("crm.opportunity.assign", ActivityKind.Internal);
        try
        {
            await using var transaction = await transactions.BeginAsync(database, token);
            var txDb = transaction.GetEnlistedContext<CrmDbContext>();
            await Assignee(txDb, request.AssignedUserId, token);
            var item = await Find(txDb, id, token); Check(item.ConcurrencyStamp, request.ConcurrencyStamp);
            item.AssignedUserId = request.AssignedUserId; Touch(item);
            await Save(txDb, token); await Audit("crm.opportunity.assigned", "Opportunity", item.Id, item, token);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.opportunity_id", item.Id.ToString());
            activity?.SetTag("erp.assigned_user_id", request.AssignedUserId.ToString());

            CrmLog.OpportunityAssigned(logger, item.Id, request.AssignedUserId, User());
            CrmMetrics.OpportunitiesAssigned.Add(1);
            var stage = await ActiveStage(txDb, item.StageId, token);
            var result = Dto(item, stage, null);
            await transaction.CommitAsync(token);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<OpportunityDto> SetArchivedAsync(Guid id, string concurrencyStamp, bool archived, CancellationToken token)
    {
        using var activity = ActivitySources.Crm.StartActivity("crm.opportunity.archive", ActivityKind.Internal);
        try
        {
            await using var transaction = await transactions.BeginAsync(database, token);
            var txDb = transaction.GetEnlistedContext<CrmDbContext>();
            var item = await Find(txDb, id, token); Check(item.ConcurrencyStamp, concurrencyStamp);
            item.IsArchived = archived; Touch(item);
            await Save(txDb, token); await Audit(archived ? "crm.opportunity.archived" : "crm.opportunity.reactivated", "Opportunity", item.Id, item, token);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.opportunity_id", item.Id.ToString());
            activity?.SetTag("erp.archived", archived);

            if (archived)
            {
                CrmLog.OpportunityArchived(logger, item.Id, User());
                CrmMetrics.OpportunitiesArchived.Add(1);
            }
            else
            {
                CrmLog.OpportunityReactivated(logger, item.Id, User());
                CrmMetrics.OpportunitiesReactivated.Add(1);
            }
            var stage = await ActiveStage(txDb, item.StageId, token);
            var result = Dto(item, stage, null);
            await transaction.CommitAsync(token);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    internal static PipelineStageRequest ValidateStage(PipelineStageRequest value, bool stampRequired)
    { var name = string.IsNullOrWhiteSpace(value.Name) ? null : value.Name.Trim(); var errors = new Dictionary<string, string[]>(); if (name is null || name.Length > 100) errors["name"] = ["Name is required and cannot exceed 100 characters."]; if (value.Sequence < 0) errors["sequence"] = ["Sequence cannot be negative."]; if (value.DefaultProbability is < 0 or > 100) errors["defaultProbability"] = ["Probability must be between 0 and 100."]; if (value.IsWon && value.IsLost) errors["terminal"] = ["A stage cannot be both won and lost."]; if (stampRequired && string.IsNullOrWhiteSpace(value.ConcurrencyStamp)) errors["concurrencyStamp"] = ["Concurrency stamp is required."]; if (errors.Count > 0) throw new LeadValidationException(errors); return value with { Name = name }; }
    private static OpportunityRequest ValidateOpportunity(OpportunityRequest value, bool stampRequired)
    { var title = string.IsNullOrWhiteSpace(value.Title) ? null : value.Title.Trim(); var errors = new Dictionary<string, string[]>(); if (title is null || title.Length > 200) errors["title"] = ["Title is required."]; if (value.ExpectedRevenue < 0) errors["expectedRevenue"] = ["Expected revenue cannot be negative."]; if (stampRequired && string.IsNullOrWhiteSpace(value.ConcurrencyStamp)) errors["concurrencyStamp"] = ["Concurrency stamp is required."]; if (errors.Count > 0) throw new LeadValidationException(errors); return value with { Title = title, Notes = string.IsNullOrWhiteSpace(value.Notes) ? null : value.Notes.Trim() }; }
    private async Task<IReadOnlyList<OpportunityDto>> Map(IReadOnlyList<Opportunity> items, CancellationToken token) { var stages = await database.PipelineStages.AsNoTracking().Where(x => items.Select(i => i.StageId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, token); var contactIds = items.Where(x => x.ContactId.HasValue).Select(x => x.ContactId!.Value).Distinct().ToArray(); var refs = await contacts.FindAsync(contactIds, token); return items.Select(x => Dto(x, stages[x.StageId], refs.GetValueOrDefault(x.ContactId ?? Guid.Empty)?.DisplayName)).ToList(); }
    private async Task<ContactReference?> Contact(CrmDbContext txDb, Guid? id, CancellationToken token) { if (id is null) return null; var value = await contacts.FindAsync(id.Value, token) ?? throw Validation("contactId", "Contact was not found in the active company."); if (value.IsArchived) throw Validation("contactId", "Archived contacts cannot be assigned."); return value; }
    private async Task Assignee(CrmDbContext txDb, Guid? id, CancellationToken token) { if (id is not null && await users.FindAsync(id.Value, token) is null) throw Validation("assignedUserId", "Assigned user is not a member of the active company."); }
    private static async Task<PipelineStage> ActiveStage(CrmDbContext txDb, Guid id, CancellationToken token) =>
        await txDb.PipelineStages.SingleOrDefaultAsync(x => x.Id == id && x.IsActive, token) ?? throw Validation("stageId", "An active stage is required.");
    private static async Task<Opportunity> Find(CrmDbContext txDb, Guid id, CancellationToken token) =>
        await txDb.Opportunities.SingleOrDefaultAsync(x => x.Id == id, token) ?? throw new KeyNotFoundException();
    private static void EnsureOpen(PipelineStage stage) { if (stage.IsWon || stage.IsLost) throw Validation("stageId", "An open stage is required."); }
    private void Touch(Opportunity item) { item.UpdatedAtUtc = clock.UtcNow; item.UpdatedBy = User(); item.ConcurrencyStamp = Stamp(); }
    private static async Task Save(CrmDbContext txDb, CancellationToken token) { try { await txDb.SaveChangesAsync(token); } catch (DbUpdateConcurrencyException) { throw new LeadConcurrencyException(); } catch (DbUpdateException) { throw Validation("conflict", "The stage name or sequence already exists."); } }
    private async Task Audit(string action, string type, Guid id, object after, CancellationToken token) { audit.Append(new(action, type, id.ToString(), null, null, JsonSerializer.Serialize(after))); await audit.FlushAsync(token); }
    private Guid Tenant() => tenant.TenantId?.Value ?? throw new InvalidOperationException("An active tenant is required."); private Guid Company() => company.CompanyId?.Value ?? throw new InvalidOperationException("An active company is required.");
    private Guid? User() => Guid.TryParse(http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null; private static string Stamp() => Guid.NewGuid().ToString("N"); private static void Check(string actual, string expected) { if (!StringComparer.Ordinal.Equals(actual, expected)) throw new LeadConcurrencyException(); }
    private static PipelineStageDto StageDto(PipelineStage x) => new(x.Id, x.Name, x.Sequence, x.DefaultProbability, x.IsWon, x.IsLost, x.IsActive, x.ConcurrencyStamp);
    private static OpportunityDto Dto(Opportunity x, PipelineStage stage, string? contact) => new(x.Id, x.SourceLeadId, x.ContactId, contact, x.StageId, stage.Name, x.Title, x.ExpectedRevenue, x.Probability, x.AssignedUserId, x.PlannedCloseDate, x.State, x.LostReason, x.Notes, x.IsArchived, x.CreatedAtUtc, x.UpdatedAtUtc, x.ConcurrencyStamp);
    private static LeadValidationException Validation(string key, string message) => new(new Dictionary<string, string[]> { [key] = [message] });
}
