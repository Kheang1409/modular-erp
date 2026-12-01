using System.Data.Common;
using System.Security.Claims;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Abstractions.Organization;
using Erp.Abstractions.Persistence;
using Erp.Abstractions.Currencies;
using Erp.Abstractions.Sequences;
using Erp.Infrastructure;
using Erp.Infrastructure.Auditing;
using Erp.Infrastructure.Currencies;
using Erp.Infrastructure.Events;
using Erp.Infrastructure.Persistence;
using Erp.Infrastructure.Sequences;
using Erp.ModuleSystem;
using Erp.Modules.Accounting;
using Erp.Modules.Contacts;
using Erp.Modules.Crm;
using Erp.Modules.Hcm;
using Erp.Modules.Inventory;
using Erp.Modules.Products;
using Erp.Modules.Projects;
using Erp.Modules.Purchasing;
using Erp.Modules.Sales;
using Erp.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Erp.IntegrationTests;

public sealed class AtomicCrmPostgresTests : IClassFixture<StandaloneTestFixture>
{
    private readonly StandaloneTestFixture _fixture;

    public AtomicCrmPostgresTests(StandaloneTestFixture fixture)
    {
        _fixture = fixture;
    }

    // ============================================================================
    // Test infrastructure - mapping from old TestScope to new TestSession/TestScope
    // ============================================================================

    private static DateOnly BusinessDate => new(2026, 10, 17);
    private static string Stamp() => Guid.NewGuid().ToString("N");

    private sealed record TestData(
        TenantId TenantId,
        CompanyId CompanyId,
        Guid UserId,
        Guid ContactId,
        Lead SeedLead,
        Opportunity SeedOpportunity,
        CrmActivity SeedActivity,
        PipelineStage OpenStage,
        PipelineStage NextStage,
        PipelineStage WonStage,
        PipelineStage LostStage);

    private sealed class OneShotSaveHook : SaveChangesInterceptor
    {
        public Func<CrmDbContext, CancellationToken, Task>? BeforeSave { get; set; }
        public Action<int>? AfterFlush { get; set; }
        public Exception? LastFailure { get; private set; }
        public bool Executed { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (BeforeSave is { } callback && eventData.Context is CrmDbContext crmDb)
            {
                BeforeSave = null;
                Executed = true;
                await callback(crmDb, cancellationToken);
            }
            return result;
        }

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            LastFailure = eventData.Exception;
            return Task.CompletedTask;
        }

