using System.Data.Common;
using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Currencies;
using Erp.Abstractions.Events;
using Erp.Abstractions.Persistence;
using Erp.Infrastructure;
using Erp.Infrastructure.Auditing;
using Erp.Infrastructure.Currencies;
using Erp.Infrastructure.Events;
using Erp.Infrastructure.Persistence;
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
using Npgsql.PostgresTypes;
using Testcontainers.PostgreSql;
using Xunit.Abstractions;

namespace Erp.IntegrationTests;

public sealed class AtomicCurrencyPostgresTests : IClassFixture<StandaloneTestFixture>
{
    private readonly StandaloneTestFixture _fixture;

    public AtomicCurrencyPostgresTests(StandaloneTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task BaseCurrencyUpdateAndAuditAppendFailureRollBackTogetherAndAllowSameScopeRetry()
    {
        await using var session = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

        // Set up tenant and company in Platform database with base currency
        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Currency atomicity",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Code = companyId.Value.ToString("N")[..20],
                Name = "Currency atomicity",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            foreach (var code in new[] { "USD", "KHR" })
                platformDb.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId.Value,
                    CompanyId = companyId.Value,
                    Code = code,
                    Name = code == "USD" ? "US Dollar" : "Cambodian Riel",
                    Symbol = code,
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
            await platformDb.SaveChangesAsync();
        }

        var hook = new OneShotSaveHook();

        // Test scope with tenant and company - register test-specific implementations
        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.ISaveChangesInterceptor>(hook);
            services.AddSingleton<IClock>(new FixedClock());
        });

        var service = scope.GetRequiredService<ICurrencyConfigurationService>();
        var original = await SnapshotAsync(scope);

        hook.AfterSave = _ => Task.FromException(new InjectedFailureException());

        await Assert.ThrowsAsync<InjectedFailureException>(() => service.SetBaseCurrencyAsync(
            new("KHR", "USD"), CancellationToken.None));

        Assert.Equal(original, await SnapshotAsync(scope));
        AssertClean(scope);
        var changed = await service.SetBaseCurrencyAsync(new("KHR", "USD"), CancellationToken.None);
        Assert.Equal("KHR", changed.BaseCurrencyCode);
        await using var reader = scope.GetRequiredService<PlatformDbContext>();
        Assert.Equal("currency.base.changed", (await reader.AuditLogs.SingleAsync()).Action);
    }

    [Theory]
    [InlineData("create", false)]
    [InlineData("change", false)]
    [InlineData("base", false)]
    [InlineData("rate", false)]
    [InlineData("create", true)]
    [InlineData("change", true)]
    [InlineData("base", true)]
    [InlineData("rate", true)]
    public async Task FailureOrCancellationAfterRealSaveRestoresWholeOperationAndAllowsSameScopeRetry(
        string operation, bool cancellation)
    {
        await using var session = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Currency atomicity",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Code = companyId.Value.ToString("N")[..20],
                Name = "Currency atomicity",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
               IsActive = true
            });
            foreach (var code in new[] { "USD", "KHR" })
                platformDb.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId.Value,
                    CompanyId = companyId.Value,
                    Code = code,
                    Name = code == "USD" ? "US Dollar" : "Cambodian Riel",
                    Symbol = code,
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
            await platformDb.SaveChangesAsync();
        }

        var hook = new OneShotSaveHook();

        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.ISaveChangesInterceptor>(hook);
            services.AddSingleton<IClock>(new FixedClock());
        });

        var service = scope.GetRequiredService<ICurrencyConfigurationService>();
        var khr = (await service.GetAsync(CancellationToken.None)).Currencies.Single(value => value.Code == "KHR");
        var original = await SnapshotAsync(scope);
        using var cancelled = new CancellationTokenSource();
        hook.AfterSave = token =>
        {
            System.Console.WriteLine($"[Hook] AfterSave called, cancellation={cancellation}");
            if (!cancellation) return Task.FromException(new InjectedFailureException());
            cancelled.Cancel();
            return Task.FromCanceled(token);
        };

        if (cancellation)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ExecuteAsync(scope, operation, khr.ConcurrencyStamp, cancelled.Token));
        else
            await Assert.ThrowsAsync<InjectedFailureException>(() => ExecuteAsync(scope, operation, khr.ConcurrencyStamp, cancelled.Token));

        System.Console.WriteLine($"[Test] After failure, audits={ (await SnapshotAsync(scope)).Audits }");
        Assert.Equal(original, await SnapshotAsync(scope));
        AssertClean(scope);
        await ExecuteAsync(scope, operation, khr.ConcurrencyStamp, CancellationToken.None);
        var retried = await SnapshotAsync(scope);
        System.Console.WriteLine($"[Test] After retry, audits={retried.Audits}, base={retried.BaseCurrency}");
        Assert.NotEqual(original, retried);
        Assert.Equal(1, retried.Audits);
        Assert.Equal(0, retried.Events);
        Assert.Null(scope.GetRequiredService<PlatformDbContext>().Database.CurrentTransaction);
    }

    [Fact]
    public async Task RealAuditDatabaseConstraintFailureRollsBackBaseUpdateAndAllowsSameScopeRetry()
    {
        await using var session = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Currency atomicity",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Code = companyId.Value.ToString("N")[..20],
                Name = "Currency atomicity",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            foreach (var code in new[] { "USD", "KHR" })
                platformDb.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId.Value,
                    CompanyId = companyId.Value,
                    Code = code,
                    Name = code == "USD" ? "US Dollar" : "Cambodian Riel",
                    Symbol = code,
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
            await platformDb.SaveChangesAsync();
        }

        var hook = new OneShotSaveHook();

        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.ISaveChangesInterceptor>(hook);
            services.AddSingleton<IClock>(new FixedClock());
        });

        var service = scope.GetRequiredService<ICurrencyConfigurationService>();
        var original = await SnapshotAsync(scope);
        hook.BeforeSave = database => database.AuditLogs.Local.Single().CorrelationId = new string('x', 101);

        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => service.SetBaseCurrencyAsync(
            new("KHR", "USD"), CancellationToken.None));

        Assert.Equal(PostgresErrorCodes.StringDataRightTruncation, Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        Assert.Equal(original, await SnapshotAsync(scope));
        AssertClean(scope);
        await service.SetBaseCurrencyAsync(new("KHR", "USD"), CancellationToken.None);
        Assert.Equal(1, (await SnapshotAsync(scope)).Audits);
    }

    [Fact]
    public async Task CurrencyLifecycleCommitsCorrectCompanyAuditSnapshots()
    {
        await using var session = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Currency atomicity",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Code = companyId.Value.ToString("N")[..20],
                Name = "Currency atomicity",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            foreach (var code in new[] { "USD", "KHR" })
                platformDb.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId.Value,
                    CompanyId = companyId.Value,
                    Code = code,
                    Name = code == "USD" ? "US Dollar" : "Cambodian Riel",
                    Symbol = code,
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
            await platformDb.SaveChangesAsync();
        }

        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<IClock>(new FixedClock());
        });

        var service = scope.GetRequiredService<ICurrencyConfigurationService>();
        var original = (await service.GetAsync(CancellationToken.None)).Currencies.Single(value => value.Code == "KHR");
        foreach (var operation in new[] { "create", "change", "base", "rate" })
            await ExecuteAsync(scope, operation, original.ConcurrencyStamp, CancellationToken.None);

        await using var reader = scope.GetRequiredService<PlatformDbContext>();
        var audits = await reader.AuditLogs.Where(value => value.CompanyId == companyId.Value).ToDictionaryAsync(value => value.Action);
        Assert.Equal(4, audits.Count);
        Assert.All(audits.Values, entry =>
        {
            Assert.Equal(tenantId.Value, entry.TenantId);
            Assert.Equal(companyId.Value, entry.CompanyId);
            Assert.Null(entry.UserId); // No user context in test
            Assert.Equal(FixedClock.Now, entry.TimestampUtc);
        });
        var created = audits["currency.configured"];
        Assert.Equal("Currency", created.EntityType);
        Assert.Equal("EUR", created.EntityId);
        Assert.Null(created.BeforeJson);
        Assert.Equal("EUR", JsonString(created.AfterJson!, "Code"));
        var changed = audits["currency.changed"];
        Assert.Equal("KHR", changed.EntityId);
        Assert.Equal("Cambodian Riel", JsonString(changed.BeforeJson!, "Name"));
        Assert.Equal("Updated riel", JsonString(changed.AfterJson!, "Name"));
        var baseChanged = audits["currency.base.changed"];
        Assert.Equal("Company", baseChanged.EntityType);
        Assert.Equal(companyId.Value.ToString(), baseChanged.EntityId);
        Assert.Equal("USD", JsonString(baseChanged.BeforeJson!, "BaseCurrencyCode"));
        Assert.Equal("KHR", JsonString(baseChanged.AfterJson!, "BaseCurrencyCode"));
        var rate = audits["exchange_rate.created"];
        Assert.Equal("ExchangeRate", rate.EntityType);
        Assert.Null(rate.BeforeJson);
        Assert.Equal("USD", JsonString(rate.AfterJson!, "From"));
        Assert.Equal("KHR", JsonString(rate.AfterJson!, "To"));
        Assert.Equal((await reader.CompanyExchangeRates.SingleAsync(value => value.CompanyId == companyId.Value)).Id.ToString(), rate.EntityId);
        Assert.Equal("KHR", (await service.GetAsync(CancellationToken.None)).BaseCurrencyCode);
        Assert.Empty(await reader.OutboxMessages.ToListAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OuterTransactionOwnsCurrencyChangesAuditAndExplicitTestOutbox(bool commit)
    {
        await using var session = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Currency atomicity",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Code = companyId.Value.ToString("N")[..20],
                Name = "Currency atomicity",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            foreach (var code in new[] { "USD", "KHR" })
                platformDb.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId.Value,
                    CompanyId = companyId.Value,
                    Code = code,
                    Name = code == "USD" ? "US Dollar" : "Cambodian Riel",
                    Symbol = code,
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
            await platformDb.SaveChangesAsync();
        }

        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<IClock>(new FixedClock());
        });

        // Register test event in the integration event registry
        scope.GetRequiredService<IIntegrationEventRegistry>().Add<TestEvent>("tests.currencies.atomicity.v1");

        var service = scope.GetRequiredService<ICurrencyConfigurationService>();
        var original = await SnapshotAsync(scope);
        var khr = (await service.GetAsync(CancellationToken.None)).Currencies.Single(value => value.Code == "KHR");
        var message = new TestEvent(Guid.NewGuid(), scope.GetRequiredService<IClock>().UtcNow);
        await using (var outer = await scope.GetRequiredService<IBusinessTransactionCoordinator>().BeginAsync(scope.GetRequiredService<PlatformDbContext>(), CancellationToken.None))
        {
            scope.GetRequiredService<IOutboxWriter>().Add(message);
            foreach (var operation in new[] { "create", "change", "base", "rate" })
                await ExecuteAsync(scope, operation, khr.ConcurrencyStamp, CancellationToken.None);
            if (commit) await outer.CommitAsync(CancellationToken.None);
        }

        if (commit)
        {
            var saved = await SnapshotAsync(scope);
            Assert.Equal("KHR", saved.BaseCurrency);
            Assert.Equal(4, saved.Audits);
            Assert.Equal(1, saved.Events);
            await using var reader = scope.GetRequiredService<PlatformDbContext>();
            var persisted = await reader.OutboxMessages.SingleAsync();
            Assert.Equal(message.EventId, persisted.Id);
            Assert.Equal(tenantId.Value, persisted.TenantId);
            Assert.Equal(companyId.Value, persisted.CompanyId);
            Assert.Equal("tests.currencies.atomicity.v1", persisted.EventType);
        }
        else
        {
            Assert.Equal(original, await SnapshotAsync(scope));
            AssertClean(scope);
            await service.SetBaseCurrencyAsync(new("KHR", "USD"), CancellationToken.None);
            Assert.Equal(1, (await SnapshotAsync(scope)).Audits);
        }
    }

    [Fact]
    public async Task PendingCallerOwnedWorkIsRejectedWithoutSavingOrDiscardingIt()
    {
        await using var session = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Currency atomicity",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Code = companyId.Value.ToString("N")[..20],
                Name = "Currency atomicity",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            foreach (var code in new[] { "USD", "KHR" })
                platformDb.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId.Value,
                    CompanyId = companyId.Value,
                    Code = code,
                    Name = code == "USD" ? "US Dollar" : "Cambodian Riel",
                    Symbol = code,
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
            await platformDb.SaveChangesAsync();
        }

        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<IClock>(new FixedClock());
        });

        // Register test event in the integration event registry
        scope.GetRequiredService<IIntegrationEventRegistry>().Add<TestEvent>("tests.currencies.atomicity.v1");

        var service = scope.GetRequiredService<ICurrencyConfigurationService>();
        var original = await SnapshotAsync(scope);
        var message = new TestEvent(Guid.NewGuid(), scope.GetRequiredService<IClock>().UtcNow);
        scope.GetRequiredService<IOutboxWriter>().Add(message);
        var staged = Assert.Single(scope.GetRequiredService<PlatformDbContext>().ChangeTracker.Entries());

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetBaseCurrencyAsync(
            new("KHR", "USD"), CancellationToken.None));

        Assert.Same(staged.Entity, Assert.Single(scope.GetRequiredService<PlatformDbContext>().ChangeTracker.Entries()).Entity);
        Assert.Equal(EntityState.Added, staged.State);
        Assert.Equal(original, await SnapshotAsync(scope));
        Assert.Null(scope.GetRequiredService<PlatformDbContext>().Database.CurrentTransaction);
        scope.GetRequiredService<PlatformDbContext>().ChangeTracker.Clear(); // The caller, not the rejected service, owns this staged test row.
        await service.SetBaseCurrencyAsync(new("KHR", "USD"), CancellationToken.None);
        Assert.Equal(0, (await SnapshotAsync(scope)).Events);
    }

    [Fact]
    public async Task UnmanagedCallerTransactionIsRejectedAndRemainsUsable()
    {
        await using var session = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Currency atomicity",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Code = companyId.Value.ToString("N")[..20],
                Name = "Currency atomicity",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            foreach (var code in new[] { "USD", "KHR" })
                platformDb.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId.Value,
                    CompanyId = companyId.Value,
                    Code = code,
                    Name = code == "USD" ? "US Dollar" : "Cambodian Riel",
                    Symbol = code,
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
            await platformDb.SaveChangesAsync();
        }

        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<IClock>(new FixedClock());
        });

        var service = scope.GetRequiredService<ICurrencyConfigurationService>();
        var original = await SnapshotAsync(scope);
        await using (var unmanaged = await scope.GetRequiredService<PlatformDbContext>().Database.BeginTransactionAsync())
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetBaseCurrencyAsync(
                new("KHR", "USD"), CancellationToken.None));
            Assert.Same(unmanaged, scope.GetRequiredService<PlatformDbContext>().Database.CurrentTransaction);
            await scope.GetRequiredService<PlatformDbContext>().Database.ExecuteSqlRawAsync("SELECT 1");
            await unmanaged.RollbackAsync();
        }
        Assert.Equal(original, await SnapshotAsync(scope));
        AssertClean(scope);
        await service.SetBaseCurrencyAsync(new("KHR", "USD"), CancellationToken.None);
        Assert.Equal(1, (await SnapshotAsync(scope)).Audits);
    }

    [Theory]
    [InlineData("stale-base")]
    [InlineData("missing-base")]
    [InlineData("inactive-base")]
    [InlineData("foreign-company-base")]
    [InlineData("foreign-tenant-base")]
    [InlineData("deactivate-base")]
    [InlineData("stale-currency")]
    [InlineData("inactive-rate")]
    [InlineData("duplicate-rate")]
    public async Task InvalidStaleAndForeignTargetsLeaveNoChangesOrAudit(string scenario)
    {
        await using var session = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Currency atomicity",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Code = companyId.Value.ToString("N")[..20],
                Name = "Currency atomicity",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            foreach (var code in new[] { "USD", "KHR" })
                platformDb.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId.Value,
                    CompanyId = companyId.Value,
                    Code = code,
                    Name = code == "USD" ? "US Dollar" : "Cambodian Riel",
                    Symbol = code,
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
            await platformDb.SaveChangesAsync();
        }

        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<IClock>(new FixedClock());
        });

        var service = scope.GetRequiredService<ICurrencyConfigurationService>();
        var khr = (await service.GetAsync(CancellationToken.None)).Currencies.Single(value => value.Code == "KHR");
        if (scenario is "inactive-base" or "inactive-rate")
            await service.ConfigureAsync(new("KHR", khr.Name, khr.Symbol, khr.MinorUnits, false, khr.ConcurrencyStamp), CancellationToken.None);
        if (scenario == "duplicate-rate") await ExecuteAsync(scope, "rate", khr.ConcurrencyStamp, CancellationToken.None);
        TestScope? other = null;
        if (scenario is "foreign-company-base" or "foreign-tenant-base")
        {
            // Create another scope with different tenant or company - keep alive until test ends
            // Need to create the foreign tenant/company in the database first
            var foreignTenantId = scenario == "foreign-company-base" ? tenantId : TenantId.New();
            // For foreign-tenant-base, we need a NEW companyId (can't reuse same Id under different tenant due to PK)
            var foreignCompanyId = scenario == "foreign-company-base" ? CompanyId.New() : CompanyId.New();
            // Set up foreign tenant/company if they don't exist
            await using (var foreignSetup = _fixture.CreateIsolatedScope(session, foreignTenantId))
            {
                var foreignDb = foreignSetup.GetRequiredService<PlatformDbContext>();
                if (!await foreignDb.Tenants.AnyAsync(x => x.Id == foreignTenantId.Value, CancellationToken.None))
                {
                    foreignDb.Tenants.Add(new Tenant
                    {
                        Id = foreignTenantId.Value,
                        Name = "Foreign Tenant",
                        Slug = "foreign-" + foreignTenantId.Value.ToString("N")[..8],
                        TimeZoneId = "UTC",
                        IsActive = true,
                        CreatedAtUtc = DateTimeOffset.UtcNow
                    });
                }
                if (!await foreignDb.Companies.AnyAsync(x => x.Id == foreignCompanyId.Value, CancellationToken.None))
                {
                    foreignDb.Companies.Add(new Company
                    {
                        Id = foreignCompanyId.Value,
                        TenantId = foreignTenantId.Value,
                        Code = foreignCompanyId.Value.ToString("N")[..20],
                        Name = "Foreign Company",
                        BaseCurrencyCode = "USD",
                        TimeZoneId = "UTC",
                        IsActive = true
                    });
                    foreignDb.CompanyCurrencies.Add(new CompanyCurrency
                    {
                        Id = Guid.NewGuid(),
                        TenantId = foreignTenantId.Value,
                        CompanyId = foreignCompanyId.Value,
                        Code = "USD",
                        Name = "US Dollar",
                        Symbol = "$",
                        MinorUnits = 2,
                        IsActive = true,
                        ConcurrencyStamp = Guid.NewGuid().ToString("N")
                    });
                    await foreignDb.SaveChangesAsync();
                }
            }
            other = _fixture.CreateIsolatedScope(session, foreignTenantId, foreignCompanyId);
            await other.GetRequiredService<ICurrencyConfigurationService>().ConfigureAsync(new("EUR", "Euro", "EUR", 2, true), CancellationToken.None);
        }
        var original = await SnapshotAsync(scope);
        var usd = (await service.GetAsync(CancellationToken.None)).Currencies.Single(value => value.Code == "USD");
        Task Act() => scenario switch
        {
            "stale-base" => service.SetBaseCurrencyAsync(new("KHR", "EUR"), CancellationToken.None),
            "missing-base" or "foreign-company-base" or "foreign-tenant-base" => service.SetBaseCurrencyAsync(new("EUR", "USD"), CancellationToken.None),
            "inactive-base" => service.SetBaseCurrencyAsync(new("KHR", "USD"), CancellationToken.None),
            "deactivate-base" => service.ConfigureAsync(new("USD", usd.Name, usd.Symbol, usd.MinorUnits, false, usd.ConcurrencyStamp), CancellationToken.None),
            "stale-currency" => service.ConfigureAsync(new("KHR", "Stale update", "KHR", 0, true, "stale"), CancellationToken.None),
            "inactive-rate" or "duplicate-rate" => ExecuteAsync(scope, "rate", khr.ConcurrencyStamp, CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        };
        if (scenario is "missing-base" or "inactive-base" or "foreign-company-base" or "foreign-tenant-base" or "inactive-rate")
            await Assert.ThrowsAsync<ArgumentException>(Act);
        else
            await Assert.ThrowsAsync<InvalidOperationException>(Act);

        Assert.Equal(original, await SnapshotAsync(scope));
        AssertClean(scope);
        if (other is not null)
        {
            await other.DisposeAsync();
        }
    }

    [Fact]
    public async Task MismatchedTenantAndCompanyContextCannotLockOrChangeAnotherTenantsCompany()
    {
        await using var session = await _fixture.CreateTestSession();
        var tenantA = TenantId.New();
        var companyA = CompanyId.New();
        var tenantB = TenantId.New();
        var companyB = CompanyId.New();

        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantA))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantA.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantA.Value,
                Name = "Currency atomicity A",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyA.Value,
                TenantId = tenantA.Value,
                Code = companyA.Value.ToString("N")[..20],
                Name = "Currency atomicity A",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            foreach (var code in new[] { "USD", "KHR" })
                platformDb.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantA.Value,
                    CompanyId = companyA.Value,
                    Code = code,
                    Name = code == "USD" ? "US Dollar" : "Cambodian Riel",
                    Symbol = code,
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
            await platformDb.SaveChangesAsync();
        }

        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantB))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantB.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantB.Value,
                Name = "Currency atomicity B",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyB.Value,
                TenantId = tenantB.Value,
                Code = companyB.Value.ToString("N")[..20],
                Name = "Currency atomicity B",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            foreach (var code in new[] { "USD", "KHR" })
                platformDb.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantB.Value,
                    CompanyId = companyB.Value,
                    Code = code,
                    Name = code == "USD" ? "US Dollar" : "Cambodian Riel",
                    Symbol = code,
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
            await platformDb.SaveChangesAsync();
        }

        await using var tenantAScope = _fixture.CreateIsolatedScope(session, tenantA, companyA, services =>
        {
            services.AddSingleton<IClock>(new FixedClock());
        });
        await using var tenantBScope = _fixture.CreateIsolatedScope(session, tenantB, companyB, services =>
        {
            services.AddSingleton<IClock>(new FixedClock());
        });

        var originalA = await SnapshotAsync(tenantAScope);
        var originalB = await SnapshotAsync(tenantBScope);

        // Create mismatched scope - tenant A with company B
        await using var mismatched = _fixture.CreateIsolatedScope(session, tenantA, companyB, services =>
        {
            services.AddSingleton<IClock>(new FixedClock());
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => mismatched.GetRequiredService<ICurrencyConfigurationService>().SetBaseCurrencyAsync(
            new("KHR", "USD"), CancellationToken.None));

        AssertClean(mismatched);
        Assert.Equal(originalA, await SnapshotAsync(tenantAScope));
        Assert.Equal(originalB, await SnapshotAsync(tenantBScope));
    }

    [Theory]
    [InlineData("base")]
    [InlineData("deactivate")]
    [InlineData("setter")]
    public async Task CompetingCompanyWritersWaitForRealDatabaseLockAndPreserveActiveBase(string winner)
    {
        // Use TWO separate TestSessions (two connections) to test real PostgreSQL row locking.
        // Two scopes sharing one session cannot have concurrent transactions on the same connection.
        await using var firstSession = await _fixture.CreateTestSession();
        await using var secondSession = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

        // Set up tenant and company in Platform database with base currency (use first session)
        await using (var setupScope = _fixture.CreateIsolatedScope(firstSession, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Currency atomicity",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Code = companyId.Value.ToString("N")[..20],
                Name = "Currency atomicity",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            foreach (var code in new[] { "USD", "KHR" })
                platformDb.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId.Value,
                    CompanyId = companyId.Value,
                    Code = code,
                    Name = code == "USD" ? "US Dollar" : "Cambodian Riel",
                    Symbol = code,
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
            await platformDb.SaveChangesAsync();
        }

        var hook = new OneShotSaveHook();
        var firstProbe = new CompanyLockProbe();
        var secondProbe = new CompanyLockProbe();

        // First writer uses first session
        await using var first = _fixture.CreateIsolatedScope(firstSession, tenantId, companyId, services =>
        {
            services.AddSingleton<Microsoft.EntityFrameworkCore.Diagnostics.ISaveChangesInterceptor>(hook);
            services.AddSingleton<DbCommandInterceptor>(firstProbe);
            services.AddSingleton<IClock>(new FixedClock());
        });

        // Second writer uses SECOND session (separate connection)
        await using var second = _fixture.CreateIsolatedScope(secondSession, tenantId, companyId, services =>
        {
            services.AddSingleton<DbCommandInterceptor>(secondProbe);
            services.AddSingleton<IClock>(new FixedClock());
        });

        var service = first.GetRequiredService<ICurrencyConfigurationService>();
        var khr = (await service.GetAsync(CancellationToken.None)).Currencies.Single(value => value.Code == "KHR");
        var saved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        System.Console.WriteLine($"[Test] saved.Task.Id={saved.Task.Id}");
        hook.AfterSave = async token =>
        {
            System.Console.WriteLine($"[Hook] AfterSave called for winner={winner}, saved.Task.Id={saved.Task.Id}");
            var setResult = saved.TrySetResult();
            System.Console.WriteLine($"[Hook] TrySetResult returned {setResult}, Task.IsCompleted={saved.Task.IsCompleted}");
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
        };

        Task SetBase(TestScope scope) => scope.GetRequiredService<ICurrencyConfigurationService>().SetBaseCurrencyAsync(new("KHR", "USD"), CancellationToken.None);
        Task Deactivate(TestScope scope) => scope.GetRequiredService<ICurrencyConfigurationService>().ConfigureAsync(
            new("KHR", khr.Name, khr.Symbol, khr.MinorUnits, false, khr.ConcurrencyStamp), CancellationToken.None);
        var firstWrite = winner == "deactivate" ? Deactivate(first) : SetBase(first);
        Task? secondWrite = null;
        Exception? observationFailure = null;
        try
        {
            System.Console.WriteLine($"[Test] Before WaitAsync, saved.Task.Id={saved.Task.Id}, IsCompleted={saved.Task.IsCompleted}");
            await saved.Task.WaitAsync(TimeSpan.FromSeconds(15));
            System.Console.WriteLine($"[Test] After WaitAsync, saved.Task.IsCompleted={saved.Task.IsCompleted}");
            secondWrite = winner == "base" ? Deactivate(second) : SetBase(second);
            var waitingPid = await secondProbe.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
            // Get backend PID from the first session's connection (the blocker)
            var firstBackendPid = ((NpgsqlConnection)firstSession.Connection).ProcessID;
            System.Console.WriteLine($"[Test] firstBackendPid={firstBackendPid}, waitingPid={waitingPid}");
            await WaitForBlockingAsync(_fixture.ConnectionString, waitingPid, firstBackendPid);
            Assert.False(secondWrite.IsCompleted);
        }
        catch (Exception exception)
        {
            observationFailure = exception;
        }
        finally
        {
            release.TrySetResult();
        }

        // Always join the writers before disposing their connections, including failed lock observations.
        var firstFailure = await Record.ExceptionAsync(() => firstWrite.WaitAsync(TimeSpan.FromSeconds(15)));
        var secondFailure = secondWrite is null ? null : await Record.ExceptionAsync(() => secondWrite.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.Null(observationFailure);
        Assert.Null(firstFailure);
        if (winner == "deactivate") Assert.IsType<ArgumentException>(secondFailure);
        else Assert.IsType<InvalidOperationException>(secondFailure);
        AssertClean(second);

        // Verify final state using first session (either session works since data is committed)
        await using var reader = _fixture.CreateIsolatedScope(firstSession, tenantId, companyId);
        var verifyDb = reader.GetRequiredService<PlatformDbContext>();
        var company = await verifyDb.Companies.SingleAsync(value => value.Id == companyId.Value);
        var target = await verifyDb.CompanyCurrencies.SingleAsync(value => value.CompanyId == companyId.Value && value.Code == "KHR");
        Assert.Equal(winner == "deactivate" ? "USD" : "KHR", company.BaseCurrencyCode);
        Assert.Equal(winner != "deactivate", target.IsActive);
        Assert.True(await verifyDb.CompanyCurrencies.AnyAsync(value => value.CompanyId == companyId.Value
            && value.Code == company.BaseCurrencyCode && value.IsActive));
        var audit = await verifyDb.AuditLogs.SingleAsync(value => value.CompanyId == companyId.Value);
        Assert.Equal(winner == "deactivate" ? "currency.changed" : "currency.base.changed", audit.Action);
    }

    private static async Task WaitForBlockingAsync(string connectionString, int blockedPid, int blockingPid)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await using var observer = new NpgsqlConnection(connectionString);
        await observer.OpenAsync(timeout.Token);
        await using var command = new NpgsqlCommand("SELECT @blocking = ANY(pg_blocking_pids(@blocked))", observer);
        command.Parameters.AddWithValue("blocking", blockingPid);
        command.Parameters.AddWithValue("blocked", blockedPid);
        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(15))
        {
            if (await command.ExecuteScalarAsync(timeout.Token) is true) return;
            await Task.Yield();
        }
        Assert.Fail("The competing currency write never waited for the first company's real PostgreSQL row lock.");
    }

    private static Task ExecuteAsync(TestScope scope, string operation, string stamp, CancellationToken token) => operation switch
    {
        "create" => scope.GetRequiredService<ICurrencyConfigurationService>().ConfigureAsync(new("EUR", "Euro", "EUR", 2, true), token),
        "change" => scope.GetRequiredService<ICurrencyConfigurationService>().ConfigureAsync(new("KHR", "Updated riel", "KHR", 0, true, stamp), token),
        "base" => scope.GetRequiredService<ICurrencyConfigurationService>().SetBaseCurrencyAsync(new("KHR", "USD"), token),
        "rate" => scope.GetRequiredService<ICurrencyConfigurationService>().AddExchangeRateAsync(new("USD", "KHR", 4100.25m, new(2026, 10, 21)), token),
        _ => throw new ArgumentOutOfRangeException(nameof(operation))
    };

    private static string JsonString(string json, string property)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.GetProperty(property).GetString()!;
    }

    private static void AssertClean(TestScope scope)
    {
        var factory = scope.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        using var reader = factory.CreateDbContext();
        Assert.Empty(reader.ChangeTracker.Entries());
        Assert.Null(reader.Database.CurrentTransaction);
    }

    private static async Task<Snapshot> SnapshotAsync(TestScope scope)
    {
        // Use factory to create a fresh context, avoiding issues with scoped context disposal after failed transactions
        var factory = scope.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using var reader = await factory.CreateDbContextAsync();
        var company = await reader.Companies.AsNoTracking().SingleAsync(value => value.Id == scope.CompanyId.Value);
        var currencies = await reader.CompanyCurrencies.AsNoTracking().Where(value => value.CompanyId == scope.CompanyId.Value)
            .OrderBy(value => value.Code).Select(value => new
            {
                value.Id,
                value.Code,
                value.Name,
                value.Symbol,
                value.MinorUnits,
                value.IsActive,
                value.ConcurrencyStamp
            }).ToListAsync();
        var rates = await reader.CompanyExchangeRates.AsNoTracking().Where(value => value.CompanyId == scope.CompanyId.Value)
            .OrderBy(value => value.Id).Select(value => new
            {
                value.Id,
                value.FromCurrencyCode,
                value.ToCurrencyCode,
                value.Rate,
                value.EffectiveDate
            }).ToListAsync();
        return new(company.BaseCurrencyCode, JsonSerializer.Serialize(currencies), JsonSerializer.Serialize(rates),
            await reader.AuditLogs.CountAsync(value => value.CompanyId == scope.CompanyId.Value),
            await reader.OutboxMessages.CountAsync(value => value.CompanyId == scope.CompanyId.Value));
    }

    private sealed record Snapshot(string BaseCurrency, string Currencies, string Rates, int Audits, int Events);

    private sealed class InjectingAudit : IAuditLogWriter
    {
        public bool FailAfterAppend { get; set; }

        public void Append(AuditWriteEntry entry)
        {
            if (FailAfterAppend)
            {
                FailAfterAppend = false;
                throw new InjectedFailureException();
            }
        }

        public Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class OneShotSaveHook : SaveChangesInterceptor
    {
        public Action<PlatformDbContext>? BeforeSave { get; set; }
        public Func<CancellationToken, Task>? AfterSave { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (BeforeSave is { } callback)
            {
                BeforeSave = null;
                callback((PlatformDbContext)eventData.Context!);
            }
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (AfterSave is { } callback)
            {
                AfterSave = null;
                await callback(cancellationToken);
            }
            return result;
        }
    }

    private sealed class CompanyLockProbe : DbCommandInterceptor
    {
        public TaskCompletionSource<int> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            System.Console.WriteLine($"[Probe] CommandText: {command.CommandText}");
            if (command.CommandText.Contains("FOR UPDATE", StringComparison.OrdinalIgnoreCase))
            {
                System.Console.WriteLine($"[Probe] FOR UPDATE detected, PID={((NpgsqlConnection)command.Connection!).ProcessID}");
                Started.TrySetResult(((NpgsqlConnection)command.Connection!).ProcessID);
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class InjectedFailureException : Exception;
    private sealed record TestEvent(Guid EventId, DateTimeOffset OccurredAtUtc) : IIntegrationEvent;
    private sealed class FixedClock : IClock
    {
        public static DateTimeOffset Now { get; } = new(2026, 10, 21, 12, 0, 0, TimeSpan.Zero);
        public DateTimeOffset UtcNow => Now;
    }
    private sealed class RecordingAudit : IAuditLogWriter
    {
        public List<AuditWriteEntry> Entries { get; } = [];
        public void Append(AuditWriteEntry entry) => Entries.Add(entry);
        public Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
    private sealed class ObservingOutbox : IOutboxWriter
    {
        public List<IIntegrationEvent> Attempts { get; } = [];
        public void Add<TEvent>(TEvent integrationEvent) where TEvent : IIntegrationEvent => Attempts.Add(integrationEvent);
    }
}

