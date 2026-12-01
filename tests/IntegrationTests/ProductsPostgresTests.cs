using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Currencies;
using Erp.Infrastructure.Persistence;
using Erp.Modules.Products;
using Erp.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.IntegrationTests;

public sealed class ProductsPostgresTests : IClassFixture<StandaloneTestFixture>
{
    private readonly StandaloneTestFixture _fixture;

    public ProductsPostgresTests(StandaloneTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ProductWorkflowEnforcesIsolationUniquenessConcurrencyAndAudit()
    {
        var tenantId = TenantId.New();
        var companyA = CompanyId.New();
        var companyB = CompanyId.New();

        // Create a test session with a shared connection for all scopes in this test
        await using var session = await _fixture.CreateTestSession();

        // Set up tenant and company in Platform database with base currency
        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Test Tenant",
                Slug = "test-tenant",
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyA.Value,
                TenantId = tenantId.Value,
                Name = "Test Company A",
                Code = "TESTA",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyB.Value,
                TenantId = tenantId.Value,
                Name = "Test Company B",
                Code = "TESTB",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            platformDb.CompanyCurrencies.Add(new CompanyCurrency
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId.Value,
                CompanyId = companyA.Value,
                Code = "USD",
                Name = "US Dollar",
                Symbol = "$",
                MinorUnits = 2,
                IsActive = true,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            });
            platformDb.CompanyCurrencies.Add(new CompanyCurrency
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId.Value,
                CompanyId = companyB.Value,
                Code = "USD",
                Name = "US Dollar",
                Symbol = "$",
                MinorUnits = 2,
                IsActive = true,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            });
            await platformDb.SaveChangesAsync();
        }

        // Test company isolation at DbContext level
        await using var scopeA = _fixture.CreateIsolatedScope(session, tenantId, companyA);
        await using var scopeB = _fixture.CreateIsolatedScope(session, tenantId, companyB);
        var dbA = scopeA.GetRequiredService<ProductsDbContext>();
        var dbB = scopeB.GetRequiredService<ProductsDbContext>();

        var audit = new RecordingAudit();
        await using var serviceScope = _fixture.CreateIsolatedScope(session, tenantId, companyA, services =>
        {
            services.AddSingleton<IAuditLogWriter>(audit);
        });
        var service = serviceScope.GetRequiredService<IProductService>();
        var productOptions = await service.GetOptionsAsync(CancellationToken.None);
        Assert.Equal("USD", productOptions.BaseCurrencyCode);
        Assert.Equal("USD", Assert.Single(productOptions.Currencies).Code);
        Assert.Contains(productOptions.Units, unit => unit.Code == "EA" && unit.Name == "Each");
        var created = await service.CreateAsync(new(ProductType.Product, " widget-1 ", "Widget", "Stock item", "012345",
            12.3456m, 4.25m, "usd", "ea", "ea", true), CancellationToken.None);
        Assert.Equal("WIDGET-1", created.Sku);
        Assert.Equal(created.Id, Assert.Single((await service.SearchAsync(new(Search: "widget", TracksInventory: true), CancellationToken.None)).Items).Id);

        await Assert.ThrowsAsync<ProductConflictException>(() => service.CreateAsync(new(ProductType.Product,
            "WIDGET-1", "Duplicate", null, null, 1m, 1m, "USD", "EA", "EA", true), CancellationToken.None));

        var changed = await service.UpdateAsync(created.Id, new(ProductType.Product, created.Sku, "Widget Pro",
            created.Description, created.Barcode, 15m, created.Cost, created.CurrencyCode, created.SalesUnitCode,
            created.PurchaseUnitCode, created.TracksInventory, created.ConcurrencyStamp), CancellationToken.None);
        var archived = await service.SetArchivedAsync(changed.Id, changed.ConcurrencyStamp, true, CancellationToken.None);
        var reactivated = await service.SetArchivedAsync(archived.Id, archived.ConcurrencyStamp, false, CancellationToken.None);
        Assert.False(reactivated.IsArchived);
        Assert.Equal(["products.created", "products.updated", "products.archived", "products.reactivated"],
            audit.Entries.Select(entry => entry.Action));

        // Verify company isolation - companyA can see, companyB cannot
        Assert.Equal(1, await dbA.Products.CountAsync());
        Assert.Empty(await dbB.Products.ToListAsync());

        // Test concurrency
        await using var scope1 = _fixture.CreateIsolatedScope(session, tenantId, companyA);
        await using var scope2 = _fixture.CreateIsolatedScope(session, tenantId, companyA);
        var db1 = scope1.GetRequiredService<ProductsDbContext>();
        var db2 = scope2.GetRequiredService<ProductsDbContext>();
        var first = await db1.Products.SingleAsync(product => product.Id == created.Id);
        var second = await db2.Products.SingleAsync(product => product.Id == created.Id);
        second.Name = "Second writer";
        second.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        await db2.SaveChangesAsync();
        first.Name = "Stale writer";
        first.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db1.SaveChangesAsync());
    }

    private sealed class RecordingAudit : IAuditLogWriter
    {
        public List<AuditWriteEntry> Entries { get; } = [];
        public void Append(AuditWriteEntry entry) => Entries.Add(entry);
        public Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
