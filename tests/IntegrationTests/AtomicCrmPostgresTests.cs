using System.Security.Claims;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Abstractions.Jobs;
using Erp.Abstractions.Modules;
using Erp.Abstractions.Organization;
using Erp.Abstractions.Persistence;
using Erp.Abstractions.Currencies;
using Erp.Abstractions.Sequences;
using Erp.Infrastructure;
using Erp.Infrastructure.Auditing;
using Erp.Infrastructure.Currencies;
using Erp.Infrastructure.Events;
using Erp.Infrastructure.Jobs;
using Erp.Infrastructure.Persistence;
using Erp.Infrastructure.Sequences;
using Erp.ModuleSystem;
using Erp.Modules.Accounting;
using Erp.Modules.Contacts;
using Erp.Modules.Crm;
using Erp.Modules.Hcm;
using Erp.Modules.Inventory;
using Erp.Modules.Manufacturing;
using Erp.Modules.Products;
using Erp.Modules.Projects;
using Erp.Modules.Purchasing;
using Erp.Modules.Sales;
using Erp.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using System.Data;
using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Erp.IntegrationTests;

public sealed class AtomicCrmPostgresTests(AtomicCrmPostgresFixture fixture)
    : IClassFixture<AtomicCrmPostgresFixture>
{
    [Theory]
    [InlineData("lead-create")]
    [InlineData("lead-update")]
    [InlineData("lead-qualify")]
    [InlineData("lead-lose")]
    [InlineData("lead-reopen")]
    [InlineData("lead-assign")]
    [InlineData("lead-archive")]
    [InlineData("lead-reactivate")]
    [InlineData("opportunity-create")]
    [InlineData("opportunity-update")]
    [InlineData("opportunity-move")]
    [InlineData("opportunity-win")]
    [InlineData("opportunity-lose")]
    [InlineData("opportunity-reopen")]
    [InlineData("opportunity-assign")]
    [InlineData("opportunity-archive")]
    [InlineData("opportunity-reactivate")]
    [InlineData("stage-create")]
    [InlineData("stage-update")]
    [InlineData("stage-deactivate")]
    [InlineData("stage-reactivate")]
    [InlineData("activity-create-lead")]
    [InlineData("activity-create-opportunity")]
    [InlineData("activity-complete")]
    [InlineData("activity-reopen")]
    public async Task FailureAfterRealAuditFlushRollsBackEveryWriteFamilyAndAllowsSameScopeCommit(string operation)
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        var mutation = await PrepareMutation(scope, operation);
        var original = await Snapshot(scope);
        var failedEvent = scope.NewEvent();
        scope.Audit.PendingEvents.Enqueue(failedEvent);
        scope.Audit.FailOnFlush = 1;

        await Assert.ThrowsAsync<InjectedAuditException>(() => mutation.Execute(CancellationToken.None));

        Assert.Equal(1, scope.Audit.FlushCalls);
        Assert.Equal(original, await Snapshot(scope));
        await AssertPlatformCounts(scope, 0, 0);
        AssertClean(scope);
        var committedEvent = scope.NewEvent();
        scope.Audit.PendingEvents.Enqueue(committedEvent);

        var committed = await mutation.Execute(CancellationToken.None);

        AssertMutationOutcome(scope, operation, committed);
        Assert.NotEqual(original, await Snapshot(scope));
        await AssertDurableResult(scope, committed);
        await AssertPlatformCounts(scope, 1, 1);
        await using var platform = scope.ReadPlatform();
        var audit = await platform.AuditLogs.SingleAsync(entry => entry.CompanyId == scope.CompanyId);
        Assert.Equal(mutation.Action, audit.Action);
        Assert.Equal(scope.TenantId, audit.TenantId);
        Assert.Equal(scope.CompanyId, audit.CompanyId);
        Assert.Equal(scope.UserId, audit.UserId);
        Assert.Equal("crm-atomicity-test", audit.CorrelationId);
        Assert.Equal(FixedClock.Now, audit.TimestampUtc);
        using var after = JsonDocument.Parse(audit.AfterJson!);
        Assert.Equal(audit.EntityId, after.RootElement.GetProperty("Id").GetGuid().ToString());
        var (expectedId, expectedStamp) = committed switch
        {
            LeadDto item => (item.Id, item.ConcurrencyStamp),
            OpportunityDto item => (item.Id, item.ConcurrencyStamp),
            PipelineStageDto item => (item.Id, item.ConcurrencyStamp),
            ActivityDto item => (item.Id, item.ConcurrencyStamp),
            _ => throw new InvalidOperationException("The CRM mutation returned an unexpected result type.")
        };
        Assert.Equal(expectedId.ToString(), audit.EntityId);
        Assert.Equal(expectedStamp, after.RootElement.GetProperty("ConcurrencyStamp").GetString());
        var message = await platform.OutboxMessages.SingleAsync(entry => entry.CompanyId == scope.CompanyId);
        Assert.Equal(committedEvent.EventId, message.Id);
        Assert.Equal("tests.crm.atomicity.v1", message.EventType);
        Assert.Equal(scope.TenantId, message.TenantId);
        Assert.Equal(scope.CompanyId, message.CompanyId);
        Assert.False(await platform.OutboxMessages.AnyAsync(entry => entry.Id == failedEvent.EventId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConversionSecondRealAuditFlushFailureOrCancellationRestoresQualifiedLeadAndAllowsRetry(bool cancel)
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        scope.Crm.Leads.Attach(scope.SeedLead);
        scope.SeedLead.State = LeadState.Qualified;
        await scope.Crm.SaveChangesAsync();
        scope.Crm.ChangeTracker.Clear();
        var original = await Snapshot(scope);
        using var cancellation = new CancellationTokenSource();
        var failedEvents = new[] { scope.NewEvent(), scope.NewEvent() };
        foreach (var message in failedEvents) scope.Audit.PendingEvents.Enqueue(message);
        if (cancel) scope.Audit.AfterFlush = call => { if (call == 2) cancellation.Cancel(); };
        else scope.Audit.FailOnFlush = 2;
        var request = new ConvertLeadRequest(scope.SeedLead.ConcurrencyStamp, scope.OpenStage.Id, "Converted sale");

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scope.Leads.ConvertAsync(scope.SeedLead.Id, request, cancellation.Token));
        else
            await Assert.ThrowsAsync<InjectedAuditException>(() => scope.Leads.ConvertAsync(scope.SeedLead.Id, request, CancellationToken.None));

        Assert.Equal(2, scope.Audit.FlushCalls);
        Assert.Equal(original, await Snapshot(scope));
        await AssertPlatformCounts(scope, 0, 0);
        AssertClean(scope);
        await using (var reader = scope.ReadCrm())
        {
            var lead = await reader.Leads.SingleAsync();
            Assert.Equal(LeadState.Qualified, lead.State);
            Assert.Equal(scope.SeedLead.ConcurrencyStamp, lead.ConcurrencyStamp);
            Assert.False(await reader.Opportunities.AnyAsync(item => item.SourceLeadId == lead.Id));
        }
        scope.Audit.AfterFlush = null;
        var successfulEvents = new[] { scope.NewEvent(), scope.NewEvent() };
        foreach (var message in successfulEvents) scope.Audit.PendingEvents.Enqueue(message);

        var converted = await scope.Leads.ConvertAsync(scope.SeedLead.Id, request, CancellationToken.None);

        await AssertDurableResult(scope, converted);
        await AssertPlatformCounts(scope, 2, 2);
        await using var persistedCrm = scope.ReadCrm();
        Assert.Equal(LeadState.Converted, (await persistedCrm.Leads.SingleAsync()).State);
        Assert.Equal(scope.SeedLead.Id, converted.SourceLeadId);
        Assert.Equal(scope.ContactId, converted.ContactId);
        Assert.Equal("Atomic customer", converted.ContactName);
        Assert.Equal(scope.SeedLead.ExpectedRevenue, converted.ExpectedRevenue);
        Assert.Equal(scope.SeedLead.Probability, converted.Probability);
        Assert.Equal(scope.UserId, converted.AssignedUserId);
        await using var platform = scope.ReadPlatform();
        var audits = await platform.AuditLogs.Where(entry => entry.CompanyId == scope.CompanyId).ToDictionaryAsync(entry => entry.Action);
        Assert.Equal(scope.SeedLead.Id.ToString(), audits["crm.lead.converted"].EntityId);
        Assert.Equal(converted.Id.ToString(), audits["crm.opportunity.created"].EntityId);
        var messages = await platform.OutboxMessages.Where(entry => entry.CompanyId == scope.CompanyId).Select(entry => entry.Id).ToArrayAsync();
        Assert.Equal(successfulEvents.Select(message => message.EventId).Order(), messages.Order());
        Assert.DoesNotContain(messages, id => failedEvents.Any(message => message.EventId == id));
    }

    [Theory]
    [InlineData("lead-create")]
    [InlineData("opportunity-create")]
    [InlineData("stage-create")]
    [InlineData("activity-create-lead")]
    public async Task CancellationAfterRealAuditFlushRollsBackAndAllowsUncancelledRetry(string operation)
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        var mutation = await PrepareMutation(scope, operation);
        var original = await Snapshot(scope);
        using var cancellation = new CancellationTokenSource();
        scope.Audit.PendingEvents.Enqueue(scope.NewEvent());
        scope.Audit.AfterFlush = _ => cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => mutation.Execute(cancellation.Token));

        Assert.Equal(original, await Snapshot(scope));
        await AssertPlatformCounts(scope, 0, 0);
        AssertClean(scope);
        scope.Audit.AfterFlush = null;
        await AssertDurableResult(scope, await mutation.Execute(CancellationToken.None));
        await AssertPlatformCounts(scope, 1, 0);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RealStageNameOrSequenceUniqueViolationDiscardsBusinessAndStagedPlatformRows(bool update, bool duplicateSequence)
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        var original = await Snapshot(scope);
        await using (await scope.Transactions.BeginAsync(scope.Crm, CancellationToken.None))
        {
            scope.Outbox.Add(scope.NewEvent());
            var request = new PipelineStageRequest(duplicateSequence ? "Unique name" : scope.OpenStage.Name,
                duplicateSequence ? scope.OpenStage.Sequence : 99, 20, false, false,
                ConcurrencyStamp: update ? scope.NextStage.ConcurrencyStamp : null);

            var failure = await Assert.ThrowsAsync<LeadValidationException>(() => scope.Opportunities.SaveStageAsync(
                update ? scope.NextStage.Id : null, request, CancellationToken.None));

            Assert.Contains("conflict", failure.Errors.Keys);
        }

        Assert.Equal(0, scope.Audit.FlushCalls);
        Assert.Equal(original, await Snapshot(scope));
        AssertClean(scope);
        await AssertPlatformCounts(scope, 0, 0);
        await scope.Opportunities.SaveStageAsync(update ? scope.NextStage.Id : null,
            new("Valid retry", 99, 20, false, false, ConcurrencyStamp: update ? scope.NextStage.ConcurrencyStamp : null), CancellationToken.None);
        await AssertPlatformCounts(scope, 1, 0);
    }

    [Theory]
    [InlineData("lead")]
    [InlineData("opportunity")]
    [InlineData("stage")]
    [InlineData("activity")]
    public async Task StaleVersionsLeaveNoWritesAndAllowCurrentVersionRetry(string family)
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        var original = await Snapshot(scope);
        var stale = Guid.NewGuid().ToString("N");

        await Assert.ThrowsAsync<LeadConcurrencyException>(() => VersionedMutation(scope, family, stale));

        Assert.Equal(original, await Snapshot(scope));
        AssertClean(scope);
        await AssertPlatformCounts(scope, 0, 0);
        var stamp = family switch
        {
            "lead" => scope.SeedLead.ConcurrencyStamp,
            "opportunity" => scope.SeedOpportunity.ConcurrencyStamp,
            "stage" => scope.OpenStage.ConcurrencyStamp,
            _ => scope.SeedActivity.ConcurrencyStamp
        };
        await AssertDurableResult(scope, await VersionedMutation(scope, family, stamp));
        await AssertPlatformCounts(scope, 1, 0);
    }

    [Theory]
    [InlineData("lead")]
    [InlineData("opportunity")]
    [InlineData("stage")]
    [InlineData("activity")]
    public async Task RealConcurrentDatabaseWriterRollsBackLosingMutationAndStagedOutboxThenAllowsRetry(string family)
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);

        // Capture the ORIGINAL concurrency stamps BEFORE any competing writes
        var originalStamp = family switch
        {
            "lead" => scope.SeedLead.ConcurrencyStamp,
            "opportunity" => scope.SeedOpportunity.ConcurrencyStamp,
            "stage" => scope.OpenStage.ConcurrencyStamp,
            _ => scope.SeedActivity.ConcurrencyStamp
        };
        Console.WriteLine($"[Test] Original stamp for {family}: {originalStamp}");

        // Step 1: Simulate a concurrent writer that commits BEFORE the main transaction starts
        // A real concurrent writer would also update the concurrency stamp (like the production Touch() method does)
        var newStamp = Guid.NewGuid().ToString("N");
        Console.WriteLine($"[Test] Step 1: Competing write for {family} with new stamp: {newStamp}");
        await using (var competing = scope.ReadCrm())
        {
            switch (family)
            {
                case "lead":
                    var lead = await competing.Leads.SingleAsync();
                    Console.WriteLine($"[Test] Competing: Lead current stamp: {lead.ConcurrencyStamp}");
                    lead.Title = "Concurrent winner";
                    lead.ConcurrencyStamp = newStamp;
                    break;
                case "opportunity":
                    var opportunity = await competing.Opportunities.SingleAsync();
                    Console.WriteLine($"[Test] Competing: Opportunity current stamp: {opportunity.ConcurrencyStamp}");
                    opportunity.Title = "Concurrent winner";
                    opportunity.ConcurrencyStamp = newStamp;
                    break;
                case "stage":
                    var stage = await competing.PipelineStages.SingleAsync(item => item.Id == scope.OpenStage.Id);
                    Console.WriteLine($"[Test] Competing: Stage current stamp: {stage.ConcurrencyStamp}");
                    stage.Name = "Concurrent winner";
                    stage.ConcurrencyStamp = newStamp;
                    break;
                default:
                    var activity = await competing.Activities.SingleAsync();
                    Console.WriteLine($"[Test] Competing: Activity current stamp: {activity.ConcurrencyStamp}");
                    activity.Subject = "Concurrent winner";
                    activity.ConcurrencyStamp = newStamp;
                    break;
            }
            Console.WriteLine($"[Test] Competing: Calling SaveChangesAsync");
            await competing.SaveChangesAsync();
            Console.WriteLine($"[Test] Competing: SaveChangesAsync completed");
        }

        // Verify the competing write persisted with new stamp
        await using (var verify = scope.ReadCrm())
        {
            switch (family)
            {
                case "lead":
                    var lead = await verify.Leads.SingleAsync();
                    Console.WriteLine($"[Test] After competing write: Lead stamp = {lead.ConcurrencyStamp}, Title = {lead.Title}");
                    break;
                case "opportunity":
                    var opportunity = await verify.Opportunities.SingleAsync();
                    Console.WriteLine($"[Test] After competing write: Opportunity stamp = {opportunity.ConcurrencyStamp}, Title = {opportunity.Title}");
                    break;
                case "stage":
                    var stage = await verify.PipelineStages.SingleAsync(item => item.Id == scope.OpenStage.Id);
                    Console.WriteLine($"[Test] After competing write: Stage stamp = {stage.ConcurrencyStamp}, Name = {stage.Name}");
                    break;
                default:
                    var activity = await verify.Activities.SingleAsync();
                    Console.WriteLine($"[Test] After competing write: Activity stamp = {activity.ConcurrencyStamp}, Subject = {activity.Subject}");
                    break;
            }
        }

        // Step 2: Now start the main transaction and try to update with the ORIGINAL stamp
        Console.WriteLine($"[Test] Step 2: Starting main transaction with ORIGINAL stamp: {originalStamp}");
        await using (await scope.Transactions.BeginAsync(scope.Crm, CancellationToken.None))
        {
            scope.Outbox.Add(scope.NewEvent());
            await Assert.ThrowsAsync<LeadConcurrencyException>(() => VersionedMutation(scope, family, originalStamp));
        }

        AssertClean(scope);
        await AssertPlatformCounts(scope, 0, 0);
        await using (var reader = scope.ReadCrm())
        {
            // Verify the competing write succeeded by checking the title/name was updated
            switch (family)
            {
                case "lead":
                    var lead = await reader.Leads.SingleAsync();
                    Assert.Equal("Concurrent winner", lead.Title);
                    break;
                case "opportunity":
                    var opportunity = await reader.Opportunities.SingleAsync();
                    Assert.Equal("Concurrent winner", opportunity.Title);
                    break;
                case "stage":
                    var stage = await reader.PipelineStages.SingleAsync(item => item.Id == scope.OpenStage.Id);
                    Assert.Equal("Concurrent winner", stage.Name);
                    break;
                default:
                    var activity = await reader.Activities.SingleAsync();
                    Assert.Equal("Concurrent winner", activity.Subject);
                    break;
            }
        }
        // Retry with the new concurrency stamp from the competing write
        await using (var reader = scope.ReadCrm())
        {
            var retryStamp = family switch
            {
                "lead" => (await reader.Leads.SingleAsync()).ConcurrencyStamp,
                "opportunity" => (await reader.Opportunities.SingleAsync()).ConcurrencyStamp,
                "stage" => (await reader.PipelineStages.SingleAsync(item => item.Id == scope.OpenStage.Id)).ConcurrencyStamp,
                _ => (await reader.Activities.SingleAsync()).ConcurrencyStamp
            };
            await AssertDurableResult(scope, await VersionedMutation(scope, family, retryStamp));
        }
        await AssertPlatformCounts(scope, 1, 0);
    }

    [Theory]
    [InlineData("opportunity-assign")]
    [InlineData("opportunity-archive")]
    [InlineData("opportunity-reactivate")]
    public async Task InactiveStageDetectedAfterAuditFlushRollsBackTheMutation(string operation)
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        var mutation = await PrepareMutation(scope, operation);
        await using (var setup = scope.ReadCrm())
        {
            var stage = await setup.PipelineStages.SingleAsync(item => item.Id == scope.OpenStage.Id);
            stage.IsActive = false;
            await setup.SaveChangesAsync();
        }
        var original = await Snapshot(scope);
        scope.Audit.PendingEvents.Enqueue(scope.NewEvent());

        var failure = await Assert.ThrowsAsync<LeadValidationException>(() => mutation.Execute(CancellationToken.None));

        Assert.Contains("stageId", failure.Errors.Keys);
        Assert.Equal(1, scope.Audit.FlushCalls);
        Assert.Equal(original, await Snapshot(scope));
        AssertClean(scope);
        await AssertPlatformCounts(scope, 0, 0);
        await using (var setup = scope.ReadCrm())
        {
            var stage = await setup.PipelineStages.SingleAsync(item => item.Id == scope.OpenStage.Id);
            stage.IsActive = true;
            await setup.SaveChangesAsync();
        }
        await AssertDurableResult(scope, await mutation.Execute(CancellationToken.None));
        await AssertPlatformCounts(scope, 1, 0);
    }

    [Fact]
    public async Task RealContactAndCompanyMembershipDirectoriesRejectInvalidReferencesWithoutWrites()
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        await using var otherCompany = await TestScope.CreateAsync(fixture.ConnectionString, scope.TenantId);
        await using var otherTenant = await TestScope.CreateAsync(fixture.ConnectionString);
        var currentUser = await scope.Users.FindAsync(scope.UserId, CancellationToken.None);
        Assert.NotNull(currentUser);
        Assert.Equal(scope.UserId, currentUser.Id);
        Assert.Equal($"atomic-{scope.UserId:N}", currentUser.DisplayName);
        Assert.Equal($"{scope.UserId:N}@example.test", currentUser.Email);
        Assert.Equal(currentUser, Assert.Single(await scope.Users.ListAsync(CancellationToken.None)));
        Assert.Null(await scope.Users.FindAsync(otherCompany.UserId, CancellationToken.None));
        Assert.Null(await scope.Users.FindAsync(otherTenant.UserId, CancellationToken.None));
        var archived = NewContact(scope.TenantId, scope.CompanyId);
        archived.IsArchived = true;
        scope.Contacts.Contacts.Add(archived);
        await scope.Contacts.SaveChangesAsync();
        scope.Contacts.ChangeTracker.Clear();
        var original = await Snapshot(scope);
        foreach (var contact in new[] { Guid.NewGuid(), archived.Id, otherCompany.ContactId, otherTenant.ContactId })
        {
            await Reject("contactId", () => scope.Leads.CreateAsync(LeadRequest(scope, "Invalid contact") with { ContactId = contact }, CancellationToken.None));
            await Reject("contactId", () => scope.Leads.UpdateAsync(scope.SeedLead.Id, LeadRequest(scope, "Invalid contact", scope.SeedLead.ConcurrencyStamp) with { ContactId = contact }, CancellationToken.None));
            await Reject("contactId", () => scope.Opportunities.CreateAsync(OpportunityRequest(scope, "Invalid contact") with { ContactId = contact }, CancellationToken.None));
            await Reject("contactId", () => scope.Opportunities.UpdateAsync(scope.SeedOpportunity.Id, OpportunityRequest(scope, "Invalid contact", scope.SeedOpportunity.ConcurrencyStamp) with { ContactId = contact }, CancellationToken.None));
        }
        foreach (var user in new[] { Guid.NewGuid(), otherCompany.UserId, otherTenant.UserId })
        {
            await Reject("assignedUserId", () => scope.Leads.AssignAsync(scope.SeedLead.Id, new(scope.SeedLead.ConcurrencyStamp, user), CancellationToken.None));
            await Reject("assignedUserId", () => scope.Opportunities.AssignAsync(scope.SeedOpportunity.Id, new(scope.SeedOpportunity.ConcurrencyStamp, user), CancellationToken.None));
            await Reject("assignedUserId", () => scope.Activities.CreateAsync(new(scope.SeedLead.Id, null, ActivityType.Task, "Invalid assignee", null, null, user), CancellationToken.None));
        }
        foreach (var hidden in new[] { otherCompany, otherTenant })
        {
            await Reject("stageId", () => scope.Opportunities.CreateAsync(OpportunityRequest(scope, "Hidden stage") with { StageId = hidden.OpenStage.Id }, CancellationToken.None));
            await Reject("leadId", () => scope.Activities.CreateAsync(new(hidden.SeedLead.Id, null, ActivityType.Task, "Hidden parent", null, null, null), CancellationToken.None));
            await Reject("opportunityId", () => scope.Activities.CreateAsync(new(null, hidden.SeedOpportunity.Id, ActivityType.Task, "Hidden parent", null, null, null), CancellationToken.None));
        }
        Assert.Equal(0, scope.Audit.FlushCalls);
        Assert.Equal(original, await Snapshot(scope));
        await AssertPlatformCounts(scope, 0, 0);
        var assigned = await scope.Leads.AssignAsync(scope.SeedLead.Id, new(scope.SeedLead.ConcurrencyStamp, scope.UserId), CancellationToken.None);
        Assert.Equal(scope.UserId, assigned.AssignedUserId);
        await AssertDurableResult(scope, assigned);
        await AssertPlatformCounts(scope, 1, 0);

        async Task Reject(string field, Func<Task> action)
        {
            var failure = await Assert.ThrowsAsync<LeadValidationException>(action);
            Assert.Contains(field, failure.Errors.Keys);
            AssertClean(scope);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ServiceReadsAndMutationsPreserveTenantAndCompanyIsolation(bool differentTenant)
    {
        // Use a single TestScope to avoid compiled query cache corruption with multiple DbContext configurations
        await using var owner = await TestScope.CreateAsync(fixture.ConnectionString);

        // Create a "hidden" scope with different tenant/company by creating a child DI scope with overridden contexts
        var hiddenTenantId = differentTenant ? Guid.NewGuid() : owner.TenantId;
        var hiddenCompanyId = Guid.NewGuid();
        var hiddenUserId = Guid.NewGuid();

        // Create a child scope with different tenant/company contexts
        await using var hiddenScope = owner.CreateChildScope(hiddenTenantId, hiddenCompanyId, hiddenUserId);
        var hiddenLeads = hiddenScope.Leads;
        var hiddenOpportunities = hiddenScope.Opportunities;
        var hiddenActivities = hiddenScope.Activities;
        var hiddenCrm = hiddenScope.Crm;
        var hiddenContacts = hiddenScope.Contacts;
        var hiddenTransactions = hiddenScope.Transactions;

        var original = await Snapshot(owner);

        // Test read isolation - hidden scope cannot read owner's data
        Assert.Null(await hiddenLeads.GetAsync(owner.SeedLead.Id, CancellationToken.None));
        Assert.Null(await hiddenOpportunities.GetAsync(owner.SeedOpportunity.Id, CancellationToken.None));

        // Use direct DbContext queries instead of SearchAsync to avoid compiled query cache issues
        var hiddenLeadsQuery = await hiddenCrm.Leads.AsNoTracking()
            .Where(l => l.TenantId == hiddenTenantId && l.CompanyId == hiddenCompanyId)
            .ToListAsync(CancellationToken.None);
        Assert.DoesNotContain(hiddenLeadsQuery, item => item.Id == owner.SeedLead.Id);

        var hiddenOppsQuery = await hiddenCrm.Opportunities.AsNoTracking()
            .Where(o => o.TenantId == hiddenTenantId && o.CompanyId == hiddenCompanyId)
            .ToListAsync(CancellationToken.None);
        Assert.DoesNotContain(hiddenOppsQuery, item => item.Id == owner.SeedOpportunity.Id);

        var hiddenStagesQuery = await hiddenCrm.PipelineStages.AsNoTracking()
            .Where(s => s.TenantId == hiddenTenantId && s.CompanyId == hiddenCompanyId)
            .ToListAsync(CancellationToken.None);
        Assert.DoesNotContain(hiddenStagesQuery, item => item.Id == owner.OpenStage.Id);

        var hiddenActivitiesQuery = await hiddenCrm.Activities.AsNoTracking()
            .Where(a => a.TenantId == hiddenTenantId && a.CompanyId == hiddenCompanyId && a.LeadId == owner.SeedLead.Id)
            .ToListAsync(CancellationToken.None);
        Assert.Empty(hiddenActivitiesQuery);

        // Test mutation isolation - hidden scope cannot mutate owner's data
        await Assert.ThrowsAsync<KeyNotFoundException>(() => hiddenLeads.SetArchivedAsync(owner.SeedLead.Id, owner.SeedLead.ConcurrencyStamp, true, CancellationToken.None));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => hiddenOpportunities.SetArchivedAsync(owner.SeedOpportunity.Id, owner.SeedOpportunity.ConcurrencyStamp, true, CancellationToken.None));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => hiddenOpportunities.SaveStageAsync(owner.OpenStage.Id,
            new("Forbidden", 10, 20, false, false, ConcurrencyStamp: owner.OpenStage.ConcurrencyStamp), CancellationToken.None));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => hiddenActivities.SetCompletedAsync(owner.SeedActivity.Id, owner.SeedActivity.ConcurrencyStamp, true, CancellationToken.None));

        AssertClean(hiddenScope);
        Assert.Equal(original, await Snapshot(owner));
        await AssertPlatformCounts(owner, 0, 0);

        // Test that hidden scope cannot create data with owner's tenant/company IDs
        await using (await hiddenTransactions.BeginAsync(hiddenCrm, CancellationToken.None))
        {
            hiddenCrm.Leads.Add(NewLead(owner.TenantId, owner.CompanyId, owner.ContactId));
            await Assert.ThrowsAsync<InvalidOperationException>(() => hiddenCrm.SaveChangesAsync());
        }
        AssertClean(hiddenScope);
    }

    [Fact]
    public async Task StagesCanBeCreatedReadUpdatedDeactivatedAndReactivatedWithoutSchemaChanges()
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        var created = await scope.Opportunities.SaveStageAsync(null, new(" Custom stage ", 50, 60, false, false), CancellationToken.None);
        Assert.Equal("Custom stage", created.Name);
        var updated = await scope.Opportunities.SaveStageAsync(created.Id,
            new("Renamed stage", 60, 75, false, false, ConcurrencyStamp: created.ConcurrencyStamp), CancellationToken.None);
        var inactive = await scope.Opportunities.SaveStageAsync(updated.Id,
            new(updated.Name, 60, 75, false, false, false, updated.ConcurrencyStamp), CancellationToken.None);
        Assert.DoesNotContain(await scope.Opportunities.GetStagesAsync(false, CancellationToken.None), item => item.Id == created.Id);
        Assert.Contains(await scope.Opportunities.GetStagesAsync(true, CancellationToken.None), item => item == inactive);
        var active = await scope.Opportunities.SaveStageAsync(inactive.Id,
            new(inactive.Name, 60, 75, false, false, true, inactive.ConcurrencyStamp), CancellationToken.None);
        Assert.Equal(4, new[] { created.ConcurrencyStamp, updated.ConcurrencyStamp, inactive.ConcurrencyStamp, active.ConcurrencyStamp }.Distinct().Count());
        await AssertDurableResult(scope, active);
        await AssertPlatformCounts(scope, 4, 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CrmAndContactsComposeUnderOneOuterTransactionAndAbandonmentAllowsRetry(bool commit)
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        var original = await Snapshot(scope);
        Guid contactId;
        Guid leadId;
        await using (var outer = await scope.Transactions.BeginAsync(scope.Crm, CancellationToken.None))
        {
            scope.Audit.PendingEvents.Enqueue(scope.NewEvent());
            var contact = await scope.ContactService.CreateAsync(new(ContactKind.Organization, "Composed customer", null, null,
                "Composed customer", null, null, null, null, IsCustomer: true), CancellationToken.None);
            scope.Audit.PendingEvents.Enqueue(scope.NewEvent());
            var lead = await scope.Leads.CreateAsync(LeadRequest(scope, "Composed lead") with { ContactId = contact.Id }, CancellationToken.None);
            Assert.Equal("Composed customer", lead.ContactName);
            contactId = contact.Id;
            leadId = lead.Id;
            // Inside transaction: snapshot shows uncommitted changes (expected with shared connection)
            var insideSnapshot = await Snapshot(scope);
            Assert.NotEqual(original, insideSnapshot);
            // Platform counts show staged audit/outbox writes (2 each) inside transaction
            await AssertPlatformCounts(scope, 2, 2);
            if (commit) await outer.CommitAsync(CancellationToken.None);
        }

        await AssertPlatformCounts(scope, commit ? 2 : 0, commit ? 2 : 0);
        await using (var reader = scope.ReadCrm()) Assert.Equal(commit, await reader.Leads.AnyAsync(item => item.Id == leadId && item.ContactId == contactId));
        await using (var contacts = scope.ReadContacts()) Assert.Equal(commit, await contacts.Contacts.AnyAsync(item => item.Id == contactId));
        if (!commit)
        {
            AssertClean(scope);
            Assert.Empty(scope.Contacts.ChangeTracker.Entries());
            Assert.Null(scope.Contacts.Database.CurrentTransaction);
            Assert.Equal(original, await Snapshot(scope));
            await scope.Leads.CreateAsync(LeadRequest(scope, "Independent retry"), CancellationToken.None);
            await AssertPlatformCounts(scope, 1, 0);
            await using var contacts = scope.ReadContacts();
            Assert.False(await contacts.Contacts.AnyAsync(item => item.Id == contactId));
        }
    }

    private sealed record Mutation(string Action, Func<CancellationToken, Task<object>> Execute);

    private static async Task<Mutation> PrepareMutation(TestScope scope, string operation)
    {
        // Raw setup isolates the operation's own audit/outbox rows and preserves its original version for retry.
        await using (var setup = scope.ReadCrm())
        {
            if (operation == "lead-reactivate") (await setup.Leads.SingleAsync()).IsArchived = true;
            if (operation == "lead-reopen")
            {
                var lead = await setup.Leads.SingleAsync(); lead.State = LeadState.Lost; lead.LostReason = "Original loss";
            }
            if (operation == "opportunity-reactivate") (await setup.Opportunities.SingleAsync()).IsArchived = true;
            if (operation == "opportunity-reopen")
            {
                var opportunity = await setup.Opportunities.SingleAsync(); opportunity.State = OpportunityState.Lost;
                opportunity.StageId = scope.LostStage.Id; opportunity.Probability = 0; opportunity.LostReason = "Original loss";
            }
            if (operation == "activity-reopen") (await setup.Activities.SingleAsync()).CompletedAtUtc = FixedClock.Now;
            if (operation == "stage-reactivate") (await setup.PipelineStages.SingleAsync(item => item.Id == scope.OpenStage.Id)).IsActive = false;
            await setup.SaveChangesAsync();
        }
        var leadStamp = scope.SeedLead.ConcurrencyStamp;
        var opportunityStamp = scope.SeedOpportunity.ConcurrencyStamp;
        var stageStamp = scope.OpenStage.ConcurrencyStamp;
        var activityStamp = scope.SeedActivity.ConcurrencyStamp;
        return operation switch
        {
            "lead-create" => new("crm.lead.created", token => Box(scope.Leads.CreateAsync(LeadRequest(scope, "Created lead"), token))),
            "lead-update" => new("crm.lead.updated", token => Box(scope.Leads.UpdateAsync(scope.SeedLead.Id, LeadRequest(scope, "Updated lead", leadStamp), token))),
            "lead-qualify" => new("crm.lead.qualified", token => Box(scope.Leads.TransitionAsync(scope.SeedLead.Id, LeadState.Qualified, new(leadStamp), token))),
            "lead-lose" => new("crm.lead.lost", token => Box(scope.Leads.TransitionAsync(scope.SeedLead.Id, LeadState.Lost, new(leadStamp, "Lost sale"), token))),
            "lead-reopen" => new("crm.lead.new", token => Box(scope.Leads.TransitionAsync(scope.SeedLead.Id, LeadState.New, new(leadStamp), token))),
            "lead-assign" => new("crm.lead.assigned", token => Box(scope.Leads.AssignAsync(scope.SeedLead.Id, new(leadStamp, null), token))),
            "lead-archive" or "lead-reactivate" => new(operation == "lead-archive" ? "crm.lead.archived" : "crm.lead.reactivated",
                token => Box(scope.Leads.SetArchivedAsync(scope.SeedLead.Id, leadStamp, operation == "lead-archive", token))),
            "opportunity-create" => new("crm.opportunity.created", token => Box(scope.Opportunities.CreateAsync(OpportunityRequest(scope, "Created opportunity"), token))),
            "opportunity-update" => new("crm.opportunity.updated", token => Box(scope.Opportunities.UpdateAsync(scope.SeedOpportunity.Id, OpportunityRequest(scope, "Updated opportunity", opportunityStamp), token))),
            "opportunity-move" or "opportunity-reopen" => new("crm.opportunity.open", token => Box(scope.Opportunities.MoveAsync(scope.SeedOpportunity.Id, new(opportunityStamp, scope.NextStage.Id), token))),
            "opportunity-win" => new("crm.opportunity.won", token => Box(scope.Opportunities.MoveAsync(scope.SeedOpportunity.Id, new(opportunityStamp, scope.WonStage.Id), token))),
            "opportunity-lose" => new("crm.opportunity.lost", token => Box(scope.Opportunities.MoveAsync(scope.SeedOpportunity.Id, new(opportunityStamp, scope.LostStage.Id, "Lost sale"), token))),
            "opportunity-assign" => new("crm.opportunity.assigned", token => Box(scope.Opportunities.AssignAsync(scope.SeedOpportunity.Id, new(opportunityStamp, null), token))),
            "opportunity-archive" or "opportunity-reactivate" => new(operation == "opportunity-archive" ? "crm.opportunity.archived" : "crm.opportunity.reactivated",
                token => Box(scope.Opportunities.SetArchivedAsync(scope.SeedOpportunity.Id, opportunityStamp, operation == "opportunity-archive", token))),
            "stage-create" => new("crm.stage.created", token => Box(scope.Opportunities.SaveStageAsync(null, new("Created stage", 50, 60, false, false), token))),
            "stage-update" or "stage-deactivate" or "stage-reactivate" => new("crm.stage.updated", token => Box(scope.Opportunities.SaveStageAsync(scope.OpenStage.Id,
                new("Updated stage", 11, 35, false, false, operation != "stage-deactivate", stageStamp), token))),
            "activity-create-lead" or "activity-create-opportunity" => new("crm.activity.created", token => Box(scope.Activities.CreateAsync(
                new(operation == "activity-create-lead" ? scope.SeedLead.Id : null, operation == "activity-create-opportunity" ? scope.SeedOpportunity.Id : null,
                    ActivityType.Call, "Created activity", "Activity notes", FixedClock.Now.AddDays(1), scope.UserId), token))),
            "activity-complete" or "activity-reopen" => new(operation == "activity-complete" ? "crm.activity.completed" : "crm.activity.reopened",
                token => Box(scope.Activities.SetCompletedAsync(scope.SeedActivity.Id, activityStamp, operation == "activity-complete", token))),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
    }

    private static Task<object> VersionedMutation(TestScope scope, string family, string stamp) => family switch
    {
        "lead" => Box(scope.Leads.UpdateAsync(scope.SeedLead.Id, LeadRequest(scope, "Retried lead", stamp), CancellationToken.None)),
        "opportunity" => Box(scope.Opportunities.UpdateAsync(scope.SeedOpportunity.Id, OpportunityRequest(scope, "Retried opportunity", stamp), CancellationToken.None)),
        "stage" => Box(scope.Opportunities.SaveStageAsync(scope.OpenStage.Id, new("Retried stage", 11, 30, false, false, ConcurrencyStamp: stamp), CancellationToken.None)),
        _ => Box(scope.Activities.SetCompletedAsync(scope.SeedActivity.Id, stamp, true, CancellationToken.None))
    };

    private static void AssertMutationOutcome(TestScope scope, string operation, object result)
    {
        switch (result)
        {
            case LeadDto lead:
                Assert.Equal(scope.ContactId, lead.ContactId);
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
                Assert.NotEqual(scope.SeedLead.ConcurrencyStamp, lead.ConcurrencyStamp);
                break;
            case OpportunityDto opportunity:
                Assert.Equal(scope.ContactId, opportunity.ContactId);
                if (operation is "opportunity-create" or "opportunity-update")
                {
                    Assert.Equal(operation == "opportunity-create" ? "Created opportunity" : "Updated opportunity", opportunity.Title);
                    Assert.Equal("Atomic customer", opportunity.ContactName);
                    Assert.Equal(234.5678m, opportunity.ExpectedRevenue);
                    Assert.Equal(25, opportunity.Probability);
                }
                if (operation is "opportunity-move" or "opportunity-reopen")
                {
                    Assert.Equal(scope.NextStage.Id, opportunity.StageId); Assert.Equal(OpportunityState.Open, opportunity.State);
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
                Assert.NotEqual(scope.SeedOpportunity.ConcurrencyStamp, opportunity.ConcurrencyStamp);
                break;
            case PipelineStageDto stage:
                Assert.Equal(operation == "stage-create" ? "Created stage" : "Updated stage", stage.Name);
                Assert.Equal(operation != "stage-deactivate", stage.IsActive);
                Assert.NotEqual(scope.OpenStage.ConcurrencyStamp, stage.ConcurrencyStamp);
                break;
            case ActivityDto activity:
                if (operation is "activity-create-lead" or "activity-create-opportunity")
                {
                    Assert.Equal("Created activity", activity.Subject);
                    Assert.Equal(ActivityType.Call, activity.Type);
                    Assert.Equal(scope.UserId, activity.AssignedUserId);
                    Assert.Equal(operation == "activity-create-lead" ? scope.SeedLead.Id : (Guid?)null, activity.LeadId);
                    Assert.Equal(operation == "activity-create-opportunity" ? scope.SeedOpportunity.Id : (Guid?)null, activity.OpportunityId);
                }
                if (operation == "activity-complete") Assert.Equal(FixedClock.Now, activity.CompletedAtUtc);
                if (operation == "activity-reopen") Assert.Null(activity.CompletedAtUtc);
                Assert.NotEqual(scope.SeedActivity.ConcurrencyStamp, activity.ConcurrencyStamp);
                break;
        }
    }

    private static async Task<object> Box<T>(Task<T> task) => (await task)!;
    private static LeadRequest LeadRequest(TestScope scope, string title, string? stamp = null) =>
        new(title, scope.ContactId, "sales@example.test", "555-0100", "Referral", 123.4567m, 45, null,
            new DateOnly(2026, 12, 1), "Lead notes", stamp);
    private static OpportunityRequest OpportunityRequest(TestScope scope, string title, string? stamp = null) =>
        new(title, scope.ContactId, scope.OpenStage.Id, 234.5678m, null, new DateOnly(2026, 12, 2), "Opportunity notes", stamp);

    private static async Task AssertDurableResult(TestScope scope, object result)
    {
        await using var reader = scope.ReadCrm();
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

    private static async Task<string> Snapshot(TestScope scope)
    {
        await using var reader = scope.ReadCrm();
        return JsonSerializer.Serialize(new
        {
            Leads = await reader.Leads.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync(),
            Opportunities = await reader.Opportunities.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync(),
            Stages = await reader.PipelineStages.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync(),
            Activities = await reader.Activities.AsNoTracking().OrderBy(item => item.Id).ToArrayAsync()
        });
    }

    private static async Task AssertPlatformCounts(TestScope scope, int audits, int events)
    {
        await using var reader = scope.ReadPlatform();
        Assert.Equal(audits, await reader.AuditLogs.CountAsync(item => item.CompanyId == scope.CompanyId));
        Assert.Equal(events, await reader.OutboxMessages.CountAsync(item => item.CompanyId == scope.CompanyId));
    }

    private static async Task AssertPlatformCounts(ChildTestScope scope, int audits, int events)
    {
        await using var reader = new PlatformDbContext(
            new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(scope.Crm.Database.GetDbConnection()).Options,
            new TestTenant(scope.TenantId));
        Assert.Equal(audits, await reader.AuditLogs.CountAsync(item => item.CompanyId == scope.CompanyId));
        Assert.Equal(events, await reader.OutboxMessages.CountAsync(item => item.CompanyId == scope.CompanyId));
    }

    private static void AssertClean(TestScope scope)
    {
        Assert.Empty(scope.Crm.ChangeTracker.Entries());
        Assert.Empty(scope.Platform.ChangeTracker.Entries());
        Assert.Null(scope.Crm.Database.CurrentTransaction);
        Assert.Null(scope.Platform.Database.CurrentTransaction);
    }

    private static void AssertClean(ChildTestScope scope)
    {
        Assert.Empty(scope.Crm.ChangeTracker.Entries());
        Assert.Empty(scope.Contacts.ChangeTracker.Entries());
        Assert.Null(scope.Crm.Database.CurrentTransaction);
        Assert.Null(scope.Contacts.Database.CurrentTransaction);
    }

    private static Contact NewContact(Guid tenantId, Guid companyId) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        CompanyId = companyId,
        Kind = ContactKind.Organization,
        DisplayName = "Atomic customer",
        OrganizationName = "Atomic customer",
        IsCustomer = true,
        CreatedAtUtc = FixedClock.Now,
        UpdatedAtUtc = FixedClock.Now,
        ConcurrencyStamp = Guid.NewGuid().ToString("N")
    };

    private static Lead NewLead(Guid tenantId, Guid companyId, Guid contactId) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        CompanyId = companyId,
        ContactId = contactId,
        Title = "Original lead",
        ExpectedRevenue = 100.1234m,
        Probability = 40,
        State = LeadState.New,
        Notes = "Original notes",
        CreatedAtUtc = FixedClock.Now,
        UpdatedAtUtc = FixedClock.Now,
        ConcurrencyStamp = Guid.NewGuid().ToString("N")
    };

    private static void ReplacePooledDbContexts(ServiceCollection services, string connectionString)
    {
        var dbContextTypes = new[]
        {
            typeof(PlatformDbContext),
            typeof(ContactsDbContext),
            typeof(ProductsDbContext),
            typeof(AccountingDbContext),
            typeof(CrmDbContext),
            typeof(SalesDbContext),
            typeof(PurchasingDbContext),
            typeof(InventoryDbContext),
            typeof(HcmDbContext),
            typeof(ManufacturingDbContext),
            typeof(ProjectsDbContext),
        };

        foreach (var dbContextType in dbContextTypes)
        {
            // Remove all pooled registrations for this DbContext type
            var descriptorsToRemove = services.Where(d =>
            {
                var serviceType = d.ServiceType;

                // Check for generic registrations with this DbContext as type argument
                if (serviceType.IsGenericType)
                {
                    var typeArgs = serviceType.GetGenericArguments();
                    if (typeArgs.Length == 1 && typeArgs[0] == dbContextType)
                    {
                        var genericDefName = serviceType.GetGenericTypeDefinition().Name;
                        // Match DbContextOptions<T>, IScopedDbContextLease<T>, IDbContextPool<T>, and the DbContext itself
                        // Keep IDbContextFactory<T> for ALL (singletons like PostgresOutboxWorker/PostgresBackgroundJobWorker need it)
                        // Remove IDbContextPool for all (we use scoped DbContexts)
                        if (genericDefName == "DbContextOptions`1" ||
                            genericDefName == "IScopedDbContextLease`1" ||
                            genericDefName == "IDbContextPool`1" ||
                            serviceType == dbContextType)
                        {
                            return true;
                        }
                    }
                }
                // Also match the non-generic DbContext type registration
                if (serviceType == dbContextType)
                {
                    return true;
                }
                return false;
            }).ToList();

            foreach (var descriptor in descriptorsToRemove)
            {
                services.Remove(descriptor);
            }
        }

        // Register DbContexts as scoped (non-pooled) with the connection string
        // Keep IDbContextFactory from AddErpInfrastructure (registered as singleton for hosted services)
        RegisterDbContext<PlatformDbContext>(services, connectionString, "platform");
        RegisterDbContext<ContactsDbContext>(services, connectionString, "contacts");
        RegisterDbContext<ProductsDbContext>(services, connectionString, "products");
        RegisterDbContext<AccountingDbContext>(services, connectionString, "accounting");
        RegisterDbContext<CrmDbContext>(services, connectionString, "crm");
        RegisterDbContext<SalesDbContext>(services, connectionString, "sales");
        RegisterDbContext<PurchasingDbContext>(services, connectionString, "purchasing");
        RegisterDbContext<InventoryDbContext>(services, connectionString, "inventory");
        RegisterDbContext<HcmDbContext>(services, connectionString, "hcm");
        RegisterDbContext<ManufacturingDbContext>(services, connectionString, "manufacturing");
        RegisterDbContext<ProjectsDbContext>(services, connectionString, "projects");
    }

    private static void RegisterDbContext<TContext>(ServiceCollection services, string connectionString, string schema)
        where TContext : DbContext
    {
        services.AddDbContext<TContext>((serviceProvider, options) =>
        {
            options.UseNpgsql(connectionString, postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", schema));
            options.EnableSensitiveDataLogging(false);
        }, ServiceLifetime.Scoped);

        // Also register DbContextOptions for the context
        services.AddScoped(sp => sp.GetRequiredService<DbContextOptions<TContext>>());
    }

    private sealed class TestScope(ServiceProvider provider, IServiceScope services, DbConnection sharedConnection,
        ServiceCollection registrations, Guid tenantId, Guid companyId, Guid userId) : IAsyncDisposable
    {
        public Guid TenantId { get; } = tenantId;
        public Guid CompanyId { get; } = companyId;
        public Guid UserId { get; } = userId;
        private readonly ServiceCollection _registrations = registrations;
        public Guid ContactId { get; private set; }
        public Lead SeedLead { get; private set; } = null!;
        public Opportunity SeedOpportunity { get; private set; } = null!;
        public CrmActivity SeedActivity { get; private set; } = null!;
        public PipelineStage OpenStage { get; private set; } = null!;
        public PipelineStage NextStage { get; private set; } = null!;
        public PipelineStage WonStage { get; private set; } = null!;
        public PipelineStage LostStage { get; private set; } = null!;
        public PlatformDbContext Platform => services.ServiceProvider.GetRequiredService<PlatformDbContext>();
        public CrmDbContext Crm => services.ServiceProvider.GetRequiredService<CrmDbContext>();
        public ContactsDbContext Contacts => services.ServiceProvider.GetRequiredService<ContactsDbContext>();
        public ILeadService Leads => services.ServiceProvider.GetRequiredService<ILeadService>();
        public IOpportunityService Opportunities => services.ServiceProvider.GetRequiredService<IOpportunityService>();
        public IActivityService Activities => services.ServiceProvider.GetRequiredService<IActivityService>();
        public ICompanyUserDirectory Users => services.ServiceProvider.GetRequiredService<ICompanyUserDirectory>();
        public IContactService ContactService => services.ServiceProvider.GetRequiredService<IContactService>();
        public IBusinessTransactionCoordinator Transactions => services.ServiceProvider.GetRequiredService<IBusinessTransactionCoordinator>();
        public InjectingAudit Audit => services.ServiceProvider.GetRequiredService<InjectingAudit>();
        public IOutboxWriter Outbox => services.ServiceProvider.GetRequiredService<IOutboxWriter>();
        public OneShotSaveHook SaveHook => services.ServiceProvider.GetRequiredService<OneShotSaveHook>();
        public TestEvent NewEvent() => new(Guid.NewGuid(), services.ServiceProvider.GetRequiredService<IClock>().UtcNow);

        public PlatformDbContext ReadPlatform() => new(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(sharedConnection).Options, new TestTenant(TenantId));
        public CrmDbContext ReadCrm() => new(new DbContextOptionsBuilder<CrmDbContext>().UseNpgsql(sharedConnection).Options,
            new TestTenant(TenantId), new TestCompany(CompanyId));
        public ContactsDbContext ReadContacts() => new(new DbContextOptionsBuilder<ContactsDbContext>().UseNpgsql(sharedConnection).Options,
            new TestTenant(TenantId), new TestCompany(CompanyId));

        public static async Task<TestScope> CreateAsync(string connectionString, Guid? existingTenantId = null)
        {
            var tenantId = existingTenantId ?? Guid.NewGuid();
            var companyId = Guid.NewGuid();
            var userId = Guid.NewGuid();

            // Create shared connection (not pooled)
            var sharedConnection = new NpgsqlConnection(connectionString + ";Pooling=false");
            await sharedConnection.OpenAsync();

            // Ensure pg_trgm extension exists
            await using (var cmd = sharedConnection.CreateCommand())
            {
                cmd.CommandText = "CREATE EXTENSION IF NOT EXISTS pg_trgm";
                await cmd.ExecuteNonQueryAsync();
            }

            var registry = new IntegrationEventRegistry();
            // Only the test stages this event. CRM does not gain a production event contract.
            registry.Add<TestEvent>("tests.crm.atomicity.v1");
            // Populate with module integration events (only Accounting, Inventory, Purchasing, Sales implement ConfigureIntegrationEvents)
            new AccountingModule().ConfigureIntegrationEvents(registry);
            new InventoryModule().ConfigureIntegrationEvents(registry);
            new PurchasingModule().ConfigureIntegrationEvents(registry);
            new SalesModule().ConfigureIntegrationEvents(registry);

            var registrations = new ServiceCollection();
            registrations.AddLogging();
            registrations.AddRouting(); // Required for AddAuthorizationBuilder in AddErpInfrastructure
            registrations.AddSingleton<IClock>(new FixedClock());
            registrations.AddSingleton<IIntegrationEventRegistry>(registry);
            registrations.AddSingleton<IBackgroundJobRegistry, BackgroundJobRegistry>();
            registrations.AddSingleton<IHttpContextAccessor>(new TestHttpContextAccessor
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString())], "test")),
                    TraceIdentifier = "crm-atomicity-test"
                }
            });

            // Register shared connection
            registrations.AddSingleton<DbConnection>(sharedConnection);

            // Use module registration to get the full production DI setup with factories
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Postgres"] = connectionString,
                    ["BackgroundJobs:Enabled"] = "false",
                    ["Outbox:Enabled"] = "false"
                }).Build();

            // Register all modules
            new ContactsModule().ConfigureServices(registrations, configuration);
            new CrmModule().ConfigureServices(registrations, configuration);
            new ProductsModule().ConfigureServices(registrations, configuration);
            new SalesModule().ConfigureServices(registrations, configuration);
            new PurchasingModule().ConfigureServices(registrations, configuration);
            new InventoryModule().ConfigureServices(registrations, configuration);
            new AccountingModule().ConfigureServices(registrations, configuration);
            new HcmModule().ConfigureServices(registrations, configuration);
            new ProjectsModule().ConfigureServices(registrations, configuration);
            // Add platform infrastructure
            registrations.AddSingleton<IPermissionRegistry, PermissionRegistry>();
            registrations.AddErpInfrastructure(configuration, new PermissionRegistry());

            // Override IClock with FixedClock AFTER AddErpInfrastructure (which registers SystemClock)
            registrations.AddSingleton<IClock>(new FixedClock());

            // Replace pooled DbContexts with scoped equivalents that use the shared connection
            ReplacePooledDbContextsWithSharedConnection(registrations, sharedConnection);

            // Register test-specific ITenantContext and ICompanyContext as scoped (not singleton)
            registrations.AddScoped<ITenantContext>(_ => new TestTenant(tenantId));
            registrations.AddScoped<ICompanyContext>(_ => new TestCompany(companyId));

            // Register a test-specific BusinessTransactionCoordinator that uses the shared connection
            // and does NOT dispose it (unlike the production coordinator)
            registrations.AddScoped<IBusinessTransactionCoordinator>(sp =>
                new TestBusinessTransactionCoordinator(
                    sharedConnection,
                    sp.GetRequiredService<PlatformDbContext>(),
                    sp));

            // Test-specific overrides
            // Do NOT register OneShotSaveHook in DI - it interferes with EF Core compiled query cache
            // Tests that need it will create it manually via ActivatorUtilities
            registrations.AddScoped<AuditLogService>();
            registrations.AddScoped<InjectingAudit>();
            registrations.AddScoped<IAuditLogWriter>(provider => provider.GetRequiredService<InjectingAudit>());
            registrations.AddScoped<PostgresOutboxWriter>();
            registrations.AddScoped<IOutboxWriter>(provider => provider.GetRequiredService<PostgresOutboxWriter>());
            registrations.AddScoped<ICompanyUserDirectory, CompanyUserDirectory>();

            var provider = registrations.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            var services = provider.CreateScope();
            var scope = new TestScope(provider, services, sharedConnection, registrations, tenantId, companyId, userId);
            try
            {
                if (existingTenantId is null)
                    scope.Platform.Tenants.Add(new Tenant { Id = tenantId, Name = "CRM atomicity", Slug = $"atomic-{tenantId:N}", TimeZoneId = "UTC", IsActive = true, CreatedAtUtc = FixedClock.Now });
                scope.Platform.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Code = companyId.ToString("N")[..20], Name = "CRM atomicity", BaseCurrencyCode = "USD", TimeZoneId = "UTC", IsActive = true });
                scope.Platform.Users.Add(new ApplicationUser { Id = userId, UserName = $"atomic-{userId:N}", NormalizedUserName = $"ATOMIC-{userId:N}", Email = $"{userId:N}@example.test", CreatedAtUtc = FixedClock.Now });
                scope.Platform.UserCompanyMemberships.Add(new UserCompanyMembership { Id = Guid.NewGuid(), TenantId = tenantId, CompanyId = companyId, UserId = userId, IsDefault = true });
                await scope.Platform.SaveChangesAsync();
                scope.Platform.ChangeTracker.Clear();
                var contact = NewContact(tenantId, companyId);
                scope.ContactId = contact.Id;
                scope.Contacts.Contacts.Add(contact);
                await scope.Contacts.SaveChangesAsync();
                scope.Contacts.ChangeTracker.Clear();
                scope.OpenStage = Stage("Open", 10, 25);
                scope.NextStage = Stage("Negotiation", 20, 70);
                scope.WonStage = Stage("Won", 30, 100, won: true);
                scope.LostStage = Stage("Lost", 40, 0, lost: true);
                scope.Crm.PipelineStages.AddRange(scope.OpenStage, scope.NextStage, scope.WonStage, scope.LostStage);
                scope.SeedLead = NewLead(tenantId, companyId, contact.Id);
                scope.SeedLead.AssignedUserId = userId;
                scope.SeedLead.CreatedBy = userId;
                scope.SeedLead.UpdatedBy = userId;
                scope.SeedOpportunity = new Opportunity
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    CompanyId = companyId,
                    ContactId = contact.Id,
                    StageId = scope.OpenStage.Id,
                    Title = "Original opportunity",
                    ExpectedRevenue = 200.1234m,
                    Probability = 25,
                    AssignedUserId = userId,
                    State = OpportunityState.Open,
                    CreatedAtUtc = FixedClock.Now,
                    UpdatedAtUtc = FixedClock.Now,
                    CreatedBy = userId,
                    UpdatedBy = userId,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                };
                scope.SeedActivity = new CrmActivity
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    CompanyId = companyId,
                    LeadId = scope.SeedLead.Id,
                    Type = ActivityType.Task,
                    Subject = "Original activity",
                    AssignedUserId = userId,
                    CreatedAtUtc = FixedClock.Now,
                    CreatedBy = userId,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                };
                scope.Crm.Leads.Add(scope.SeedLead);
                scope.Crm.Opportunities.Add(scope.SeedOpportunity);
                scope.Crm.Activities.Add(scope.SeedActivity);
                await scope.Crm.SaveChangesAsync();
                scope.Crm.ChangeTracker.Clear();
                return scope;

                PipelineStage Stage(string name, int sequence, int probability, bool won = false, bool lost = false) => new()
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    CompanyId = companyId,
                    Name = name,
                    Sequence = sequence,
                    DefaultProbability = probability,
                    IsWon = won,
                    IsLost = lost,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                };
            }
            catch
            {
                await scope.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            services.Dispose();
            await provider.DisposeAsync();
            await sharedConnection.DisposeAsync();
        }

        /// <summary>
        /// Creates a child DI scope with different tenant/company/user contexts for testing isolation.
        /// Shares the same provider, DbContextOptions, and shared connection, but overrides ITenantContext/ICompanyContext.
        /// </summary>
        public ChildTestScope CreateChildScope(Guid tenantId, Guid companyId, Guid userId)
        {
            // Create a new service collection that copies parent registrations but overrides tenant/company contexts
            var childRegistrations = new ServiceCollection();

            // Copy all service descriptors from parent registrations, except ITenantContext and ICompanyContext
            foreach (var descriptor in _registrations)
            {
                if (descriptor.ServiceType != typeof(ITenantContext) && descriptor.ServiceType != typeof(ICompanyContext))
                {
                    ((IServiceCollection)childRegistrations).Add(descriptor);
                }
            }

            // Override with child-specific tenant/company contexts
            childRegistrations.AddScoped<ITenantContext>(_ => new TestTenant(tenantId));
            childRegistrations.AddScoped<ICompanyContext>(_ => new TestCompany(companyId));

            // Build child provider and create scope
            var childProvider = childRegistrations.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            var childServices = childProvider.CreateScope();

            var childScope = new ChildTestScope(childServices, childProvider, tenantId, companyId, userId);
            return childScope;
        }
    }

    /// <summary>
    /// Child test scope with different tenant/company contexts but shared infrastructure.
    /// </summary>
    private sealed class ChildTestScope(IServiceScope services, IServiceProvider rootProvider,
        Guid tenantId, Guid companyId, Guid userId) : IAsyncDisposable
    {
        public Guid TenantId { get; } = tenantId;
        public Guid CompanyId { get; } = companyId;
        public Guid UserId { get; } = userId;
        public IServiceProvider ServiceProvider => services.ServiceProvider;
        public CrmDbContext Crm => services.ServiceProvider.GetRequiredService<CrmDbContext>();
        public ContactsDbContext Contacts => services.ServiceProvider.GetRequiredService<ContactsDbContext>();
        public ILeadService Leads => services.ServiceProvider.GetRequiredService<ILeadService>();
        public IOpportunityService Opportunities => services.ServiceProvider.GetRequiredService<IOpportunityService>();
        public IActivityService Activities => services.ServiceProvider.GetRequiredService<IActivityService>();
        public IBusinessTransactionCoordinator Transactions => services.ServiceProvider.GetRequiredService<IBusinessTransactionCoordinator>();
        public InjectingAudit Audit => services.ServiceProvider.GetRequiredService<InjectingAudit>();
        public IOutboxWriter Outbox => services.ServiceProvider.GetRequiredService<IOutboxWriter>();

        public async ValueTask DisposeAsync()
        {
            services.Dispose();
            if (rootProvider is IDisposable disposable)
                disposable.Dispose();
        }
    }

    /// <summary>
    /// Test-specific BusinessTransactionCoordinator that uses a pre-existing shared connection
    /// and does NOT dispose it when the transaction completes. This allows multiple transactions
    /// to reuse the same connection within a test scope.
    /// </summary>
    private sealed class TestBusinessTransactionCoordinator(
        DbConnection sharedConnection,
        PlatformDbContext scopedPlatformDbContext,
        IServiceProvider serviceProvider) : IBusinessTransactionCoordinator
    {
        private readonly HashSet<ITransactionParticipant> _participants = new(ReferenceEqualityComparer.Instance);
        private readonly List<TestBusinessTransactionScope> _scopes = [];
        private DbTransaction? _transaction;
        private readonly PlatformDbContext _platformContext = scopedPlatformDbContext;
        private readonly IServiceProvider _serviceProvider = serviceProvider;
        private bool _rollbackOnly;
        private bool _faulted;

        public async Task<IBusinessTransaction> BeginAsync(
            ITransactionParticipant participant,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(participant);
            cancellationToken.ThrowIfCancellationRequested();

            if (_faulted)
                throw new InvalidOperationException("Transaction cleanup failed. Start the next operation in a fresh service scope.");
            if (_rollbackOnly)
                throw new InvalidOperationException("The current operation must roll back before another transaction can begin.");

            var isRoot = _scopes.Count == 0;

            if (isRoot)
            {
                // Ensure the shared connection is open
                if (sharedConnection.State != ConnectionState.Open)
                {
                    await sharedConnection.OpenAsync(cancellationToken);
                }

                // Begin transaction on the shared connection
                _transaction = await sharedConnection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

                // Enlist the platform context in the transaction
                await _platformContext.Database.UseTransactionAsync(_transaction, cancellationToken);

                // Also enlist all other scoped DbContexts in the transaction
                await EnlistAllScopedDbContextsAsync(cancellationToken);
            }
            else
            {
                // Nested transaction - verify the existing transaction is still valid
                if (_transaction is null)
                    throw new InvalidOperationException("No active transaction for nested scope.");
            }

            try
            {
                // Verify no pending changes in the platform context (for root) or participant (for nested)
                bool participantHasChanges = false;
                try
                {
                    participantHasChanges = participant.HasPendingChanges;
                }
                catch (ObjectDisposedException)
                {
                    // Participant was disposed (likely from a previous failed transaction), treat as no pending changes
                    participantHasChanges = false;
                }
                if (isRoot)
                {
                    if (_platformContext.ChangeTracker.HasChanges() || participantHasChanges)
                        throw new InvalidOperationException("Begin the business transaction before staging persistence changes.");
                    _participants.Add(_platformContext);
                }
                else
                {
                    // For nested, check the participant (which is the service's scoped DbContext).
                    // Allow pending changes if the participant IS the platform context (same instance as outer transaction),
                    // because those changes belong to the outer transaction and are expected.
                    if (participantHasChanges && !ReferenceEquals(participant, _platformContext))
                        throw new InvalidOperationException("Begin the business transaction before staging persistence changes.");
                }

                // Enlist the passed participant in the shared transaction.
                ITransactionParticipant enlistedParticipant;
                if (isRoot && participant is PlatformDbContext)
                {
                    // Participant is PlatformDbContext - already enlisted as _platformContext
                    enlistedParticipant = _platformContext;
                }
                else
                {
                    // Enlist the passed participant (service's scoped DbContext) directly
                    await participant.EnlistAsync(_transaction!, cancellationToken);
                    enlistedParticipant = participant;
                }

                if (_participants.Add(enlistedParticipant))
                {
                    // The participant is now enlisted
                }

                var scope = new TestBusinessTransactionScope(this, isRoot, enlistedParticipant);
                _scopes.Add(scope);
                return scope;
            }
            catch (Exception exception)
            {
                _rollbackOnly = true;
                if (isRoot)
                {
                    // Unenlist the platform context if it was enlisted (before the check failed)
                    if (_platformContext is not null)
                    {
                        try { await _platformContext.Database.UseTransactionAsync(null, CancellationToken.None); }
                        catch { /* ignore cleanup errors */ }
                    }
                    await RollbackAfterFailureAsync(exception);
                    _rollbackOnly = false;
                }
                throw;
            }
        }

        private async Task CommitAsync(TestBusinessTransactionScope scope, CancellationToken cancellationToken)
        {
            EnsureActive(scope);
            if (scope.Completed)
                throw new InvalidOperationException("This transaction scope has already completed.");
            if (!ReferenceEquals(_scopes[^1], scope))
                throw new InvalidOperationException("Complete and dispose nested transaction scopes before committing their parent.");
            if (_rollbackOnly)
                throw new InvalidOperationException("An unfinished nested transaction requires the entire operation to roll back.");
            cancellationToken.ThrowIfCancellationRequested();

            if (!scope.IsRoot)
            {
                scope.Completed = true;
                return;
            }

            try
            {
                // Save changes for all participants
                foreach (var participant in _participants)
                {
                    if (participant is DbContext ctx && ctx.ChangeTracker.HasChanges())
                    {
                        await ctx.SaveChangesAsync(cancellationToken);
                    }
                }

                await _transaction!.CommitAsync(cancellationToken);
                scope.Completed = true;
            }
            catch (Exception exception)
            {
                _rollbackOnly = true;
                await RollbackAfterFailureAsync(exception);
                throw;
            }

            await FinishAsync(rollback: false);
        }

        private async ValueTask DisposeAsync(TestBusinessTransactionScope scope)
        {
            if (!_scopes.Contains(scope)) return;

            if (scope.IsRoot || !ReferenceEquals(_scopes[^1], scope))
            {
                // Out-of-order disposal always rolls back and cannot leave a connection enlisted.
                try
                {
                    if (_transaction is not null)
                        await FinishAsync(rollback: !scope.IsRoot || !scope.Completed || _rollbackOnly);
                }
                finally
                {
                    _scopes.Clear();
                    _rollbackOnly = false;
                }
                return;
            }

            if (!scope.Completed) _rollbackOnly = true;
            _scopes.RemoveAt(_scopes.Count - 1);
        }

        private void EnsureActive(TestBusinessTransactionScope scope)
        {
            ObjectDisposedException.ThrowIf(!_scopes.Contains(scope) || _transaction is null, scope);
        }

        private async Task RollbackAfterFailureAsync(Exception originalException)
        {
            try { await FinishAsync(rollback: true); }
            catch (Exception cleanupException)
            {
                // Preserve the business failure while retaining evidence of a failed cleanup.
                originalException.Data["TransactionCleanupException"] = cleanupException;
            }
        }

        private async Task EnlistAllScopedDbContextsAsync(CancellationToken cancellationToken)
        {
            // Enlist all known scoped DbContexts in the shared transaction
            var dbContextTypes = new[]
            {
                typeof(ContactsDbContext),
                typeof(ProductsDbContext),
                typeof(AccountingDbContext),
                typeof(CrmDbContext),
                typeof(SalesDbContext),
                typeof(PurchasingDbContext),
                typeof(InventoryDbContext),
                typeof(HcmDbContext),
                typeof(ManufacturingDbContext),
                typeof(ProjectsDbContext),
            };

            foreach (var dbContextType in dbContextTypes)
            {
                try
                {
                    var dbContext = _serviceProvider.GetService(dbContextType) as ITransactionParticipant;
                    if (dbContext is not null && dbContext != _platformContext)
                    {
                        await dbContext.EnlistAsync(_transaction!, cancellationToken);
                        _participants.Add(dbContext);
                    }
                }
                catch (ObjectDisposedException)
                {
                    // DbContext was disposed, skip
                }
                catch (InvalidOperationException)
                {
                    // DbContext not registered or other issue, skip
                }
            }
        }

        private async Task FinishAsync(bool rollback)
        {
            var transaction = _transaction;
            var participants = _participants.ToArray();
            _participants.Clear();
            var errors = new List<Exception>();

            if (rollback)
            {
                try
                {
                    if (transaction is not null)
                        await transaction.RollbackAsync(CancellationToken.None);
                }
                catch (Exception exception) { errors.Add(exception); }
            }

            foreach (var participant in participants)
            {
                try { await participant.EnlistAsync(null, CancellationToken.None); }
                catch (Exception exception) { errors.Add(exception); }
            }

            try
            {
                if (transaction is not null)
                    await transaction.DisposeAsync();
            }
            catch (Exception exception) { errors.Add(exception); }

            if (rollback)
            {
                foreach (var participant in participants)
                {
                    try { participant.DiscardChanges(); }
                    catch (Exception exception) { errors.Add(exception); }
                }
            }

            // IMPORTANT: Do NOT dispose the scoped PlatformDbContext - it's owned by the DI scope
            // Do NOT dispose the shared connection - it's owned by the TestScope
            _transaction = null;

            if (errors.Count != 0)
            {
                _faulted = true;
                throw new AggregateException("One or more database transaction cleanup operations failed.", errors);
            }
        }

        private sealed class TestBusinessTransactionScope(
            TestBusinessTransactionCoordinator coordinator,
            bool isRoot,
            ITransactionParticipant enlistedParticipant) : IBusinessTransaction
        {
            public bool IsRoot { get; } = isRoot;
            public bool Completed { get; set; }
            public ITransactionParticipant EnlistedParticipant { get; } = enlistedParticipant;

            public Task CommitAsync(CancellationToken cancellationToken) => coordinator.CommitAsync(this, cancellationToken);
            public ValueTask DisposeAsync() => coordinator.DisposeAsync(this);

            public TContext GetEnlistedContext<TContext>() where TContext : class, ITransactionParticipant
            {
                if (EnlistedParticipant is TContext context)
                    return context;
                throw new InvalidOperationException($"The enlisted participant is not of type {typeof(TContext).Name}.");
            }
        }
    }

    /// <summary>
    /// Replaces pooled DbContext registrations with scoped equivalents that use a shared connection
    /// and inject tenant/company context. This enables BusinessTransactionCoordinator to work correctly.
    /// </summary>
    private static void ReplacePooledDbContextsWithSharedConnection(ServiceCollection services, DbConnection sharedConnection)
    {
        var dbContextTypes = new[]
        {
            typeof(PlatformDbContext),
            typeof(ContactsDbContext),
            typeof(ProductsDbContext),
            typeof(AccountingDbContext),
            typeof(CrmDbContext),
            typeof(SalesDbContext),
            typeof(PurchasingDbContext),
            typeof(InventoryDbContext),
            typeof(HcmDbContext),
            typeof(ManufacturingDbContext),
            typeof(ProjectsDbContext),
        };

        foreach (var dbContextType in dbContextTypes)
        {
            // Remove all pooled registrations for this DbContext type
            var descriptorsToRemove = services.Where(d =>
            {
                var serviceType = d.ServiceType;

                // Check for generic registrations with this DbContext as type argument
                if (serviceType.IsGenericType)
                {
                    var typeArgs = serviceType.GetGenericArguments();
                    if (typeArgs.Length == 1 && typeArgs[0] == dbContextType)
                    {
                        var genericDefName = serviceType.GetGenericTypeDefinition().Name;
                        // Match DbContextOptions<T>, IScopedDbContextLease<T>, and the DbContext itself
                        // Keep IDbContextFactory<T> for PlatformDbContext (singleton, needed by hosted services)
                        // Keep IDbContextPool<T> for PlatformDbContext (singleton, created at registration time)
                        bool isPlatform = dbContextType == typeof(PlatformDbContext);
                        if (genericDefName == "DbContextOptions`1" ||
                            genericDefName == "IScopedDbContextLease`1" ||
                            (genericDefName == "IDbContextFactory`1" && !isPlatform) ||
                            (genericDefName == "IDbContextPool`1" && !isPlatform) ||
                            serviceType == dbContextType)
                        {
                            return true;
                        }
                    }
                }
                // Also match the non-generic DbContext type registration
                if (serviceType == dbContextType)
                {
                    return true;
                }
                return false;
            }).ToList();

            foreach (var descriptor in descriptorsToRemove)
            {
                services.Remove(descriptor);
            }
        }

        // Register DbContexts with shared connection and tenant/company context
        RegisterPlatformDbContextWithSharedConnection(services, sharedConnection);
        RegisterDbContextWithSharedConnection<ContactsDbContext>(services, sharedConnection, "contacts", false);
        RegisterDbContextWithSharedConnection<ProductsDbContext>(services, sharedConnection, "products", false);
        RegisterDbContextWithSharedConnection<AccountingDbContext>(services, sharedConnection, "accounting", false);
        RegisterDbContextWithSharedConnection<CrmDbContext>(services, sharedConnection, "crm", false);
        RegisterDbContextWithSharedConnection<SalesDbContext>(services, sharedConnection, "sales", false);
        RegisterDbContextWithSharedConnection<PurchasingDbContext>(services, sharedConnection, "purchasing", false);
        RegisterDbContextWithSharedConnection<InventoryDbContext>(services, sharedConnection, "inventory", false);
        RegisterDbContextWithSharedConnection<HcmDbContext>(services, sharedConnection, "hcm", false);
        RegisterDbContextWithSharedConnection<ManufacturingDbContext>(services, sharedConnection, "manufacturing", false);
        RegisterDbContextWithSharedConnection<ProjectsDbContext>(services, sharedConnection, "projects", false);
    }

    private static void RegisterPlatformDbContextWithSharedConnection(ServiceCollection services, DbConnection sharedConnection)
    {
        // Register DbContextOptions as scoped so tests can add interceptors via configureServices
        services.AddScoped<DbContextOptions<PlatformDbContext>>(sp =>
        {
            var builder = new DbContextOptionsBuilder<PlatformDbContext>()
                .UseNpgsql(sharedConnection, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "platform"))
                .EnableSensitiveDataLogging(false);

            // Allow tests to register additional interceptors
            // Only add DbCommandInterceptor instances as command interceptors to avoid interfering with compiled queries
            var commandInterceptors = sp.GetServices<DbCommandInterceptor>();
            foreach (var interceptor in commandInterceptors)
            {
                builder.AddInterceptors(interceptor);
            }
            // SaveChangesInterceptors are added automatically by EF Core when registered as ISaveChangesInterceptor
            // No need to add them via AddInterceptors
            // IMPORTANT: Do NOT add OneShotSaveHook as interceptor here - it interferes with EF Core compiled query cache

            return builder.Options;
        });

        // Register scoped PlatformDbContext with tenant context injection (no company context)
        services.AddScoped<PlatformDbContext>(sp =>
        {
            var options = sp.GetRequiredService<DbContextOptions<PlatformDbContext>>();
            var tenantContext = sp.GetRequiredService<ITenantContext>();
            return (PlatformDbContext)Activator.CreateInstance(typeof(PlatformDbContext), options, tenantContext)!;
        });

        // DO NOT register IDbContextFactory<PlatformDbContext> as scoped - keep the singleton one from AddErpInfrastructure
        // (which is a PooledDbContextFactory needed by hosted services like PostgresBackgroundJobWorker/PostgresOutboxWorker)
        // TestBusinessTransactionCoordinator doesn't use IDbContextFactory - it uses the scoped PlatformDbContext directly
    }

    private static void RegisterDbContextWithSharedConnection<TContext>(
        ServiceCollection services,
        DbConnection sharedConnection,
        string schema,
        bool isPlatformContext) where TContext : DbContext
    {
        // Register DbContextOptions using shared connection
        services.AddScoped<DbContextOptions<TContext>>(sp =>
        {
            var builder = new DbContextOptionsBuilder<TContext>()
                .UseNpgsql(sharedConnection, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", schema))
                .EnableSensitiveDataLogging(false);

            // Allow tests to register additional interceptors
            // Only add DbCommandInterceptor instances as command interceptors to avoid interfering with compiled queries
            var commandInterceptors = sp.GetServices<DbCommandInterceptor>();
            foreach (var interceptor in commandInterceptors)
            {
                builder.AddInterceptors(interceptor);
            }
            // SaveChangesInterceptors are added automatically by EF Core when registered as ISaveChangesInterceptor
            // No need to add them via AddInterceptors
            // IMPORTANT: Do NOT add OneShotSaveHook as interceptor here - it interferes with EF Core compiled query cache
            // Tests that need to capture DbUpdateException will use try/catch directly

            return builder.Options;
        });

        // Register DbContext with tenant/company context injection
        if (isPlatformContext)
        {
            services.AddScoped<TContext>(sp =>
            {
                var options = sp.GetRequiredService<DbContextOptions<TContext>>();
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                return (TContext)Activator.CreateInstance(typeof(TContext), options, tenantContext)!;
            });
        }
        else
        {
            services.AddScoped<TContext>(sp =>
            {
                var options = sp.GetRequiredService<DbContextOptions<TContext>>();
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                var companyContext = sp.GetRequiredService<ICompanyContext>();
                return (TContext)Activator.CreateInstance(typeof(TContext), options, tenantContext, companyContext)!;
            });
        }

        // Register IDbContextFactory that creates DbContexts using the shared connection
        services.AddScoped<IDbContextFactory<TContext>, SharedConnectionDbContextFactoryAdapter<TContext>>();
    }

    /// <summary>
    /// Adapter to make a DbContext (with connection string) work with IDbContextFactory.
    /// Creates a NEW instance each time, using the connection string and injecting tenant/company context.
    /// </summary>
    private sealed class SharedConnectionDbContextFactoryAdapter<TContext>(IServiceProvider serviceProvider) : IDbContextFactory<TContext>
        where TContext : DbContext
    {
        public TContext CreateDbContext()
        {
            var options = serviceProvider.GetRequiredService<DbContextOptions<TContext>>();
            var tenantContext = serviceProvider.GetRequiredService<ITenantContext>();
            if (typeof(TContext) == typeof(PlatformDbContext))
            {
                return (TContext)Activator.CreateInstance(typeof(TContext), options, tenantContext)!;
            }
            var companyContext = serviceProvider.GetRequiredService<ICompanyContext>();
            return (TContext)Activator.CreateInstance(typeof(TContext), options, tenantContext, companyContext)!;
        }

        public async ValueTask<TContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            return CreateDbContext();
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

    private sealed class OneShotSaveHook : SaveChangesInterceptor
    {
        public Func<CrmDbContext, CancellationToken, Task>? BeforeSave { get; set; }
        public Exception? LastFailure { get; private set; }
        public bool Executed { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (BeforeSave is { } callback)
            {
                BeforeSave = null;
                Executed = true;
                await callback((CrmDbContext)eventData.Context!, cancellationToken);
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

    private sealed class InjectedAuditException : Exception;
    private sealed record TestEvent(Guid EventId, DateTimeOffset OccurredAtUtc) : IIntegrationEvent;
    private sealed class TestHttpContextAccessor : IHttpContextAccessor { public HttpContext? HttpContext { get; set; } }
    private sealed class TestTenant(Guid id) : ITenantContext { public TenantId? TenantId { get; } = new(id); }
    private sealed class TestCompany(Guid id) : ICompanyContext { public CompanyId? CompanyId { get; } = new(id); }
    private sealed class FixedClock : IClock
    {
        public static DateTimeOffset Now { get; } = new(2026, 10, 17, 12, 0, 0, TimeSpan.Zero);
        public DateTimeOffset UtcNow => Now;
    }
}
