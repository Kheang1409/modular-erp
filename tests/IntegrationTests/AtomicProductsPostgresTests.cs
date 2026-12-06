using System.Data;
using System.Data.Common;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Currencies;
using Erp.Abstractions.Events;
using Erp.Abstractions.Jobs;
using Erp.Abstractions.Modules;
using Erp.Abstractions.Organization;
using Erp.Abstractions.Persistence;
using Erp.Infrastructure;
using Erp.Infrastructure.Auditing;
using Erp.Infrastructure.Currencies;
using Erp.Infrastructure.Events;
using Erp.Infrastructure.Jobs;
using Erp.Infrastructure.Persistence;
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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Erp.IntegrationTests;

public sealed class AtomicProductsPostgresTests(AtomicProductsPostgresFixture fixture)
    : IClassFixture<AtomicProductsPostgresFixture>
{
    [Fact]
    public async Task ProductLifecycleCommitsBusinessAuditAndExplicitlyStagedTestEventsTogether()
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        var options = await scope.Service.GetOptionsAsync(CancellationToken.None);
        Assert.Equal("USD", options.BaseCurrencyCode);
        Assert.Equal("USD", Assert.Single(options.Currencies).Code);
        Assert.Contains(options.Units, unit => unit.Code == "EA");

        var events = new[] { scope.NewEvent(), scope.NewEvent(), scope.NewEvent(), scope.NewEvent() };
        scope.Audit.PendingEvent = events[0];
        var created = await scope.Service.CreateAsync(Request(" sku-1 ", "Original widget"), CancellationToken.None);
        scope.Audit.PendingEvent = events[1];
        var updated = await scope.Service.UpdateAsync(created.Id,
            Request(created.Sku, "Updated widget") with { SalePrice = 25m, ConcurrencyStamp = created.ConcurrencyStamp }, CancellationToken.None);
        scope.Audit.PendingEvent = events[2];
        var archived = await scope.Service.SetArchivedAsync(updated.Id, updated.ConcurrencyStamp, true, CancellationToken.None);
        scope.Audit.PendingEvent = events[3];
        var reactivated = await scope.Service.SetArchivedAsync(archived.Id, archived.ConcurrencyStamp, false, CancellationToken.None);

        Assert.Equal("SKU-1", created.Sku);
        Assert.True(archived.IsArchived);
        Assert.False(reactivated.IsArchived);
        Assert.Equal(4, new[] { created.ConcurrencyStamp, updated.ConcurrencyStamp, archived.ConcurrencyStamp, reactivated.ConcurrencyStamp }.Distinct().Count());
        await using var products = scope.ReadProducts();
        Assert.Equal(reactivated, ToDto(await products.Products.SingleAsync()));
        await using var platform = scope.ReadPlatform();
        var audits = await platform.AuditLogs.ToDictionaryAsync(entry => entry.Action);
        Assert.Equal(4, audits.Count);
        Assert.All(audits.Values, entry =>
        {
            Assert.Equal(scope.TenantId, entry.TenantId);
            Assert.Equal(scope.CompanyId, entry.CompanyId);
            Assert.Equal(scope.UserId, entry.UserId);
            Assert.Equal("Product", entry.EntityType);
            Assert.Equal(created.Id.ToString(), entry.EntityId);
            Assert.Equal("products-atomicity-test", entry.CorrelationId);
        });
        Assert.Null(audits["products.created"].BeforeJson);
        Assert.Equal(created, JsonSerializer.Deserialize<ProductDto>(audits["products.created"].AfterJson!));
        Assert.Equal(created, JsonSerializer.Deserialize<ProductDto>(audits["products.updated"].BeforeJson!));
        Assert.Equal(updated, JsonSerializer.Deserialize<ProductDto>(audits["products.updated"].AfterJson!));
        Assert.Equal(updated, JsonSerializer.Deserialize<ProductDto>(audits["products.archived"].BeforeJson!));
        Assert.Equal(archived, JsonSerializer.Deserialize<ProductDto>(audits["products.archived"].AfterJson!));
        Assert.Equal(archived, JsonSerializer.Deserialize<ProductDto>(audits["products.reactivated"].BeforeJson!));
        Assert.Equal(reactivated, JsonSerializer.Deserialize<ProductDto>(audits["products.reactivated"].AfterJson!));
        var messages = await platform.OutboxMessages.ToListAsync();
        Assert.Equal(events.Select(message => message.EventId).Order(), messages.Select(message => message.Id).Order());
        Assert.All(messages, message =>
        {
            Assert.Equal(scope.TenantId, message.TenantId);
            Assert.Equal(scope.CompanyId, message.CompanyId);
            Assert.Equal("tests.products.atomicity.v1", message.EventType);
        });
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("archive")]
    [InlineData("reactivate")]
    public async Task FailureAfterRealPlatformFlushRestoresTheWholeOperationAndAllowsSameScopeRetry(string operation)
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        ProductDto? original = null;
        var priorAudits = 0;
        if (operation != "create")
        {
            original = await scope.Service.CreateAsync(Request("SKU-1", "Original widget"), CancellationToken.None);
            priorAudits++;
        }
        if (operation == "reactivate")
        {
            original = await scope.Service.SetArchivedAsync(original!.Id, original.ConcurrencyStamp, true, CancellationToken.None);
            priorAudits++;
        }
        Task<ProductDto> Execute() => operation switch
        {
            "create" => scope.Service.CreateAsync(Request("SKU-1", "New widget"), CancellationToken.None),
            "update" => scope.Service.UpdateAsync(original!.Id,
                Request("SKU-CHANGED", "Changed widget") with
                {
                    Description = "Changed description",
                    Barcode = "changed-barcode",
                    SalePrice = 99.5m,
                    Cost = 9m,
                    SalesUnitCode = "KGM",
                    PurchaseUnitCode = "KGM",
                    ConcurrencyStamp = original.ConcurrencyStamp
                }, CancellationToken.None),
            _ => scope.Service.SetArchivedAsync(original!.Id, original.ConcurrencyStamp, operation == "archive", CancellationToken.None)
        };
        var failedEvent = scope.NewEvent();
        scope.Audit.PendingEvent = failedEvent;
        scope.Audit.FailAfterFlush = true;

        await Assert.ThrowsAsync<InjectedAuditException>(Execute);

        await AssertCounts(scope, original is null ? 0 : 1, priorAudits, 0);
        AssertClean(scope);
        await using (var reader = scope.ReadProducts())
        {
            var persisted = await reader.Products.SingleOrDefaultAsync();
            if (original is null) Assert.Null(persisted);
            else Assert.Equal(original, ToDto(Assert.IsType<Product>(persisted)));
        }
        var successfulEvent = scope.NewEvent();
        scope.Audit.PendingEvent = successfulEvent;
        var retried = await Execute();

        await AssertCounts(scope, 1, priorAudits + 1, 1);
        await using var platform = scope.ReadPlatform();
        Assert.Equal(successfulEvent.EventId, await platform.OutboxMessages.Select(message => message.Id).SingleAsync());
        Assert.False(await platform.OutboxMessages.AnyAsync(message => message.Id == failedEvent.EventId));
        await using var products = scope.ReadProducts();
        Assert.Equal(retried, ToDto(await products.Products.SingleAsync()));
    }

    [Fact]
    public async Task CancellationAfterRealPlatformFlushRollsBackAndAllowsUncancelledRetry()
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        using var cancellation = new CancellationTokenSource();
        scope.Audit.PendingEvent = scope.NewEvent();
        scope.Audit.AfterFlush = cancellation.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            scope.Service.CreateAsync(Request("CANCELLED", "Cancelled widget"), cancellation.Token));

        await AssertCounts(scope, 0, 0, 0);
        AssertClean(scope);
        await scope.Service.CreateAsync(Request("CANCELLED", "Retried widget"), CancellationToken.None);
        await AssertCounts(scope, 1, 1, 0);
    }

    [Fact]
    public async Task InvalidCurrencyAndUnitReferencesLeaveNoWritesAndAllowSameScopeRetry()
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        scope.Platform.CompanyCurrencies.Add(new CompanyCurrency
        {
            Id = Guid.NewGuid(),
            TenantId = scope.TenantId,
            CompanyId = scope.CompanyId,
            Code = "EUR",
            Name = "Euro",
            Symbol = "EUR",
            MinorUnits = 2,
            IsActive = false,
            ConcurrencyStamp = Guid.NewGuid().ToString("N")
        });
        scope.Products.UnitsOfMeasure.Add(new UnitOfMeasure
        {
            Code = "INACTIVE-ATOMIC",
            Name = "Inactive atomicity unit",
            Category = "Count",
            DecimalPrecision = 0,
            IsActive = false
        });
        await scope.Platform.SaveChangesAsync();
        await scope.Products.SaveChangesAsync();
        scope.Platform.ChangeTracker.Clear();
        scope.Products.ChangeTracker.Clear();
        (ProductRequest Request, string Field)[] invalidRequests =
        [
            (Request("REFERENCE", "Unknown currency") with { CurrencyCode = "ZZZ" }, "currencyCode"),
            (Request("REFERENCE", "Inactive currency") with { CurrencyCode = "EUR" }, "currencyCode"),
            (Request("REFERENCE", "Unknown unit") with { SalesUnitCode = "UNKNOWN" }, "units"),
            (Request("REFERENCE", "Inactive unit") with { PurchaseUnitCode = "INACTIVE-ATOMIC" }, "units")
        ];

        foreach (var (request, field) in invalidRequests)
        {
            var failure = await Assert.ThrowsAsync<ProductValidationException>(() => scope.Service.CreateAsync(request, CancellationToken.None));
            Assert.Contains(field, failure.Errors.Keys);
            AssertClean(scope);
            await AssertCounts(scope, 0, 0, 0);
        }
        Assert.Equal(0, scope.Audit.FlushCalls);
        var created = await scope.Service.CreateAsync(Request("REFERENCE", "Valid reference retry"), CancellationToken.None);
        await AssertCounts(scope, 1, 1, 0);

        await Assert.ThrowsAsync<ProductConflictException>(() =>
            scope.Service.CreateAsync(Request(created.Sku, "Duplicate preflight"), CancellationToken.None));
        AssertClean(scope);
        await AssertCounts(scope, 1, 1, 0);
        await using var reader = scope.ReadProducts();
        Assert.Equal(created, ToDto(await reader.Products.SingleAsync()));
    }

    [Fact]
    public async Task StaleUpdateAndArchiveRequestsDoNotWriteAuditsOrPreventValidRetries()
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        var created = await scope.Service.CreateAsync(Request("STALE", "Original widget"), CancellationToken.None);
        var updated = await scope.Service.UpdateAsync(created.Id,
            Request(created.Sku, "Current widget") with { ConcurrencyStamp = created.ConcurrencyStamp }, CancellationToken.None);

        await Assert.ThrowsAsync<ProductConcurrencyException>(() => scope.Service.UpdateAsync(created.Id,
            Request(created.Sku, "Stale widget") with { ConcurrencyStamp = created.ConcurrencyStamp }, CancellationToken.None));
        AssertClean(scope);
        await Assert.ThrowsAsync<ProductConcurrencyException>(() =>
            scope.Service.SetArchivedAsync(created.Id, created.ConcurrencyStamp, true, CancellationToken.None));
        AssertClean(scope);
        await AssertCounts(scope, 1, 2, 0);
        await using (var reader = scope.ReadProducts()) Assert.Equal(updated, ToDto(await reader.Products.SingleAsync()));

        var archived = await scope.Service.SetArchivedAsync(updated.Id, updated.ConcurrencyStamp, true, CancellationToken.None);
        Assert.True(archived.IsArchived);
        await AssertCounts(scope, 1, 3, 0);
    }

    [Fact]
    public async Task ConcurrentDatabaseWriterRollsBackStagedOutboxAndFailedUpdateThenAllowsRetry()
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        var original = await scope.Service.CreateAsync(Request("CONCURRENT", "Original widget"), CancellationToken.None);
        var winningStamp = Guid.NewGuid().ToString("N");
        scope.SaveHook.BeforeSave = async (_, cancellationToken) =>
        {
            // Use a separate connection with autocommit so the competing update persists
            // even when the main transaction rolls back due to concurrency exception
            await using var competingConnection = new NpgsqlConnection(scope.ConnectionString + ";Pooling=false");
            await competingConnection.OpenAsync(cancellationToken);
            await using var competing = new ProductsDbContext(
                new DbContextOptionsBuilder<ProductsDbContext>().UseNpgsql(competingConnection).Options,
                new TestTenant(scope.TenantId), new TestCompany(scope.CompanyId));
            var winner = await competing.Products.SingleAsync(cancellationToken);
            winner.Name = "Concurrent winner";
            winner.ConcurrencyStamp = winningStamp;
            await competing.SaveChangesAsync(cancellationToken);
        };
        await using (await scope.Transactions.BeginAsync(scope.Products, CancellationToken.None))
        {
            scope.Outbox.Add(scope.NewEvent());
            await Assert.ThrowsAsync<ProductConcurrencyException>(() => scope.Service.UpdateAsync(original.Id,
                Request(original.Sku, "Losing writer") with { ConcurrencyStamp = original.ConcurrencyStamp }, CancellationToken.None));
        }

        Assert.True(scope.SaveHook.Executed);
        Assert.IsType<DbUpdateConcurrencyException>(scope.SaveHook.LastFailure);
        AssertClean(scope);
        await AssertCounts(scope, 1, 1, 0);
        await using (var reader = scope.ReadProducts())
        {
            var winner = await reader.Products.SingleAsync();
            Assert.Equal("Concurrent winner", winner.Name);
            Assert.Equal(winningStamp, winner.ConcurrencyStamp);
        }
        var retried = await scope.Service.UpdateAsync(original.Id,
            Request(original.Sku, "Retried writer") with { ConcurrencyStamp = winningStamp }, CancellationToken.None);
        Assert.Equal("Retried writer", retried.Name);
        await AssertCounts(scope, 1, 2, 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RealDatabaseUniqueFailureClearsBusinessAndStagedPlatformRowsBeforeRetry(bool barcodeConflict)
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        scope.SaveHook.BeforeSave = (database, cancellationToken) => InsertCompetingProduct(scope, database, barcodeConflict, cancellationToken);
        await using (await scope.Transactions.BeginAsync(scope.Products, CancellationToken.None))
        {
            scope.Outbox.Add(scope.NewEvent());
            await Assert.ThrowsAsync<ProductConflictException>(() => scope.Service.CreateAsync(
                Request("RACING-SKU", "Losing widget") with { Barcode = "racing-barcode" }, CancellationToken.None));
        }

        Assert.True(scope.SaveHook.Executed);
        var failure = Assert.IsType<DbUpdateException>(scope.SaveHook.LastFailure);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        Assert.Equal(0, scope.Audit.FlushCalls);
        AssertClean(scope);
        await AssertCounts(scope, 1, 0, 0);
        await using (var reader = scope.ReadProducts()) Assert.Equal("Competing widget", await reader.Products.Select(product => product.Name).SingleAsync());

        await scope.Service.CreateAsync(Request("RETRIED-SKU", "Valid retry"), CancellationToken.None);
        await AssertCounts(scope, 2, 1, 0);
    }

    [Fact]
    public async Task CsvImportCommitsEachSuccessfulRowAcrossRealUniqueAndInvalidRowFailures()
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        scope.SaveHook.Matches = database => database.ChangeTracker.Entries<Product>()
            .Any(entry => entry.State == EntityState.Added && entry.Entity.Sku == "CSV-RACE");
        scope.SaveHook.BeforeSave = (database, cancellationToken) => InsertCompetingProduct(scope, database, false, cancellationToken);
        using var csv = new MemoryStream(Encoding.UTF8.GetBytes(
            "type,sku,name,salePrice,cost,currencyCode,salesUnitCode,purchaseUnitCode,tracksInventory\r\n" +
            "Product,CSV-FIRST,First widget,10,5,USD,EA,EA,true\r\n" +
            "Product,CSV-RACE,Rejected duplicate,10,5,USD,EA,EA,true\r\n" +
            "Product,CSV-INVALID,Invalid price,-1,5,USD,EA,EA,true\r\n" +
            "Product,CSV-LAST,Last widget,12,6,USD,EA,EA,true\r\n"));

        var result = await scope.Service.ImportCsvAsync(csv, CancellationToken.None);

        Assert.Equal(2, result.Imported);
        Assert.Collection(result.Errors, error => Assert.StartsWith("Line 3:", error), error => Assert.StartsWith("Line 4:", error));
        var failure = Assert.IsType<DbUpdateException>(scope.SaveHook.LastFailure);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(failure.InnerException).SqlState);
        await AssertCounts(scope, 3, 2, 0);
        await using var reader = scope.ReadProducts();
        var products = await reader.Products.ToDictionaryAsync(product => product.Sku);
        Assert.Equal("First widget", products["CSV-FIRST"].Name);
        Assert.Equal("Last widget", products["CSV-LAST"].Name);
        Assert.Equal("Competing widget", products["CSV-RACE"].Name);
        Assert.False(products.ContainsKey("CSV-INVALID"));
        await using var platform = scope.ReadPlatform();
        Assert.Equal(new[] { products["CSV-FIRST"].Id.ToString(), products["CSV-LAST"].Id.ToString() }.Order(),
            await platform.AuditLogs.Select(entry => entry.EntityId).OrderBy(id => id).ToArrayAsync());
    }

    [Fact]
    public async Task AtomicMutationsPreserveCompanyAndTenantIsolation()
    {
        await using var owner = await TestScope.CreateAsync(fixture.ConnectionString);
        await using var otherCompany = await TestScope.CreateAsync(fixture.ConnectionString, owner.TenantId);
        await using var otherTenant = await TestScope.CreateAsync(fixture.ConnectionString);
        var original = await owner.Service.CreateAsync(Request("SHARED-SKU", "Owner widget"), CancellationToken.None);

        foreach (var hidden in new[] { otherCompany, otherTenant })
        {
            Assert.Null(await hidden.Service.GetAsync(original.Id, CancellationToken.None));
            Assert.Empty((await hidden.Service.SearchAsync(new(), CancellationToken.None)).Items);
            await Assert.ThrowsAsync<KeyNotFoundException>(() => hidden.Service.UpdateAsync(original.Id,
                Request(original.Sku, "Forbidden widget") with { ConcurrencyStamp = original.ConcurrencyStamp }, CancellationToken.None));
            await Assert.ThrowsAsync<KeyNotFoundException>(() =>
                hidden.Service.SetArchivedAsync(original.Id, original.ConcurrencyStamp, true, CancellationToken.None));
            AssertClean(hidden);
            await hidden.Service.CreateAsync(Request(original.Sku, "Independent widget"), CancellationToken.None);
            await AssertCounts(hidden, 1, 1, 0);
        }
        await using (var tenantReader = owner.ReadProducts(otherTenant.TenantId, owner.CompanyId)) Assert.Empty(await tenantReader.Products.ToListAsync());
        await using (await otherCompany.Transactions.BeginAsync(otherCompany.Products, CancellationToken.None))
        {
            otherCompany.Products.Products.Add(NewProduct(owner.TenantId, owner.CompanyId, "FORBIDDEN", "Forbidden direct write"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => otherCompany.Products.SaveChangesAsync());
        }
        AssertClean(otherCompany);
        await AssertCounts(owner, 1, 1, 0);
        await using var reader = owner.ReadProducts();
        Assert.Equal(original, ToDto(await reader.Products.SingleAsync()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProductsAndContactsComposeUnderOneOuterTransaction(bool commit)
    {
        await using var scope = await TestScope.CreateAsync(fixture.ConnectionString);
        await using (var outer = await scope.Transactions.BeginAsync(scope.Products, CancellationToken.None))
        {
            scope.Audit.PendingEvent = scope.NewEvent();
            await scope.Service.CreateAsync(Request("COMPOSED", "Composed widget"), CancellationToken.None);
            scope.Audit.PendingEvent = scope.NewEvent();
            await scope.ContactService.CreateAsync(new(ContactKind.Organization, "Composed customer", null, null,
                "Composed customer", null, null, null, null, IsCustomer: true), CancellationToken.None);
            // Inside transaction: with shared connection, readers see uncommitted changes
            await AssertCounts(scope, 1, 2, 2);
            await using (var reader = scope.ReadContacts()) Assert.Single(await reader.Contacts.ToListAsync());
            if (commit) await outer.CommitAsync(CancellationToken.None);
        }

        // After commit/rollback: committed data persists, rolled back data is gone
        await AssertCounts(scope, commit ? 1 : 0, commit ? 2 : 0, commit ? 2 : 0);
        await using (var reader = scope.ReadContacts()) Assert.Equal(commit ? 1 : 0, await reader.Contacts.CountAsync());
        if (!commit)
        {
            AssertClean(scope);
            Assert.Empty(scope.Contacts.ChangeTracker.Entries());
            Assert.Null(scope.Contacts.Database.CurrentTransaction);
            await scope.Service.CreateAsync(Request("COMPOSED", "Independent retry"), CancellationToken.None);
            await AssertCounts(scope, 1, 1, 0);
            await using var reader = scope.ReadContacts();
            Assert.Empty(await reader.Contacts.ToListAsync());
        }
    }

    private static ProductRequest Request(string sku, string name) =>
        new(ProductType.Product, sku, name, "Original description", null, 12.3456m, 4.25m, "usd", "ea", "ea", true);

    private static ProductDto ToDto(Product product) => new(product.Id, product.Type, product.Sku, product.Name,
        product.Description, product.Barcode, product.SalePrice, product.Cost, product.CurrencyCode,
        product.SalesUnitCode, product.PurchaseUnitCode, product.TracksInventory, product.IsArchived,
        product.CreatedAtUtc, product.UpdatedAtUtc, product.CreatedBy, product.UpdatedBy, product.ConcurrencyStamp);

    private static Product NewProduct(Guid tenantId, Guid companyId, string sku, string name, string? barcode = null) => new()
    {
        Id = Guid.NewGuid(),
        TenantId = tenantId,
        CompanyId = companyId,
        Type = ProductType.Product,
        Sku = sku,
        Name = name,
        Barcode = barcode,
        SalePrice = 1m,
        Cost = 1m,
        CurrencyCode = "USD",
        SalesUnitCode = "EA",
        PurchaseUnitCode = "EA",
        TracksInventory = true,
        CreatedAtUtc = FixedClock.Now,
        UpdatedAtUtc = FixedClock.Now,
        ConcurrencyStamp = Guid.NewGuid().ToString("N")
    };

    private static async Task InsertCompetingProduct(TestScope scope, ProductsDbContext database, bool barcodeConflict, CancellationToken cancellationToken)
    {
        var pending = database.ChangeTracker.Entries<Product>().Single(entry => entry.State == EntityState.Added).Entity;
        // Use a separate connection with autocommit so the competing product persists
        // even when the main transaction rolls back due to unique violation
        await using var competingConnection = new NpgsqlConnection(scope.ConnectionString + ";Pooling=false");
        await competingConnection.OpenAsync(cancellationToken);
        await using var competing = new ProductsDbContext(
            new DbContextOptionsBuilder<ProductsDbContext>().UseNpgsql(competingConnection).Options,
            new TestTenant(scope.TenantId), new TestCompany(scope.CompanyId));
        competing.Products.Add(NewProduct(scope.TenantId, scope.CompanyId,
            barcodeConflict ? "COMPETING-SKU" : pending.Sku, "Competing widget", barcodeConflict ? pending.Barcode : null));
        await competing.SaveChangesAsync(cancellationToken);
    }

    private static void AssertClean(TestScope scope)
    {
        Assert.Empty(scope.Products.ChangeTracker.Entries());
        Assert.Empty(scope.Platform.ChangeTracker.Entries());
        Assert.Null(scope.Products.Database.CurrentTransaction);
        Assert.Null(scope.Platform.Database.CurrentTransaction);
    }

    private static async Task AssertCounts(TestScope scope, int products, int audits, int events)
    {
        await using var productReader = scope.ReadProducts();
        await using var platformReader = scope.ReadPlatform();
        Assert.Equal(products, await productReader.Products.CountAsync());
        Assert.Equal(audits, await platformReader.AuditLogs.CountAsync(entry => entry.CompanyId == scope.CompanyId));
        Assert.Equal(events, await platformReader.OutboxMessages.CountAsync(message => message.CompanyId == scope.CompanyId));
    }

    private sealed class TestScope(ServiceProvider provider, IServiceScope services, DbConnection sharedConnection,
        ServiceCollection registrations, Guid tenantId, Guid companyId, Guid userId, string connectionString) : IAsyncDisposable
    {
        public Guid TenantId { get; } = tenantId;
        public Guid CompanyId { get; } = companyId;
        public Guid UserId { get; } = userId;
        public string ConnectionString { get; } = connectionString;
        private readonly ServiceCollection _registrations = registrations;
        public PlatformDbContext Platform => services.ServiceProvider.GetRequiredService<PlatformDbContext>();
        public ProductsDbContext Products => services.ServiceProvider.GetRequiredService<ProductsDbContext>();
        public ContactsDbContext Contacts => services.ServiceProvider.GetRequiredService<ContactsDbContext>();
        public IProductService Service => services.ServiceProvider.GetRequiredService<IProductService>();
        public IContactService ContactService => services.ServiceProvider.GetRequiredService<IContactService>();
        public IBusinessTransactionCoordinator Transactions => services.ServiceProvider.GetRequiredService<IBusinessTransactionCoordinator>();
        public InjectingAudit Audit => services.ServiceProvider.GetRequiredService<InjectingAudit>();
        public IOutboxWriter Outbox => services.ServiceProvider.GetRequiredService<IOutboxWriter>();
        public OneShotSaveHook SaveHook => services.ServiceProvider.GetRequiredService<OneShotSaveHook>();

        public TestEvent NewEvent() => new(Guid.NewGuid(), services.ServiceProvider.GetRequiredService<IClock>().UtcNow);
        public PlatformDbContext ReadPlatform() => new(new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(sharedConnection).Options, new TestTenant(TenantId));
        public ProductsDbContext ReadProducts(Guid? tenant = null, Guid? company = null) => new(
            new DbContextOptionsBuilder<ProductsDbContext>().UseNpgsql(sharedConnection).Options,
            new TestTenant(tenant ?? TenantId), new TestCompany(company ?? CompanyId));
        public ContactsDbContext ReadContacts() => new(new DbContextOptionsBuilder<ContactsDbContext>().UseNpgsql(sharedConnection).Options,
            new TestTenant(TenantId), new TestCompany(CompanyId));

        public static async Task<TestScope> CreateAsync(string connectionString, Guid? existingTenantId = null)
        {
            Console.Error.WriteLine("[DEBUG] TestScope.CreateAsync started");
            var tenantId = existingTenantId ?? Guid.NewGuid();
            var companyId = Guid.NewGuid();
            var userId = Guid.NewGuid();

            // Create shared connection (not pooled)
            var sharedConnection = new NpgsqlConnection(connectionString + ";Pooling=false");
            await sharedConnection.OpenAsync();
            Console.Error.WriteLine("[DEBUG] Shared connection opened");

            // Ensure pg_trgm extension exists
            await using (var cmd = sharedConnection.CreateCommand())
            {
                cmd.CommandText = "CREATE EXTENSION IF NOT EXISTS pg_trgm";
                await cmd.ExecuteNonQueryAsync();
            }
            Console.Error.WriteLine("[DEBUG] pg_trgm extension ensured");

            var registry = new IntegrationEventRegistry();
            // This event is explicitly staged by the test; Products does not publish a production event contract.
            registry.Add<TestEvent>("tests.products.atomicity.v1");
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
                    TraceIdentifier = "products-atomicity-test"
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
            new ProductsModule().ConfigureServices(registrations, configuration);
            new SalesModule().ConfigureServices(registrations, configuration);
            new PurchasingModule().ConfigureServices(registrations, configuration);
            new InventoryModule().ConfigureServices(registrations, configuration);
            new AccountingModule().ConfigureServices(registrations, configuration);
            new CrmModule().ConfigureServices(registrations, configuration);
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
            // Register OneShotSaveHook for tests that need to capture DbUpdateException
            // Note: This may interfere with EF Core compiled query cache, but is required for these tests
            registrations.AddScoped<OneShotSaveHook>();
            registrations.AddScoped<ISaveChangesInterceptor>(provider => provider.GetRequiredService<OneShotSaveHook>());
            registrations.AddScoped<AuditLogService>();
            registrations.AddScoped<InjectingAudit>();
            registrations.AddScoped<IAuditLogWriter>(provider => provider.GetRequiredService<InjectingAudit>());
            registrations.AddScoped<PostgresOutboxWriter>();
            registrations.AddScoped<IOutboxWriter>(provider => provider.GetRequiredService<PostgresOutboxWriter>());
            registrations.AddScoped<ICompanyUserDirectory, CompanyUserDirectory>();
            // registrations.AddScoped<ICurrencyConfigurationService, CurrencyConfigurationService>();

            Console.Error.WriteLine("[DEBUG] Building service provider...");
            var provider = registrations.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
            Console.Error.WriteLine("[DEBUG] Service provider built, creating scope...");
            var services = provider.CreateScope();
            Console.Error.WriteLine("[DEBUG] Scope created, creating TestScope...");
            var scope = new TestScope(provider, services, sharedConnection, registrations, tenantId, companyId, userId, connectionString);
            Console.Error.WriteLine("[DEBUG] TestScope created, seeding data...");
            try
            {
                Console.Error.WriteLine("[DEBUG] Adding tenant...");
                if (existingTenantId is null)
                    scope.Platform.Tenants.Add(new Tenant { Id = tenantId, Name = "Products atomicity", Slug = $"atomic-{tenantId:N}", TimeZoneId = "UTC", IsActive = true, CreatedAtUtc = FixedClock.Now });
                Console.Error.WriteLine("[DEBUG] Adding company...");
                scope.Platform.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Code = companyId.ToString("N")[..20], Name = "Products atomicity", BaseCurrencyCode = "USD", TimeZoneId = "UTC", IsActive = true });
                Console.Error.WriteLine("[DEBUG] Adding company currency...");
                scope.Platform.CompanyCurrencies.Add(new CompanyCurrency
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    CompanyId = companyId,
                    Code = "USD",
                    Name = "US Dollar",
                    Symbol = "$",
                    MinorUnits = 2,
                    IsActive = true,
                    ConcurrencyStamp = Guid.NewGuid().ToString("N")
                });
                Console.Error.WriteLine("[DEBUG] Saving changes...");
                await scope.Platform.SaveChangesAsync();
                Console.Error.WriteLine("[DEBUG] SaveChangesAsync completed");
                scope.Platform.ChangeTracker.Clear();
                Console.Error.WriteLine("[DEBUG] TestScope.CreateAsync completed successfully");
                return scope;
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
        public ProductsDbContext Products => services.ServiceProvider.GetRequiredService<ProductsDbContext>();
        public ContactsDbContext Contacts => services.ServiceProvider.GetRequiredService<ContactsDbContext>();
        public IProductService Service => services.ServiceProvider.GetRequiredService<IProductService>();
        public IContactService ContactService => services.ServiceProvider.GetRequiredService<IContactService>();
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

    private sealed class InjectingAudit(AuditLogService realAudit, IOutboxWriter outbox) : IAuditLogWriter
    {
        public int FlushCalls { get; private set; }
        public bool FailAfterFlush { get; set; }
        public Action? AfterFlush { get; set; }
        public TestEvent? PendingEvent { get; set; }

        public void Append(AuditWriteEntry entry) => realAudit.Append(entry);

        public async Task FlushAsync(CancellationToken cancellationToken)
        {
            FlushCalls++;
            if (PendingEvent is { } message) { PendingEvent = null; outbox.Add(message); }
            await realAudit.FlushAsync(cancellationToken);
            var afterFlush = AfterFlush;
            AfterFlush = null;
            afterFlush?.Invoke();
            if (FailAfterFlush) { FailAfterFlush = false; throw new InjectedAuditException(); }
        }
    }

    private sealed class OneShotSaveHook : SaveChangesInterceptor
    {
        public Func<ProductsDbContext, CancellationToken, Task>? BeforeSave { get; set; }
        public Func<ProductsDbContext, bool>? Matches { get; set; }
        public Exception? LastFailure { get; private set; }
        public bool Executed { get; private set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            // Only intercept ProductsDbContext - ignore other DbContexts (like PlatformDbContext)
            if (eventData.Context is not ProductsDbContext database)
            {
                return result;
            }
            Console.Error.WriteLine($"OneShotSaveHook.SavingChangesAsync called, BeforeSave={BeforeSave != null}, Matches={Matches != null}");
            if (BeforeSave is { } callback && (Matches is null || Matches(database)))
            {
                Console.Error.WriteLine("OneShotSaveHook: Executing BeforeSave callback");
                BeforeSave = null;
                Executed = true;
                await callback(database, cancellationToken);
            }
            return result;
        }

        public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is ProductsDbContext)
            {
                LastFailure = eventData.Exception;
                Console.Error.WriteLine($"OneShotSaveHook.SaveChangesFailedAsync: {eventData.Exception?.GetType().Name}");
            }
            return Task.CompletedTask;
        }

        public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(
            ConcurrencyExceptionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context is ProductsDbContext)
            {
                LastFailure = eventData.Exception;
                Console.Error.WriteLine($"OneShotSaveHook.ThrowingConcurrencyExceptionAsync: {eventData.Exception?.GetType().Name}");
            }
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
                        // Match DbContextOptions<T>, IScopedDbContextLease<T>, IDbContextPool<T>, and the DbContext itself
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
            // Add SaveChangesInterceptors registered as ISaveChangesInterceptor
            var saveChangesInterceptors = sp.GetServices<ISaveChangesInterceptor>();
            foreach (var interceptor in saveChangesInterceptors)
            {
                builder.AddInterceptors(interceptor);
            }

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
            // Add SaveChangesInterceptors registered as ISaveChangesInterceptor ONLY for ProductsDbContext
            // to avoid interfering with other DbContexts' transaction behavior and compiled query cache
            if (typeof(TContext) == typeof(ProductsDbContext))
            {
                var saveChangesInterceptors = sp.GetServices<ISaveChangesInterceptor>();
                foreach (var interceptor in saveChangesInterceptors)
                {
                    builder.AddInterceptors(interceptor);
                }
            }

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
}