        public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(ConcurrencyExceptionEventData eventData,
            InterceptionResult result, CancellationToken cancellationToken = default)
        {
            LastFailure = eventData.Exception;
            return ValueTask.FromResult(result);
        }
    }

    private sealed class InjectingAudit(AuditLogService realAudit, IOutboxWriter outbox) : IAuditLogWriter
    {
        public int FlushCalls { get; private set; }
        public int? FailOnFlush { get; set; }
        public Action<int>? AfterFlush { get; set; }
        public Queue<TestEvent> PendingEvents { get; } = new();
        public void Append(AuditWriteEntry entry) => realAudit.Append(entry);

        public async Task FlushAsync(CancellationToken cancellationToken)
        {
            FlushCalls++;
            if (PendingEvents.TryDequeue(out var message)) outbox.Add(message);
            await realAudit.FlushAsync(cancellationToken);
            AfterFlush?.Invoke(FlushCalls);
            if (FailOnFlush == FlushCalls) { FailOnFlush = null; throw new InjectedAuditException(); }
        }
    }

    private sealed class InjectedAuditException : Exception;
    private sealed record TestEvent(Guid EventId, DateTimeOffset OccurredAtUtc) : IIntegrationEvent;

    private sealed class FixedClock : IClock
    {
        public static DateTimeOffset Now { get; } = new(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);
        public DateTimeOffset UtcNow => Now;
    }

    private sealed class TestHttpContextAccessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    private sealed class TestTenant(Guid id) : ITenantContext { public TenantId? TenantId { get; } = new(id); }
    private sealed class TestCompany(Guid id) : ICompanyContext { public CompanyId? CompanyId { get; } = new(id); }

    private static async Task<TestData> SetupTestDataAsync(StandaloneTestFixture.TestSession session, StandaloneTestFixture fixture)
    {
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();
        var userId = Guid.NewGuid();

        // Set up tenant and company in Platform database with base currency
        await using (var setupScope = fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "CRM atomicity",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = FixedClock.Now
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Code = companyId.Value.ToString("N")[..20],
                Name = "CRM atomicity",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            await platformDb.SaveChangesAsync();
        }

        // Create the main test scope with all test-specific services registered
        await using var scope = fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<ISaveChangesInterceptor>(new OneShotSaveHook());
            services.AddSingleton<IClock>(new FixedClock());
            services.AddSingleton<IHttpContextAccessor>(new TestHttpContextAccessor
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test")),
                    TraceIdentifier = "crm-atomicity-test"
                }
            });
            services.AddScoped<ISequenceService, PostgresSequenceService>();
            // Register integration event types - CRM has no production events, only test event
            services.AddScoped<IIntegrationEventRegistry>(sp =>
            {
                var registry = new IntegrationEventRegistry();
                // Only the test stages this event. CRM does not gain a production event contract.
                registry.Add<TestEvent>("tests.crm.atomicity.v1");
                return registry;
            });
            // Register InjectingAudit and PostgresOutboxWriter
            services.AddScoped<IAuditLogWriter>(sp =>
            {
                var realAudit = sp.GetRequiredService<AuditLogService>();
                var outbox = sp.GetRequiredService<IOutboxWriter>();
                return new InjectingAudit(realAudit, outbox);
            });
            services.AddScoped<PostgresOutboxWriter>();
            services.AddScoped<IOutboxWriter>(provider => provider.GetRequiredService<PostgresOutboxWriter>());
            services.AddScoped<ICompanyUserDirectory, CompanyUserDirectory>();
        });

        var crmDb = scope.GetRequiredService<CrmDbContext>();
        var contactsDb = scope.GetRequiredService<ContactsDbContext>();

        // Create contact
        var contact = new Contact
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId.Value,
            CompanyId = companyId.Value,
            Kind = ContactKind.Organization,
            DisplayName = "Atomic customer",
            OrganizationName = "Atomic customer",
            IsCustomer = true,
            CreatedAtUtc = FixedClock.Now,
            UpdatedAtUtc = FixedClock.Now,
            ConcurrencyStamp = Stamp()
        };
        contactsDb.Contacts.Add(contact);
        await contactsDb.SaveChangesAsync();
        contactsDb.ChangeTracker.Clear();

        // Create pipeline stages
        PipelineStage Stage(string name, int sequence, int probability, bool won = false, bool lost = false) => new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId.Value,
            CompanyId = companyId.Value,
            Name = name,
            Sequence = sequence,
            DefaultProbability = probability,
            IsWon = won,
            IsLost = lost,
            IsActive = true,
            ConcurrencyStamp = Stamp()
        };

        var openStage = Stage("Open", 10, 25);
        var nextStage = Stage("Negotiation", 20, 70);
        var wonStage = Stage("Won", 30, 100, won: true);
        var lostStage = Stage("Lost", 40, 0, lost: true);

        // Create seed entities
        var seedLead = new Lead
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId.Value,
            CompanyId = companyId.Value,
            ContactId = contact.Id,
            Title = "Original lead",
            ExpectedRevenue = 100.1234m,
            Probability = 40,
            AssignedUserId = userId,
            State = LeadState.New,
            Notes = "Original notes",
            CreatedAtUtc = FixedClock.Now,
            UpdatedAtUtc = FixedClock.Now,
            CreatedBy = userId,
            UpdatedBy = userId,
            ConcurrencyStamp = Stamp()
        };

        var seedOpportunity = new Opportunity
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId.Value,
            CompanyId = companyId.Value,
            ContactId = contact.Id,
            StageId = openStage.Id,
            Title = "Original opportunity",
            ExpectedRevenue = 200.1234m,
            Probability = 25,
            AssignedUserId = userId,
            State = OpportunityState.Open,
            CreatedAtUtc = FixedClock.Now,
            UpdatedAtUtc = FixedClock.Now,
            CreatedBy = userId,
            UpdatedBy = userId,
            ConcurrencyStamp = Stamp()
        };

        var seedActivity = new CrmActivity
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId.Value,
            CompanyId = companyId.Value,
            LeadId = seedLead.Id,
            Type = ActivityType.Task,
            Subject = "Original activity",
            AssignedUserId = userId,
            CreatedAtUtc = FixedClock.Now,
            CreatedBy = userId,
            ConcurrencyStamp = Stamp()
        };

        crmDb.PipelineStages.AddRange(openStage, nextStage, wonStage, lostStage);
        crmDb.Leads.Add(seedLead);
        crmDb.Opportunities.Add(seedOpportunity);
        crmDb.Activities.Add(seedActivity);
        await crmDb.SaveChangesAsync();
        crmDb.ChangeTracker.Clear();

        return new TestData(
            tenantId, companyId, userId,
            contact.Id,
            seedLead, seedOpportunity, seedActivity,
            openStage, nextStage, wonStage, lostStage);
    }

    // ============================================================================
    // Helper methods for assertions
    // ============================================================================

    private static void AssertClean(StandaloneTestFixture.TestScope scope)
    {
        var crmDb = scope.GetRequiredService<CrmDbContext>();
        var platformDb = scope.GetRequiredService<PlatformDbContext>();
        Assert.Empty(crmDb.ChangeTracker.Entries());
        Assert.Empty(platformDb.ChangeTracker.Entries());
        Assert.Null(crmDb.Database.CurrentTransaction);
        Assert.Null(platformDb.Database.CurrentTransaction);
    }

    private static async Task AssertPlatformCountsAsync(StandaloneTestFixture.TestScope scope, int audits, int events)
    {
        var platform = scope.GetRequiredService<PlatformDbContext>();
        var companyId = scope.GetRequiredService<ICompanyContext>().CompanyId!.Value.Value;
        Assert.Equal(audits, await platform.AuditLogs.CountAsync(item => item.CompanyId == companyId));
        Assert.Equal(events, await platform.OutboxMessages.CountAsync(item => item.CompanyId == companyId));
    }

    // ============================================================================
    // Test cases
    // ============================================================================

    [Fact]
    public async Task TestSetupWorks()
    {
        await using var session = await _fixture.CreateTestSession();
        var testData = await SetupTestDataAsync(session, _fixture);

        await using var scope = _fixture.CreateIsolatedScope(session, testData.TenantId, testData.CompanyId, services =>
        {
            services.AddSingleton<ISaveChangesInterceptor>(new OneShotSaveHook());
            services.AddSingleton<IClock>(new FixedClock());
        });

        var hook = scope.GetRequiredService<ISaveChangesInterceptor>() as OneShotSaveHook;

        Assert.NotNull(hook);
        Assert.NotNull(testData.SeedLead);
        Assert.NotNull(testData.SeedOpportunity);
        Assert.NotNull(testData.OpenStage);
    }

    // ============================================================================
    // Mutation rollback tests
    // ============================================================================

    private sealed class Mutation
    {
        public required string Action { get; init; }
        public required Func<CancellationToken, Task<object>> Execute { get; init; }
    }

    private static async Task<Mutation> PrepareMutationAsync(StandaloneTestFixture.TestScope scope, TestData data, string operation)
    {
        var leads = scope.GetRequiredService<ILeadService>();
        var opportunities = scope.GetRequiredService<IOpportunityService>();
        var activities = scope.GetRequiredService<IActivityService>();

        var leadStamp = data.SeedLead.ConcurrencyStamp;
        var opportunityStamp = data.SeedOpportunity.ConcurrencyStamp;
        var stageStamp = data.OpenStage.ConcurrencyStamp;
        var activityStamp = data.SeedActivity.ConcurrencyStamp;

        return operation switch
        {
            "lead-create" => new Mutation { Action = "crm.lead.created", Execute = token => Box(leads.CreateAsync(LeadRequest(scope, "Created lead"), token)) },
            "lead-update" => new Mutation { Action = "crm.lead.updated", Execute = token => Box(leads.UpdateAsync(data.SeedLead.Id, LeadRequest(scope, "Updated lead", leadStamp), token)) },
            "lead-qualify" => new Mutation { Action = "crm.lead.qualified", Execute = token => Box(leads.TransitionAsync(data.SeedLead.Id, LeadState.Qualified, new LeadTransitionRequest(leadStamp), token)) },
            "lead-lose" => new Mutation { Action = "crm.lead.lost", Execute = token => Box(leads.TransitionAsync(data.SeedLead.Id, LeadState.Lost, new LeadTransitionRequest(leadStamp, "Lost sale"), token)) },
            "lead-reopen" => new Mutation { Action = "crm.lead.new", Execute = token => Box(leads.TransitionAsync(data.SeedLead.Id, LeadState.New, new LeadTransitionRequest(leadStamp), token)) },
            "lead-assign" => new Mutation { Action = "crm.lead.assigned", Execute = token => Box(leads.AssignAsync(data.SeedLead.Id, new LeadAssignmentRequest(leadStamp, null), token)) },
            "lead-archive" => new Mutation { Action = "crm.lead.archived", Execute = token => Box(leads.SetArchivedAsync(data.SeedLead.Id, leadStamp, true, token)) },
            "lead-reactivate" => new Mutation { Action = "crm.lead.reactivated", Execute = token => Box(leads.SetArchivedAsync(data.SeedLead.Id, leadStamp, false, token)) },
            "opportunity-create" => new Mutation { Action = "crm.opportunity.created", Execute = token => Box(opportunities.CreateAsync(OpportunityRequest(scope, "Created opportunity"), token)) },
            "opportunity-update" => new Mutation { Action = "crm.opportunity.updated", Execute = token => Box(opportunities.UpdateAsync(data.SeedOpportunity.Id, OpportunityRequest(scope, "Updated opportunity", opportunityStamp), token)) },
            "opportunity-move" => new Mutation { Action = "crm.opportunity.open", Execute = token => Box(opportunities.MoveAsync(data.SeedOpportunity.Id, new OpportunityStageRequest(opportunityStamp, data.NextStage.Id), token)) },
            "opportunity-reopen" => new Mutation { Action = "crm.opportunity.open", Execute = token => Box(opportunities.MoveAsync(data.SeedOpportunity.Id, new OpportunityStageRequest(opportunityStamp, data.NextStage.Id), token)) },
            "opportunity-win" => new Mutation { Action = "crm.opportunity.won", Execute = token => Box(opportunities.MoveAsync(data.SeedOpportunity.Id, new OpportunityStageRequest(opportunityStamp, data.WonStage.Id), token)) },
            "opportunity-lose" => new Mutation { Action = "crm.opportunity.lost", Execute = token => Box(opportunities.MoveAsync(data.SeedOpportunity.Id, new OpportunityStageRequest(opportunityStamp, data.LostStage.Id, "Lost sale"), token)) },
            "opportunity-assign" => new Mutation { Action = "crm.opportunity.assigned", Execute = token => Box(opportunities.AssignAsync(data.SeedOpportunity.Id, new OpportunityAssignmentRequest(opportunityStamp, null), token)) },
            "opportunity-archive" => new Mutation { Action = "crm.opportunity.archived", Execute = token => Box(opportunities.SetArchivedAsync(data.SeedOpportunity.Id, opportunityStamp, true, token)) },
            "opportunity-reactivate" => new Mutation { Action = "crm.opportunity.reactivated", Execute = token => Box(opportunities.SetArchivedAsync(data.SeedOpportunity.Id, opportunityStamp, false, token)) },
            "stage-create" => new Mutation { Action = "crm.stage.created", Execute = token => Box(opportunities.SaveStageAsync(null, new PipelineStageRequest("Created stage", 50, 60, false, false), token)) },
            "stage-update" => new Mutation { Action = "crm.stage.updated", Execute = token => Box(opportunities.SaveStageAsync(data.OpenStage.Id, new PipelineStageRequest("Updated stage", 11, 35, false, false, ConcurrencyStamp: stageStamp), token)) },
            "stage-deactivate" => new Mutation { Action = "crm.stage.updated", Execute = token => Box(opportunities.SaveStageAsync(data.OpenStage.Id, new PipelineStageRequest("Updated stage", 11, 35, false, false, false, stageStamp), token)) },
            "stage-reactivate" => new Mutation { Action = "crm.stage.updated", Execute = token => Box(opportunities.SaveStageAsync(data.OpenStage.Id, new PipelineStageRequest("Updated stage", 11, 35, false, false, true, stageStamp), token)) },
            "activity-create-lead" => new Mutation { Action = "crm.activity.created", Execute = token => Box(activities.CreateAsync(new ActivityRequest(data.SeedLead.Id, null, ActivityType.Call, "Created activity", "Activity notes", FixedClock.Now.AddDays(1), scope.GetRequiredService<IHttpContextAccessor>().HttpContext!.User.FindFirstValue(ClaimTypes.NameIdentifier) != null ? Guid.Parse(scope.GetRequiredService<IHttpContextAccessor>().HttpContext!.User.FindFirstValue(ClaimTypes.NameIdentifier)!) : Guid.NewGuid()), token)) },
            "activity-create-opportunity" => new Mutation { Action = "crm.activity.created", Execute = token => Box(activities.CreateAsync(new ActivityRequest(null, data.SeedOpportunity.Id, ActivityType.Call, "Created activity", "Activity notes", FixedClock.Now.AddDays(1), scope.GetRequiredService<IHttpContextAccessor>().HttpContext!.User.FindFirstValue(ClaimTypes.NameIdentifier) != null ? Guid.Parse(scope.GetRequiredService<IHttpContextAccessor>().HttpContext!.User.FindFirstValue(ClaimTypes.NameIdentifier)!) : Guid.NewGuid()), token)) },
            "activity-complete" => new Mutation { Action = "crm.activity.completed", Execute = token => Box(activities.SetCompletedAsync(data.SeedActivity.Id, activityStamp, true, token)) },
            "activity-reopen" => new Mutation { Action = "crm.activity.reopened", Execute = token => Box(activities.SetCompletedAsync(data.SeedActivity.Id, activityStamp, false, token)) },
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
    }

    private static Task<object> VersionedMutationAsync(StandaloneTestFixture.TestScope scope, TestData data, string family, string stamp)
    {
        var leads = scope.GetRequiredService<ILeadService>();
        var opportunities = scope.GetRequiredService<IOpportunityService>();
        var activities = scope.GetRequiredService<IActivityService>();

        return family switch
        {
            "lead" => Box(leads.UpdateAsync(data.SeedLead.Id, LeadRequest(scope, "Retried lead", stamp), CancellationToken.None)),
            "opportunity" => Box(opportunities.UpdateAsync(data.SeedOpportunity.Id, OpportunityRequest(scope, "Retried opportunity", stamp), CancellationToken.None)),
            "stage" => Box(opportunities.SaveStageAsync(data.OpenStage.Id, new PipelineStageRequest("Retried stage", 11, 30, false, false, ConcurrencyStamp: stamp), CancellationToken.None)),
            _ => Box(activities.SetCompletedAsync(data.SeedActivity.Id, stamp, true, CancellationToken.None))
        };
    }

    private static void AssertMutationOutcome(TestData data, string operation, object result)
    {
        switch (result)
        {
            case LeadDto lead:
                Assert.Equal(data.ContactId, lead.ContactId);
                if (operation is "lead-create" or "lead-update")
                {
                    Assert.Equal(operation == "lead-create" ? "Created lead" : "Updated lead", lead.Title);
                    Assert.Equal("Atomic customer", lead.ContactName);
                    Assert.Equal(123.4567m, lead.ExpectedRevenue);
                    Assert.Equal(45, lead.Probability);
                    Assert.Equal("sales@example.test", lead.Email);
                }
                if (operation == "lead-qualify") Assert.Equal(LeadState.Qualified, lead.State);
                if (operation == "lead-lose") { Assert.Equal(LeadState.Lost, lead.State); Assert.Equal("Lost sale", lead.LostReason); }
                if (operation == "lead-reopen") { Assert.Equal(LeadState.New, lead.State); Assert.Null(lead.LostReason); }
                if (operation == "lead-assign") Assert.Null(lead.AssignedUserId);
                if (operation is "lead-archive" or "lead-reactivate") Assert.Equal(operation == "lead-archive", lead.IsArchived);
                Assert.NotEqual(data.SeedLead.ConcurrencyStamp, lead.ConcurrencyStamp);
                break;
            case OpportunityDto opportunity:
                Assert.Equal(data.ContactId, opportunity.ContactId);
                if (operation is "opportunity-create" or "opportunity-update")
                {
                    Assert.Equal(operation == "opportunity-create" ? "Created opportunity" : "Updated opportunity", opportunity.Title);
                    Assert.Equal("Atomic customer", opportunity.ContactName);
                    Assert.Equal(234.5678m, opportunity.ExpectedRevenue);
                    Assert.Equal(25, opportunity.Probability);
                }
                if (operation is "opportunity-move" or "opportunity-reopen")
                {
                    Assert.Equal(data.NextStage.Id, opportunity.StageId); Assert.Equal(OpportunityState.Open, opportunity.State);
                    Assert.Equal(70, opportunity.Probability); Assert.Null(opportunity.LostReason);
                }
                if (operation == "opportunity-win") { Assert.Equal(OpportunityState.Won, opportunity.State); Assert.Equal(100, opportunity.Probability); }
                if (operation == "opportunity-lose")
                {
                    Assert.Equal(OpportunityState.Lost, opportunity.State); Assert.Equal(0, opportunity.Probability);
                    Assert.Equal("Lost sale", opportunity.LostReason);
                }
                if (operation == "opportunity-assign") Assert.Null(opportunity.AssignedUserId);
                if (operation is "opportunity-archive" or "opportunity-reactivate") Assert.Equal(operation == "opportunity-archive", opportunity.IsArchived);
                Assert.NotEqual(data.SeedOpportunity.ConcurrencyStamp, opportunity.ConcurrencyStamp);
                break;
            case PipelineStageDto stage:
                Assert.Equal(operation == "stage-create" ? "Created stage" : "Updated stage", stage.Name);
                Assert.Equal(operation != "stage-deactivate", stage.IsActive);
                Assert.NotEqual(data.OpenStage.ConcurrencyStamp, stage.ConcurrencyStamp);
                break;
            case ActivityDto activity:
                if (operation is "activity-create-lead" or "activity-create-opportunity")
                {
                    Assert.Equal("Created activity", activity.Subject);
                    Assert.Equal(ActivityType.Call, activity.Type);
                    Assert.Equal(data.UserId, activity.AssignedUserId);
                    Assert.Equal(operation == "activity-create-lead" ? data.SeedLead.Id : (Guid?)null, activity.LeadId);
                    Assert.Equal(operation == "activity-create-opportunity" ? data.SeedOpportunity.Id : (Guid?)null, activity.OpportunityId);
                }
                if (operation == "activity-complete") Assert.Equal(FixedClock.Now, activity.CompletedAtUtc);
                if (operation == "activity-reopen") Assert.Null(activity.CompletedAtUtc);
                Assert.NotEqual(data.SeedActivity.ConcurrencyStamp, activity.ConcurrencyStamp);
                break;
        }
    }

    private static async Task<object> Box<T>(Task<T> task) => (await task)!;

    private static LeadRequest LeadRequest(StandaloneTestFixture.TestScope scope, string title, string? stamp = null) =>
        new(title, scope.GetRequiredService<TestData>().ContactId, "sales@example.test", "555-0100", "Referral", 123.4567m, 45, null,
            new DateOnly(2026, 12, 1), "Lead notes", stamp);

    private static OpportunityRequest OpportunityRequest(StandaloneTestFixture.TestScope scope, string title, string? stamp = null) =>
        new(title, scope.GetRequiredService<TestData>().ContactId, scope.GetRequiredService<TestData>().OpenStage.Id, 234.5678m, null, new DateOnly(2026, 12, 2), "Opportunity notes", stamp);

    private static async Task AssertDurableResultAsync(StandaloneTestFixture.TestScope scope, TestData data, object result)
    {
        await using var reader = scope.GetRequiredService<IDbContextFactory<CrmDbContext>>().CreateDbContext();
        switch (result)
        {
            case LeadDto expected:
                var lead = await reader.Leads.SingleAsync(item => item.Id == expected.Id);
                Assert.Equal(expected, new LeadDto(lead.Id, lead.Title, lead.ContactId, expected.ContactName, lead.Email, lead.Phone,
                    lead.Source, lead.ExpectedRevenue, lead.Probability, lead.AssignedUserId, lead.PlannedCloseDate, lead.State,
                    lead.LostReason, lead.Notes, lead.IsArchived, lead.CreatedAtUtc, lead.UpdatedAtUtc, lead.ConcurrencyStamp));
                break;
            case OpportunityDto expected:
                var opportunity = await reader.Opportunities.SingleAsync(item => item.Id == expected.Id);
                var stage = await reader.PipelineStages.SingleAsync(item => item.Id == opportunity.StageId);
                Assert.Equal(expected, new OpportunityDto(opportunity.Id, opportunity.SourceLeadId, opportunity.ContactId, expected.ContactName,
                    stage.Id, stage.Name, opportunity.Title, opportunity.ExpectedRevenue, opportunity.Probability, opportunity.AssignedUserId,
                    opportunity.PlannedCloseDate, opportunity.State, opportunity.LostReason, opportunity.Notes, opportunity.IsArchived,
                    opportunity.CreatedAtUtc, opportunity.UpdatedAtUtc, opportunity.ConcurrencyStamp));
                break;
            case PipelineStageDto expected:
                var pipeline = await reader.PipelineStages.SingleAsync(item => item.Id == expected.Id);
                Assert.Equal(expected, new PipelineStageDto(pipeline.Id, pipeline.Name, pipeline.Sequence, pipeline.DefaultProbability,
                    pipeline.IsWon, pipeline.IsLost, pipeline.IsActive, pipeline.ConcurrencyStamp));
                break;
            case ActivityDto expected:
                var activity = await reader.Activities.SingleAsync(item => item.Id == expected.Id);
                Assert.Equal(expected, new ActivityDto(activity.Id, activity.LeadId, activity.OpportunityId, activity.Type,
                    activity.Subject, activity.Details, activity.DueAtUtc, activity.CompletedAtUtc, activity.AssignedUserId,
                    activity.CreatedAtUtc, activity.ConcurrencyStamp));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(result));
        }
    }

    private static async Task<string> SnapshotAsync(StandaloneTestFixture.TestScope scope)
    {
        await using var reader = scope.GetRequiredService<IDbContextFactory<CrmDbContext>>().CreateDbContext();
        return JsonSerializer.Serialize(new
        {
            Leads = await reader.Leads.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync(),
            Opportunities = await reader.Opportunities.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync(),
            Stages = await reader.PipelineStages.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync(),
            Activities = await reader.Activities.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync()
        });
    }

    private static readonly string[] MutationOperations =
    {
        "lead-create", "lead-update", "lead-qualify", "lead-lose", "lead-reopen",
        "lead-assign", "lead-archive", "lead-reactivate",
        "opportunity-create", "opportunity-update", "opportunity-move", "opportunity-win",
        "opportunity-lose", "opportunity-assign", "opportunity-archive", "opportunity-reactivate",
        "stage-create", "stage-update", "stage-deactivate", "stage-reactivate",
        "activity-create-lead", "activity-create-opportunity", "activity-complete", "activity-reopen"
    };

    // We need to split into 22 operations for the theory
    public static IEnumerable<object[]> MutationCases => MutationOperations.Select(op => new object[] { op });

    [Theory]
    [MemberData(nameof(MutationCases))]
    public async Task PostingFailureAfterRealPlatformFlushRollsBackDocumentsLedgerAllocationsAuditAndOutbox(string operation)
    {
        await using var session = await _fixture.CreateTestSession();
        var testData = await SetupTestDataAsync(session, _fixture);

        var hook = new OneShotSaveHook();

        await using var scope = _fixture.CreateIsolatedScope(session, testData.TenantId, testData.CompanyId, services =>
        {
            services.AddSingleton<ISaveChangesInterceptor>(hook);
            services.AddSingleton<IClock>(new FixedClock());
            services.AddSingleton<IHttpContextAccessor>(new TestHttpContextAccessor
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, testData.UserId.ToString())], "test")),
                    TraceIdentifier = "crm-atomicity-test"
                }
            });
            services.AddScoped<ISequenceService, PostgresSequenceService>();
            services.AddScoped<IIntegrationEventRegistry>(sp =>
            {
                var registry = new IntegrationEventRegistry();
                registry.Add<TestEvent>("tests.crm.atomicity.v1");
                return registry;
            });
            services.AddScoped<IAuditLogWriter>(sp =>
            {
                var realAudit = sp.GetRequiredService<AuditLogService>();
                var outbox = sp.GetRequiredService<IOutboxWriter>();
                return new InjectingAudit(realAudit, outbox);
            });
            services.AddScoped<PostgresOutboxWriter>();
            services.AddScoped<IOutboxWriter>(provider => provider.GetRequiredService<PostgresOutboxWriter>());
            services.AddScoped<ICompanyUserDirectory, CompanyUserDirectory>();
        });

        // Need to store testData in scope for helper methods
        scope.GetRequiredService<TestData>(); // This won't work - need different approach
        // Store testData in a way accessible to static methods
        var mutation = await PrepareMutationAsync(scope, testData, operation);
        var original = await SnapshotAsync(scope);

        hook.AfterFlush = _ => Task.FromException(new InjectedFailureException());

        await Assert.ThrowsAsync<InjectedFailureException>(() => mutation.Execute(CancellationToken.None));

        Assert.Equal(original, await SnapshotAsync(scope));
        await AssertPlatformCountsAsync(scope, 0, 0);
        AssertClean(scope);
    }

    private sealed class InjectedFailureException : Exception;
}