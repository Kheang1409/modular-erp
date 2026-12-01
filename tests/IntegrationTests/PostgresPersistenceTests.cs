using Erp.Abstractions.Context;
using System.Security.Claims;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Modules;
using Erp.Abstractions.Security;
using Erp.Abstractions.Sequences;
using Erp.Abstractions.Currencies;
using Erp.Abstractions.Files;
using Erp.Abstractions.Jobs;
using Erp.Abstractions.Events;
using Erp.Abstractions.Operations;
using Erp.Infrastructure.Auditing;
using Erp.Infrastructure.Persistence;
using Erp.Infrastructure.Security;
using Erp.Infrastructure.Sequences;
using Erp.Infrastructure.Currencies;
using Erp.Infrastructure.Files;
using Erp.Infrastructure.Jobs;
using Erp.Infrastructure.Events;
using Erp.Infrastructure.Operations;
using Erp.ModuleSystem;
using Erp.Modules.Sample;
using Erp.SharedKernel;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Erp.IntegrationTests;

public sealed class PostgresPersistenceTests : IClassFixture<StandaloneTestFixture>
{
    private readonly StandaloneTestFixture _fixture;

    public PostgresPersistenceTests(StandaloneTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task PlatformModelCreatesAndRoundTripsTenantInPostgres()
    {
        // Test tenant isolation - tenantA can see its data
        var tenantA = TenantId.New();
        var tenantB = TenantId.New();
        var companyAId = CompanyId.New();
        var companyBId = CompanyId.New();
        var roleA = Guid.NewGuid();
        var roleB = Guid.NewGuid();
        var userA = Guid.NewGuid();
        var userB = Guid.NewGuid();

        // Create tenants and companies using the fixture's service provider
        using var seedScope = _fixture.CreateScope();
        var seedDb = _fixture.GetRequiredService<PlatformDbContext>(seedScope);

        seedDb.Tenants.AddRange(
            new Tenant { Id = tenantA.Value, Name = "Tenant A", Slug = "tenant-a", TimeZoneId = "UTC", IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow },
            new Tenant { Id = tenantB.Value, Name = "Tenant B", Slug = "tenant-b", TimeZoneId = "UTC", IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow });
        var companyA = CompanyFor(tenantA.Value, "A");
        var tenantBCompany = CompanyFor(tenantB.Value, "B");
        companyA.Id = companyAId.Value;
        tenantBCompany.Id = companyBId.Value;
        seedDb.Companies.AddRange(companyA, tenantBCompany);
        seedDb.Users.AddRange(UserFor(userA, "a@example.test"), UserFor(userB, "b@example.test"));
        seedDb.UserCompanyMemberships.AddRange(
            MembershipFor(userA, tenantA.Value, companyA.Id),
            MembershipFor(userB, tenantB.Value, tenantBCompany.Id));
        seedDb.Roles.AddRange(
            RoleFor(roleA, tenantA.Value, "Manager A", isSystem: true),
            RoleFor(roleB, tenantB.Value, "Manager B"));
        seedDb.RolePermissions.AddRange(
            new RolePermissionAssignment { TenantId = tenantA.Value, RoleId = roleA, Permission = "sample.read" },
            new RolePermissionAssignment { TenantId = tenantB.Value, RoleId = roleB, Permission = "sample.read" });
        seedDb.AuditLogs.AddRange(
            AuditFor(tenantA.Value, "tenant-a-event"),
            AuditFor(tenantB.Value, "tenant-b-event"));
        seedDb.UserRoles.Add(new IdentityUserRole<Guid> { UserId = userA, RoleId = roleA });
        await seedDb.SaveChangesAsync(CancellationToken.None);

        // Test tenant isolation - tenantA can see its data
        using var tenantAScope = _fixture.CreateScope(tenantA, companyAId);
        var tenantADb = _fixture.GetRequiredService<PlatformDbContext>(tenantAScope);
        Assert.Equal("A", await tenantADb.Companies.Select(x => x.Code).SingleAsync(CancellationToken.None));
        Assert.Equal("Manager A", await tenantADb.Roles.Select(x => x.Name).SingleAsync(CancellationToken.None));
        Assert.Equal(roleA, await tenantADb.RolePermissions.Select(x => x.RoleId).SingleAsync(CancellationToken.None));
        Assert.Equal("tenant-a-event", await tenantADb.AuditLogs.Select(x => x.EntityId).SingleAsync(CancellationToken.None));

        // Cross-tenant modification should fail
        var foreignCompany = await tenantADb.Companies.IgnoreQueryFilters().SingleAsync(x => x.TenantId == tenantB.Value);
        foreignCompany.Name = "Tampered";
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => tenantADb.SaveChangesAsync(CancellationToken.None));
        Assert.Contains("Cross-tenant", exception.Message, StringComparison.Ordinal);

        // System context (no tenant filter) can create invalid branch
        using var systemScope = _fixture.CreateScope();
        var systemDb = _fixture.GetRequiredService<PlatformDbContext>(systemScope);
        var companyB = await systemDb.Companies.IgnoreQueryFilters().SingleAsync(x => x.TenantId == tenantB.Value);
        systemDb.Branches.Add(new Branch
        {
            Id = Guid.NewGuid(),
            TenantId = tenantA.Value,
            CompanyId = companyB.Id,
            Name = "Invalid branch",
            Code = "INVALID",
            TimeZoneId = "UTC",
            IsActive = true
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => systemDb.SaveChangesAsync(CancellationToken.None));

        // Cross-tenant role modification should fail
        using var tenantARoleScope = _fixture.CreateScope(tenantA, companyAId);
        var tenantARoleDb = _fixture.GetRequiredService<PlatformDbContext>(tenantARoleScope);
        var foreignRole = await tenantARoleDb.Roles.IgnoreQueryFilters().SingleAsync(x => x.Id == roleB);
        foreignRole.Name = "Tampered role";
        var roleException = await Assert.ThrowsAsync<InvalidOperationException>(
            () => tenantARoleDb.SaveChangesAsync(CancellationToken.None));
        Assert.Contains("Cross-tenant", roleException.Message, StringComparison.Ordinal);

        // Audit log append-only test
        using var auditScope = _fixture.CreateScope(tenantA, companyAId);
        var auditDb = _fixture.GetRequiredService<PlatformDbContext>(auditScope);
        var auditEntry = await auditDb.AuditLogs.SingleAsync(CancellationToken.None);
        auditEntry.Action = "tampered";
        var auditException = await Assert.ThrowsAsync<InvalidOperationException>(
            () => auditDb.SaveChangesAsync(CancellationToken.None));
        Assert.Contains("append-only", auditException.Message, StringComparison.Ordinal);

        // Test role and organization administration services
        using var roleServiceScope = _fixture.CreateScope(tenantA, companyAId);
        var roleServiceDb = _fixture.GetRequiredService<PlatformDbContext>(roleServiceScope);
        var requestContext = new DefaultHttpContext { TraceIdentifier = "audit-test-correlation" };
        requestContext.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userA.ToString())], "test"));
        var tenantContext = StandaloneTestFixture.CreateTenantContext(tenantA);
        var companyContext = StandaloneTestFixture.CreateCompanyContext(companyAId);
        var auditLog = new AuditLogService(
            roleServiceDb,
            tenantContext,
            new EmptyCompanyContext(),
            new HttpContextAccessor { HttpContext = requestContext },
            new FixedClock(new DateTimeOffset(2026, 9, 13, 12, 0, 0, TimeSpan.Zero)));
        var roleService = new RoleAdministrationService(
            roleServiceDb,
            tenantContext,
            new EmptyPermissionRegistry(),
            auditLog);
        var tenantUsers = await roleService.ListUsersAsync(CancellationToken.None);
        var tenantUser = Assert.Single(tenantUsers);
        Assert.Equal(userA, tenantUser.UserId);
        await Assert.ThrowsAsync<ArgumentException>(() => roleService.SetUserRolesAsync(
            userA,
            new SetUserRolesRequest([roleB], [roleA]),
            CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => roleService.SetUserRolesAsync(
            userA,
            new SetUserRolesRequest([], [roleA]),
            CancellationToken.None));
        var createdRole = await roleService.CreateAsync(new CreateRoleRequest("Audited role", []), CancellationToken.None);
        var organizationService = new OrganizationAdministrationService(
            roleServiceDb, tenantContext, companyContext, auditLog,
            new HttpContextAccessor { HttpContext = requestContext });
        var secondCompany = await organizationService.CreateCompanyAsync(
            userA, new CreateCompanyRequest("Tenant A West", "A-WEST", "USD", "UTC"), CancellationToken.None);
        var tenantCompanies = await organizationService.ListCompaniesAsync(userA, CancellationToken.None);
        Assert.Equal(2, tenantCompanies.Count);
        Assert.All(tenantCompanies, company => Assert.True(company.IsMember));
        Assert.Equal(companyAId.Value, Assert.Single(tenantCompanies, company => company.IsCurrent).Id);
        Assert.False(await organizationService.SwitchCompanyAsync(userA, companyBId.Value, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => organizationService.CreateCompanyAsync(
            userB, new CreateCompanyRequest("Foreign creator", "FOREIGN", "USD", "UTC"), CancellationToken.None));

        var restrictedUserId = Guid.NewGuid();
        var restrictedCompany = CompanyFor(tenantA.Value, "A-RESTRICTED");
        using var restrictedSetupScope = _fixture.CreateScope();
        var restrictedSetupDb = _fixture.GetRequiredService<PlatformDbContext>(restrictedSetupScope);
        restrictedSetupDb.Users.Add(UserFor(restrictedUserId, "restricted@example.test"));
        restrictedSetupDb.Companies.Add(restrictedCompany);
        restrictedSetupDb.UserCompanyMemberships.Add(MembershipFor(restrictedUserId, tenantA.Value, restrictedCompany.Id));
        await restrictedSetupDb.SaveChangesAsync(CancellationToken.None);
        Assert.Equal(2, (await organizationService.ListCompaniesAsync(userA, CancellationToken.None)).Count);
        var directory = await organizationService.ListCompaniesAsync(userA, CancellationToken.None, includeAllCompanies: true);
        var restrictedSummary = Assert.Single(directory, company => company.Id == restrictedCompany.Id);
        Assert.False(restrictedSummary.IsMember);
        Assert.False(restrictedSummary.IsCurrent);
        Assert.Equal(1, restrictedSummary.MemberCount);
        Assert.False(await organizationService.SwitchCompanyAsync(userA, restrictedCompany.Id, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => organizationService.UpdateCompanyAsync(
            restrictedCompany.Id, new UpdateCompanyRequest(restrictedCompany.Name, restrictedCompany.Code, "UTC", false,
                restrictedSummary.Version), CancellationToken.None));

        var renamedCompany = await organizationService.UpdateCompanyAsync(secondCompany.Id,
            new UpdateCompanyRequest("Tenant A East", secondCompany.Code, "UTC", true, secondCompany.Version),
            CancellationToken.None);
        Assert.NotNull(renamedCompany);
        Assert.True(renamedCompany.IsMember);
        Assert.NotEqual(secondCompany.Version, renamedCompany.Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() => organizationService.UpdateCompanyAsync(secondCompany.Id,
            new UpdateCompanyRequest("Stale edit", secondCompany.Code, "UTC", true, secondCompany.Version),
            CancellationToken.None));
        var currentSummary = Assert.Single(tenantCompanies, company => company.Id == companyAId.Value);
        await Assert.ThrowsAsync<InvalidOperationException>(() => organizationService.UpdateCompanyAsync(companyAId.Value,
            new UpdateCompanyRequest(currentSummary.Name, currentSummary.Code, "UTC", false, currentSummary.Version),
            CancellationToken.None));
        Assert.True(await organizationService.SwitchCompanyAsync(userA, secondCompany.Id, CancellationToken.None));
        var activeReader = new OrganizationContextReader(roleServiceDb, tenantContext,
            companyContext);
        var activeOrganization = await activeReader.GetAsync(new UserId(userA), CancellationToken.None);
        Assert.Equal(companyAId.Value, activeOrganization!.CompanyId.Value);
        var renamedOrganization = await organizationService.UpdateOrganizationAsync(
            new UpdateOrganizationRequest("Organization A", "UTC", activeOrganization.TenantVersion), CancellationToken.None);
        Assert.Equal("Organization A", renamedOrganization.Name);
        await Assert.ThrowsAsync<InvalidOperationException>(() => organizationService.UpdateOrganizationAsync(
            new UpdateOrganizationRequest("Stale organization", "UTC", activeOrganization.TenantVersion), CancellationToken.None));

        var inactiveCompany = await organizationService.UpdateCompanyAsync(secondCompany.Id,
            new UpdateCompanyRequest(renamedCompany.Name, renamedCompany.Code, "UTC", false, renamedCompany.Version),
            CancellationToken.None);
        Assert.False(inactiveCompany!.IsActive);
        Assert.False(await organizationService.SwitchCompanyAsync(userA, secondCompany.Id, CancellationToken.None));
        Assert.Equal(companyAId.Value, (await new OrganizationContextReader(roleServiceDb)
            .GetAsync(new UserId(userA), CancellationToken.None))!.CompanyId.Value);
        Assert.Null(await new OrganizationContextReader(roleServiceDb, tenantContext,
            StandaloneTestFixture.CreateCompanyContext(new CompanyId(secondCompany.Id))).GetAsync(new UserId(userA), CancellationToken.None));

        // Identity and claims test
        using var identityScope = _fixture.CreateScope();
        var identityDb = _fixture.GetRequiredService<PlatformDbContext>(identityScope);
        var userManager = _fixture.GetRequiredService<UserManager<ApplicationUser>>(identityScope);
        var claimsFactory = new ErpUserClaimsPrincipalFactory(userManager, Options.Create(new IdentityOptions()),
            identityDb,
            new HttpContextAccessor { HttpContext = requestContext });
        var user = (await userManager.FindByIdAsync(userA.ToString()))!;
        var principal = await claimsFactory.CreateAsync(user);
        Assert.Equal(companyAId.ToString(), principal.FindFirstValue("company_id"));
        Assert.Equal(tenantA.ToString(), principal.FindFirstValue("tenant_id"));
        Assert.True(principal.HasClaim("permission", "sample.read"));

        await organizationService.UpdateCompanyAsync(secondCompany.Id,
            new UpdateCompanyRequest(inactiveCompany.Name, inactiveCompany.Code, "UTC", true, inactiveCompany.Version),
            CancellationToken.None);
        requestContext.User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, userA.ToString()),
            new Claim("tenant_id", tenantA.ToString()),
            new Claim("company_id", companyAId.ToString())], "test"));
        principal = await claimsFactory.CreateAsync(user);
        Assert.Equal(companyAId.ToString(), principal.FindFirstValue("company_id"));
        var anotherUserContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, userB.ToString()),
                new Claim("company_id", companyAId.ToString())], "test"))
        };
        var anotherFactory = new ErpUserClaimsPrincipalFactory(userManager, Options.Create(new IdentityOptions()),
            identityDb,
            new HttpContextAccessor { HttpContext = anotherUserContext });
        principal = await anotherFactory.CreateAsync(user);
        Assert.Equal(secondCompany.Id.ToString(), principal.FindFirstValue("company_id"));
        var updatedAccess = await roleService.SetUserCompaniesAsync(userA,
            new SetUserCompaniesRequest([companyAId.Value, secondCompany.Id], [companyAId.Value, secondCompany.Id], secondCompany.Id),
            CancellationToken.None);
        Assert.Equal(secondCompany.Id, updatedAccess!.DefaultCompanyId);
        Assert.Equal(new[] { companyAId.Value, secondCompany.Id }.OrderBy(id => id), updatedAccess.CompanyIds.OrderBy(id => id));
        var auditPage = await auditLog.ReadAsync(0, 100, CancellationToken.None);
        var createdAudit = Assert.Single(auditPage.Items, x => x.EntityId == createdRole.Id.ToString());
        Assert.Equal("role.created", createdAudit.Action);
        Assert.Equal(userA, createdAudit.UserId);
        Assert.Equal("audit-test-correlation", createdAudit.CorrelationId);

        var dbContextOptions = new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql(_fixture.ConnectionString).Options;
        var authenticationAudit = new AuthenticationAuditService(
            dbContextOptions,
            new HttpContextAccessor { HttpContext = requestContext },
            new FixedClock(new DateTimeOffset(2026, 9, 13, 12, 1, 0, TimeSpan.Zero)));
        Assert.True(await authenticationAudit.RecordSignInAsync(userA, succeeded: true, lockedOut: false, CancellationToken.None));
        Assert.True(await authenticationAudit.RecordLogoutAsync(userA, CancellationToken.None));
        Assert.False(await authenticationAudit.RecordSignInAsync(Guid.NewGuid(), succeeded: false, lockedOut: false, CancellationToken.None));

        var authenticationEntries = await auditLog.ReadAsync(0, 10, CancellationToken.None);
        Assert.Contains(authenticationEntries.Items, x => x.Action == "authentication.sign_in.succeeded" && x.UserId == userA);
        Assert.Contains(authenticationEntries.Items, x => x.Action == "authentication.logout" && x.UserId == userA);
        Assert.Equal(companyAId.Value, Assert.Single(authenticationEntries.Items,
            x => x.Action == "authentication.logout" && x.UserId == userA).CompanyId);

        // Sequence test
        var sequenceRequest = new SequenceRequest("sales.order", "SO-{yyyy}-", 6, new DateOnly(2026, 9, 13));
        var allocations = await Task.WhenAll(Enumerable.Range(0, 20).Select(async _ =>
        {
            using var sequenceScope = _fixture.CreateScope(tenantA, companyAId);
            var sequenceDb = _fixture.GetRequiredService<PlatformDbContext>(sequenceScope);
            var service = new PostgresSequenceService(
                sequenceDb,
                StandaloneTestFixture.CreateTenantContext(tenantA),
                StandaloneTestFixture.CreateCompanyContext(companyAId));
            return await service.NextAsync(sequenceRequest, CancellationToken.None);
        }));
        Assert.Equal(20, allocations.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("SO-2026-000001", allocations);
        Assert.Contains("SO-2026-000020", allocations);

        // Tenant B sequence isolation
        using var tenantBSequenceScope = _fixture.CreateScope(tenantB, companyBId);
        var tenantBSequenceDb = _fixture.GetRequiredService<PlatformDbContext>(tenantBSequenceScope);
        var tenantBSequence = new PostgresSequenceService(
            tenantBSequenceDb,
            StandaloneTestFixture.CreateTenantContext(tenantB),
            StandaloneTestFixture.CreateCompanyContext(companyBId));
        Assert.Equal("SO-2026-000001", await tenantBSequence.NextAsync(sequenceRequest, CancellationToken.None));

        // Currency test
        using var currencyScope = _fixture.CreateScope(tenantA, companyAId);
        var currencyDb = _fixture.GetRequiredService<PlatformDbContext>(currencyScope);
        var currencyAudit = new AuditLogService(
            currencyDb, tenantContext, companyContext,
            new HttpContextAccessor { HttpContext = requestContext },
            new FixedClock(new DateTimeOffset(2026, 9, 13, 12, 2, 0, TimeSpan.Zero)));
        var currencyService = new CurrencyConfigurationService(
            currencyDb, tenantContext, companyContext, currencyAudit,
            _fixture.CreateBusinessTransactionCoordinator());
        var usd = await currencyService.ConfigureAsync(
            new ConfigureCurrencyRequest("usd", "US Dollar", "$", 2, true), CancellationToken.None);
        var khr = await currencyService.ConfigureAsync(
            new ConfigureCurrencyRequest("khr", "Cambodian Riel", "៛", 0, true), CancellationToken.None);
        var configuration = await currencyService.SetBaseCurrencyAsync(
            new SetBaseCurrencyRequest("KHR", "USD"), CancellationToken.None);
        Assert.Equal("KHR", configuration.BaseCurrencyCode);
        Assert.Equal(2, configuration.Currencies.Count);
        var rate = await currencyService.AddExchangeRateAsync(
            new AddExchangeRateRequest("USD", "KHR", 4100.25m, new DateOnly(2026, 9, 13)), CancellationToken.None);
        Assert.Equal(4100.25m, rate.Rate);
        await Assert.ThrowsAsync<InvalidOperationException>(() => currencyService.ConfigureAsync(
            new ConfigureCurrencyRequest("USD", "Changed", "$", 2, true, "stale"), CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => currencyService.AddExchangeRateAsync(
            new AddExchangeRateRequest("USD", "KHR", 4200m, new DateOnly(2026, 9, 13)), CancellationToken.None));

        // Currency isolation test
        using var isolatedCurrencyScope = _fixture.CreateScope(tenantB, companyBId);
        var isolatedCurrencyDb = _fixture.GetRequiredService<PlatformDbContext>(isolatedCurrencyScope);
        var isolatedCurrencyService = new CurrencyConfigurationService(
            isolatedCurrencyDb, StandaloneTestFixture.CreateTenantContext(tenantB), StandaloneTestFixture.CreateCompanyContext(companyBId),
            new AuditLogService(isolatedCurrencyDb, StandaloneTestFixture.CreateTenantContext(tenantB), StandaloneTestFixture.CreateCompanyContext(companyBId),
                new HttpContextAccessor(), new FixedClock(DateTimeOffset.UtcNow)),
            _fixture.CreateBusinessTransactionCoordinator());
        Assert.Empty((await isolatedCurrencyService.GetAsync(CancellationToken.None)).Currencies);
        Assert.Equal("USD", (await isolatedCurrencyService.GetAsync(CancellationToken.None)).BaseCurrencyCode);

        // Attachment test
        var storageRoot = Path.Combine(Path.GetTempPath(), "erp-attachment-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var localStorage = new LocalFileStorage(storageRoot);
            using var attachmentScope = _fixture.CreateScope(tenantA, companyAId);
            var attachmentDb = _fixture.GetRequiredService<PlatformDbContext>(attachmentScope);
            var attachmentAudit = new AuditLogService(
                attachmentDb, tenantContext, companyContext,
                new HttpContextAccessor { HttpContext = requestContext },
                new FixedClock(new DateTimeOffset(2026, 9, 13, 12, 3, 0, TimeSpan.Zero)));
            var attachmentService = new AttachmentService(
                attachmentDb, tenantContext, companyContext,
                new HttpContextAccessor { HttpContext = requestContext },
                new FixedClock(new DateTimeOffset(2026, 9, 13, 12, 3, 0, TimeSpan.Zero)),
                localStorage, Options.Create(new FileStorageOptions { MaximumFileSizeBytes = 1024 }), attachmentAudit);
            var bytes = Encoding.UTF8.GetBytes("invoice attachment");
            await using var upload = new MemoryStream(bytes);
            var attachment = await attachmentService.UploadAsync(
                new UploadAttachmentRequest("invoice.txt", "text/plain", bytes.Length, "Invoice", "INV-1"),
                upload, CancellationToken.None);
            Assert.Equal("invoice.txt", Assert.Single(await attachmentService.ListAsync("Invoice", "INV-1", CancellationToken.None)).FileName);
            var download = await attachmentService.GetDownloadAsync(attachment.Id, CancellationToken.None);
            Assert.NotNull(download);
            await using var downloaded = new MemoryStream();
            await localStorage.ReadAsync(download.StorageKey, downloaded, CancellationToken.None);
            Assert.Equal(bytes, downloaded.ToArray());

            // Tenant B attachment isolation
            using var tenantBAttachmentScope = _fixture.CreateScope(tenantB, companyBId);
            var tenantBAttachmentDb = _fixture.GetRequiredService<PlatformDbContext>(tenantBAttachmentScope);
            var tenantBAttachmentService = new AttachmentService(
                tenantBAttachmentDb, StandaloneTestFixture.CreateTenantContext(tenantB), StandaloneTestFixture.CreateCompanyContext(companyBId),
                new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = requestContext.User } },
                new FixedClock(DateTimeOffset.UtcNow), localStorage,
                Options.Create(new FileStorageOptions { MaximumFileSizeBytes = 1024 }),
                new AuditLogService(tenantBAttachmentDb, StandaloneTestFixture.CreateTenantContext(tenantB), StandaloneTestFixture.CreateCompanyContext(companyBId),
                    new HttpContextAccessor(), new FixedClock(DateTimeOffset.UtcNow)));
            Assert.Null(await tenantBAttachmentService.GetDownloadAsync(attachment.Id, CancellationToken.None));
        }
        finally
        {
            if (Directory.Exists(storageRoot)) Directory.Delete(storageRoot, recursive: true);
        }

        // Background job test
        var jobRegistry = new BackgroundJobRegistry();
        jobRegistry.Add<SampleHeartbeatJob, SampleHeartbeatPayload>("erp.sample.heartbeat");
        jobRegistry.Add<FailingJob, FailingPayload>("erp.tests.failing");
        using var schedulerScope = _fixture.CreateScope(tenantA, companyAId);
        var schedulerDb = _fixture.GetRequiredService<PlatformDbContext>(schedulerScope);
        var scheduler = new PostgresBackgroundJobScheduler(
            schedulerDb, tenantContext, companyContext, jobRegistry,
            new HttpContextAccessor { HttpContext = requestContext },
            new FixedClock(new DateTimeOffset(2026, 9, 13, 12, 4, 0, TimeSpan.Zero)));
        var scheduledId = await scheduler.EnqueueAsync(
            "erp.sample.heartbeat", new SampleHeartbeatPayload("integration"),
            idempotencyKey: "heartbeat-integration", cancellationToken: CancellationToken.None);
        var duplicateId = await scheduler.EnqueueAsync(
            "erp.sample.heartbeat", new SampleHeartbeatPayload("ignored duplicate"),
            idempotencyKey: "heartbeat-integration", cancellationToken: CancellationToken.None);
        Assert.Equal(scheduledId, duplicateId);

        // Use the fixture's service provider for workers
        using var workerScope = _fixture.CreateScope();
        var workerProvider = _fixture.SharedServiceProvider;
        var worker = new PostgresBackgroundJobWorker(
            workerProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(),
            workerProvider.GetRequiredService<IServiceScopeFactory>(), jobRegistry,
            Options.Create(new BackgroundJobOptions { Enabled = true, LeaseSeconds = 30 }),
            TimeProvider.System, NullLogger<PostgresBackgroundJobWorker>.Instance);
        Assert.True(await worker.ExecuteNextAsync(CancellationToken.None));
        using var jobCheckScope = _fixture.CreateScope();
        var jobCheckDb = _fixture.GetRequiredService<PlatformDbContext>(jobCheckScope);
        var completedJob = await jobCheckDb.BackgroundJobs.IgnoreQueryFilters().SingleAsync(x => x.Id == scheduledId);
        Assert.Equal("succeeded", completedJob.State);
        Assert.Equal(1, completedJob.Attempts);
        Assert.NotNull(completedJob.CompletedAtUtc);

        var failingId = await scheduler.EnqueueAsync(
            "erp.tests.failing", new FailingPayload("expected"), maxAttempts: 1,
            cancellationToken: CancellationToken.None);
        Assert.True(await worker.ExecuteNextAsync(CancellationToken.None));
        jobCheckDb.ChangeTracker.Clear();
        var failedJob = await jobCheckDb.BackgroundJobs.IgnoreQueryFilters().SingleAsync(x => x.Id == failingId);
        Assert.Equal("dead_letter", failedJob.State);
        Assert.Equal("InvalidOperationException", failedJob.LastError);

        using var recoveryScope = _fixture.CreateScope(tenantA, companyAId);
        var recoveryDb = _fixture.GetRequiredService<PlatformDbContext>(recoveryScope);
        var recoveryAudit = new AuditLogService(
            recoveryDb, tenantContext, companyContext,
            new HttpContextAccessor { HttpContext = requestContext }, new FixedClock(DateTimeOffset.UtcNow));
        var recovery = new QueueOperationsService(recoveryDb, companyContext, new FixedClock(DateTimeOffset.UtcNow), recoveryAudit,
            _fixture.CreateBusinessTransactionCoordinator());
        var snapshot = await recovery.GetAsync(50, CancellationToken.None);
        Assert.Contains(snapshot.Jobs, item => item.Id == failingId);
        Assert.True(await recovery.ReplayJobAsync(failingId, CancellationToken.None));
        Assert.False(await recovery.ReplayJobAsync(failingId, CancellationToken.None));
        jobCheckDb.ChangeTracker.Clear();
        Assert.Equal("queued", (await jobCheckDb.BackgroundJobs.IgnoreQueryFilters().SingleAsync(x => x.Id == failingId)).State);

        // Outbox test
        var outboxRegistry = new IntegrationEventRegistry();
        outboxRegistry.Add<SampleGreetingPublished>("sample.greeting.published.v1");
        var rolledBackEventId = Guid.NewGuid();
        using var rollbackScope = _fixture.CreateScope(tenantA, companyAId);
        var rollbackDb = _fixture.GetRequiredService<PlatformDbContext>(rollbackScope);
        await using var transaction = await rollbackDb.Database.BeginTransactionAsync(CancellationToken.None);
        var originalName = await rollbackDb.Companies.Where(x => x.Id == companyAId.Value)
            .Select(x => x.Name).SingleAsync(CancellationToken.None);
        var company = await rollbackDb.Companies.SingleAsync(x => x.Id == companyAId.Value);
        company.Name = "Rolled back company";
        new PostgresOutboxWriter(
            rollbackDb, tenantContext, companyContext, outboxRegistry,
            new HttpContextAccessor { HttpContext = requestContext }).Add(
            new SampleGreetingPublished(rolledBackEventId, DateTimeOffset.UtcNow, originalName));
        await rollbackDb.SaveChangesAsync(CancellationToken.None);
        await transaction.RollbackAsync(CancellationToken.None);
        using var rollbackCheckScope = _fixture.CreateScope();
        var rollbackCheckDb = _fixture.GetRequiredService<PlatformDbContext>(rollbackCheckScope);
        Assert.False(await rollbackCheckDb.OutboxMessages.IgnoreQueryFilters().AnyAsync(x => x.Id == rolledBackEventId));
        Assert.NotEqual("Rolled back company", await rollbackCheckDb.Companies.IgnoreQueryFilters()
            .Where(x => x.Id == companyAId.Value).Select(x => x.Name).SingleAsync(CancellationToken.None));

        var publishedEvent = new SampleGreetingPublished(Guid.NewGuid(), DateTimeOffset.UtcNow, "durable");
        using var outboxScope = _fixture.CreateScope(tenantA, companyAId);
        var outboxDb = _fixture.GetRequiredService<PlatformDbContext>(outboxScope);
        new PostgresOutboxWriter(
            outboxDb, tenantContext, companyContext, outboxRegistry,
            new HttpContextAccessor { HttpContext = requestContext }).Add(publishedEvent);
        await outboxDb.SaveChangesAsync(CancellationToken.None);
        using var outboxProviderScope = _fixture.CreateScope();
        var outboxWorker = new PostgresOutboxWorker(
            outboxProviderScope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>(),
            outboxProviderScope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(), outboxRegistry,
            Options.Create(new OutboxOptions { Enabled = true, LeaseSeconds = 30, MaxAttempts = 3 }),
            TimeProvider.System, NullLogger<PostgresOutboxWorker>.Instance);
        Assert.True(await outboxWorker.PublishNextAsync(CancellationToken.None));
        using var outboxCheckScope = _fixture.CreateScope();
        var outboxCheckDb = _fixture.GetRequiredService<PlatformDbContext>(outboxCheckScope);
        var delivered = await outboxCheckDb.OutboxMessages.IgnoreQueryFilters().SingleAsync(x => x.Id == publishedEvent.EventId);
        Assert.NotNull(delivered.ProcessedAtUtc);
        Assert.Null(delivered.DeadLetteredAtUtc);
        Assert.Equal(1, delivered.RetryCount);

        var deadLetterId = Guid.NewGuid();
        using var deadLetterScope = _fixture.CreateScope(tenantA, companyAId);
        var deadLetterDb = _fixture.GetRequiredService<PlatformDbContext>(deadLetterScope);
        deadLetterDb.OutboxMessages.Add(new OutboxMessage
        {
            Id = deadLetterId,
            TenantId = tenantA.Value,
            CompanyId = companyAId.Value,
            OccurredAtUtc = DateTimeOffset.UtcNow,
            EventType = "tests.dead-letter.v1",
            PayloadJson = "{}",
            CorrelationId = "dead-letter-correlation",
            NextAttemptAtUtc = DateTimeOffset.UtcNow,
            DeadLetteredAtUtc = DateTimeOffset.UtcNow,
            RetryCount = 3,
            LastError = "expected"
        });
        await deadLetterDb.SaveChangesAsync();
        var deadLetterRecoveryAudit = new AuditLogService(
            deadLetterDb, tenantContext, companyContext,
            new HttpContextAccessor { HttpContext = requestContext }, new FixedClock(DateTimeOffset.UtcNow));
        var deadLetterRecovery = new QueueOperationsService(deadLetterDb, companyContext, new FixedClock(DateTimeOffset.UtcNow), deadLetterRecoveryAudit,
            _fixture.CreateBusinessTransactionCoordinator());
        Assert.True(await deadLetterRecovery.ReplayOutboxAsync(deadLetterId, CancellationToken.None));
        Assert.False(await deadLetterRecovery.ReplayOutboxAsync(deadLetterId, CancellationToken.None));
        outboxCheckDb.ChangeTracker.Clear();
        var replayed = await outboxCheckDb.OutboxMessages.IgnoreQueryFilters().SingleAsync(x => x.Id == deadLetterId);
        Assert.Null(replayed.DeadLetteredAtUtc);
        Assert.Equal(0, replayed.RetryCount);
        Assert.Null(replayed.LastError);
    }

    private static Company CompanyFor(Guid tenantId, string code) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        Name = $"Company {code}",
        Code = code,
        BaseCurrencyCode = "USD",
        TimeZoneId = "UTC",
        IsActive = true
    };

    private static ApplicationRole RoleFor(Guid id, Guid tenantId, string name, bool isSystem = false) => new()
    {
        Id = id,
        TenantId = tenantId,
        Name = name,
        NormalizedName = name.ToUpperInvariant(),
        ConcurrencyStamp = Guid.NewGuid().ToString("N"),
        IsSystem = isSystem
    };

    private static ApplicationUser UserFor(Guid id, string email) => new()
    {
        Id = id,
        UserName = email,
        NormalizedUserName = email.ToUpperInvariant(),
        Email = email,
        NormalizedEmail = email.ToUpperInvariant(),
        SecurityStamp = Guid.NewGuid().ToString("N"),
        ConcurrencyStamp = Guid.NewGuid().ToString("N"),
        CreatedAtUtc = DateTimeOffset.UtcNow
    };

    private static UserCompanyMembership MembershipFor(Guid userId, Guid tenantId, Guid companyId) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        UserId = userId,
        CompanyId = companyId,
        IsDefault = true
    };

    private static AuditLog AuditFor(Guid tenantId, string entityId) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        Action = "test.created",
        EntityType = "Test",
        EntityId = entityId,
        TimestampUtc = DateTimeOffset.UtcNow,
        CorrelationId = Guid.NewGuid().ToString("N")
    };

    private sealed class EmptyPermissionRegistry : IPermissionRegistry
    {
        public IReadOnlyCollection<PermissionDefinition> Permissions => [];

        public void Add(PermissionDefinition permission) => throw new NotSupportedException();
    }

    private sealed class EmptyCompanyContext : ICompanyContext
    {
        public CompanyId? CompanyId => null;
    }

    private sealed class FixedClock(DateTimeOffset utcNow) : IClock
    {
        public DateTimeOffset UtcNow { get; } = utcNow;
    }

    private sealed record FailingPayload(string Reason);

    private sealed class FailingJob : IBackgroundJobHandler<FailingPayload>
    {
        public Task ExecuteAsync(FailingPayload payload, BackgroundJobExecutionContext context, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(payload.Reason);
    }
}