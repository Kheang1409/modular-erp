using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Organization;
using Erp.Abstractions.Persistence;
using Erp.Abstractions.Observability;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Trace;

namespace Erp.Modules.Crm;

public interface IActivityService
{
    Task<IReadOnlyList<ActivityDto>> ListAsync(Guid? leadId, Guid? opportunityId, CancellationToken token);
    Task<ActivityDto> CreateAsync(ActivityRequest request, CancellationToken token);
    Task<ActivityDto> SetCompletedAsync(Guid id, string concurrencyStamp, bool completed, CancellationToken token);
}

public sealed class ActivityService(CrmDbContext database, ITenantContext tenant, ICompanyContext company,
    ICompanyUserDirectory users, IClock clock, IAuditLogWriter audit, IHttpContextAccessor http,
    IBusinessTransactionCoordinator transactions, ILogger<ActivityService> logger) : IActivityService
{
    public async Task<IReadOnlyList<ActivityDto>> ListAsync(Guid? leadId, Guid? opportunityId, CancellationToken token)
    { ValidateParent(leadId, opportunityId); return await database.Activities.AsNoTracking().Where(x => x.LeadId == leadId && x.OpportunityId == opportunityId).OrderByDescending(x => x.CreatedAtUtc).Select(x => Dto(x)).ToListAsync(token); }
    public async Task<ActivityDto> CreateAsync(ActivityRequest request, CancellationToken token)
    {
        using var activity = ActivitySources.Crm.StartActivity("crm.activity.create", ActivityKind.Internal);
        try
        {
            ValidateParent(request.LeadId, request.OpportunityId); var subject = string.IsNullOrWhiteSpace(request.Subject) ? null : request.Subject.Trim();
            if (subject is null || subject.Length > 200) throw Validation("subject", "Subject is required and cannot exceed 200 characters.");
            if (request.Details?.Length > 4000) throw Validation("details", "Details cannot exceed 4,000 characters.");
            await using var transaction = await transactions.BeginAsync(database, token);
            var txDb = transaction.GetEnlistedContext<CrmDbContext>();
            if (request.AssignedUserId is not null && await users.FindAsync(request.AssignedUserId.Value, token) is null) throw Validation("assignedUserId", "Assigned user is not a member of the active company.");
            if (request.LeadId is not null && !await txDb.Leads.AnyAsync(x => x.Id == request.LeadId, token)) throw Validation("leadId", "Lead was not found.");
            if (request.OpportunityId is not null && !await txDb.Opportunities.AnyAsync(x => x.Id == request.OpportunityId, token)) throw Validation("opportunityId", "Opportunity was not found.");
            var crmActivity = new CrmActivity
            {
                Id = Guid.NewGuid(),
                TenantId = Tenant(),
                CompanyId = Company(),
                LeadId = request.LeadId,
                OpportunityId = request.OpportunityId,
                Type = request.Type,
                Subject = subject,
                Details = string.IsNullOrWhiteSpace(request.Details) ? null : request.Details.Trim(),
                DueAtUtc = request.DueAtUtc,
                AssignedUserId = request.AssignedUserId,
                CreatedAtUtc = clock.UtcNow,
                CreatedBy = User(),
                ConcurrencyStamp = Stamp()
            };
            txDb.Activities.Add(crmActivity); await SaveAsync(txDb, token); await WriteAudit("crm.activity.created", crmActivity, token);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.activity_id", crmActivity.Id.ToString());
            activity?.SetTag("erp.lead_id", crmActivity.LeadId?.ToString() ?? "");
            activity?.SetTag("erp.opportunity_id", crmActivity.OpportunityId?.ToString() ?? "");

            CrmLog.ActivityCreated(logger, crmActivity.Id);
            CrmMetrics.ActivitiesCreated.Add(1);
            var result = Dto(crmActivity);
            await transaction.CommitAsync(token);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<ActivityDto> SetCompletedAsync(Guid id, string concurrencyStamp, bool completed, CancellationToken token)
    {
        using var activity = ActivitySources.Crm.StartActivity("crm.activity.complete", ActivityKind.Internal);
        try
        {
            await using var transaction = await transactions.BeginAsync(database, token);
            var txDb = transaction.GetEnlistedContext<CrmDbContext>();
            var crmActivity = await txDb.Activities.SingleOrDefaultAsync(x => x.Id == id, token) ?? throw new KeyNotFoundException();
            if (!StringComparer.Ordinal.Equals(crmActivity.ConcurrencyStamp, concurrencyStamp)) throw new LeadConcurrencyException();
            crmActivity.CompletedAtUtc = completed ? clock.UtcNow : null; crmActivity.ConcurrencyStamp = Stamp();
            try { await SaveAsync(txDb, token); } catch (DbUpdateConcurrencyException) { throw new LeadConcurrencyException(); }
            await WriteAudit(completed ? "crm.activity.completed" : "crm.activity.reopened", crmActivity, token);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.activity_id", crmActivity.Id.ToString());
            activity?.SetTag("erp.completed", completed);

            if (completed)
            {
                CrmLog.ActivityCompleted(logger, crmActivity.Id, User());
                CrmMetrics.ActivitiesCompleted.Add(1);
            }
            var result = Dto(crmActivity);
            await transaction.CommitAsync(token);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    private static async Task SaveAsync(CrmDbContext txDb, CancellationToken token) { try { await txDb.SaveChangesAsync(token); } catch (DbUpdateConcurrencyException) { throw new LeadConcurrencyException(); } }
    private async Task WriteAudit(string action, CrmActivity value, CancellationToken token) { audit.Append(new(action, "CrmActivity", value.Id.ToString(), null, null, JsonSerializer.Serialize(Dto(value)))); await audit.FlushAsync(token); }
    internal static void ValidateParent(Guid? leadId, Guid? opportunityId) { if (leadId.HasValue == opportunityId.HasValue) throw Validation("parent", "Exactly one leadId or opportunityId is required."); }
    private Guid Tenant() => tenant.TenantId?.Value ?? throw new InvalidOperationException("An active tenant is required."); private Guid Company() => company.CompanyId?.Value ?? throw new InvalidOperationException("An active company is required.");
    private Guid? User() => Guid.TryParse(http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null; private static string Stamp() => Guid.NewGuid().ToString("N");
    private static ActivityDto Dto(CrmActivity x) => new(x.Id, x.LeadId, x.OpportunityId, x.Type, x.Subject, x.Details, x.DueAtUtc, x.CompletedAtUtc, x.AssignedUserId, x.CreatedAtUtc, x.ConcurrencyStamp);
    private static LeadValidationException Validation(string key, string message) => new(new Dictionary<string, string[]> { [key] = [message] });
}
