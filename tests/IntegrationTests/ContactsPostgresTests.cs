using Erp.Abstractions.Context;
using Erp.Abstractions.Auditing;
using Erp.Infrastructure.Persistence;
using Erp.Modules.Contacts;
using Erp.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.IntegrationTests;

public sealed class ContactsPostgresTests : IClassFixture<StandaloneTestFixture>
{
    private readonly StandaloneTestFixture _fixture;

    public ContactsPostgresTests(StandaloneTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ContactsAreCompanyIsolatedAndConcurrencyIsEnforced()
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
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Test Tenant",
                Slug = slug,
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
            // Explicitly dispose to ensure transaction cleanup on shared connection
            await platformDb.DisposeAsync();
        }

        // Test ContactService with full DI - create initial contact for isolation test (without audit)
        await using var setupServiceScope = _fixture.CreateIsolatedScope(session, tenantId, companyA);
        var setupService = setupServiceScope.GetRequiredService<IContactService>();
        var contact = await setupService.CreateAsync(new(ContactKind.Organization, "Acme", null, null,
            "Acme", "billing@example.test", null, null, null, IsCustomer: true,
            EmailAddresses: [new("billing@example.test", true)]), CancellationToken.None);
        var contactId = contact.Id;

        // Test company isolation at DbContext level (read-only)
        await using var scopeA = _fixture.CreateIsolatedScope(session, tenantId, companyA);
        await using var scopeB = _fixture.CreateIsolatedScope(session, tenantId, companyB);
        var dbA = scopeA.GetRequiredService<ContactsDbContext>();
        var dbB = scopeB.GetRequiredService<ContactsDbContext>();

        // Verify company isolation - companyA can see, companyB cannot
        Assert.Equal(contactId, await dbA.Contacts.Select(x => x.Id).SingleAsync());
        Assert.Empty(await dbB.Contacts.ToListAsync());

        // Now test with audit - create supplier, update, archive
        var audit = new RecordingAudit();
        await using var serviceScope = _fixture.CreateIsolatedScope(session, tenantId, companyA, services =>
        {
            services.AddSingleton<IAuditLogWriter>(audit);
        });
        var service = serviceScope.GetRequiredService<IContactService>();
        var supplier = await service.CreateAsync(new(ContactKind.Organization, "Supplier One", null, null,
            "Supplier One", "primary@supplier.test", null, null, null, IsSupplier: true,
            EmailAddresses: [new("primary@supplier.test", true), new("orders@supplier.test")]), CancellationToken.None);
        Assert.True(supplier.IsSupplier);
        Assert.Equal(2, supplier.EmailAddresses.Count);
        Assert.Equal(supplier.Id, Assert.Single((await service.SearchAsync(new(IsSupplier: true), CancellationToken.None)).Items).Id);
        var changed = await service.UpdateAsync(supplier.Id, new(ContactKind.Organization, "Supplier Updated", null,
            null, "Supplier One", supplier.Email, null, null, null, supplier.ConcurrencyStamp, IsSupplier: true), CancellationToken.None);
        var archived = await service.SetArchivedAsync(changed.Id, changed.ConcurrencyStamp, true, CancellationToken.None);
        Assert.True(archived.IsArchived);
        Assert.Equal(["contacts.created", "contacts.updated", "contacts.archived"], audit.Entries.Select(value => value.Action));

        // Test concurrency
        await using var scope1 = _fixture.CreateIsolatedScope(session, tenantId, companyA);
        await using var scope2 = _fixture.CreateIsolatedScope(session, tenantId, companyA);
        var db1 = scope1.GetRequiredService<ContactsDbContext>();
        var db2 = scope2.GetRequiredService<ContactsDbContext>();
        var first = await db1.Contacts.SingleAsync(value => value.Id == contactId);
        var second = await db2.Contacts.SingleAsync(value => value.Id == contactId);
        second.DisplayName = "Second writer";
        second.ConcurrencyStamp = Guid.NewGuid().ToString("N");
        await db2.SaveChangesAsync();
        first.DisplayName = "Stale writer";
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
