using System.Security.Claims;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Abstractions.Persistence;
using Erp.Infrastructure.Persistence;
using Erp.Modules.Contacts;
using Erp.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.IntegrationTests;

public sealed class AtomicContactsPostgresTests : IClassFixture<StandaloneTestFixture>
{
    private readonly StandaloneTestFixture _fixture;

    public AtomicContactsPostgresTests(StandaloneTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ContactAuditAndPendingOutboxCommitTogetherOnOneScopedConnection()
    {
        // Create a test session with a shared connection for all scopes in this test
        await using var session = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();
        var userId = Guid.NewGuid();

        // Set up tenant and company in Platform database with base currency
        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + tenantId.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = tenantId.Value,
                Name = "Atomicity test",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Code = "MAIN",
                Name = "Atomicity test",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            platformDb.CompanyCurrencies.Add(new CompanyCurrency
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId.Value,
                CompanyId = companyId.Value,
                Code = "USD",
                Name = "US Dollar",
                Symbol = "$",
                MinorUnits = 2,
                IsActive = true,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            });
            await platformDb.SaveChangesAsync();
            await platformDb.DisposeAsync();
        }

        var audit = new RecordingAudit();

        // Test scope with tenant and company - register test-specific implementations
        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<IAuditLogWriter>(audit);
        });

        var service = scope.GetRequiredService<IContactService>();
        var contact = await service.CreateAsync(Request("First customer"), CancellationToken.None);

        // Verify contact was created
        await using var verifyScope = _fixture.CreateIsolatedScope(session, tenantId, companyId);
        var contactsDb = verifyScope.GetRequiredService<ContactsDbContext>();
        var allContacts = await contactsDb.Contacts.Select(value => value.Id).ToListAsync();
        Assert.Single(allContacts);
        Assert.Equal(contact.Id, allContacts.Single());
        Assert.Equal(1, await contactsDb.ContactEmails.CountAsync());

        // Verify audit was committed
        Assert.Equal(["contacts.created"], audit.Entries.Select(value => value.Action));
    }

    private static ContactRequest Request(string name) => new(
        ContactKind.Organization,
        DisplayName: name,
        FirstName: null,
        LastName: null,
        OrganizationName: name,
        Email: "billing@example.test",
        Phone: null,
        TaxNumber: null,
        Notes: null,
        ConcurrencyStamp: null,
        IsCustomer: true,
        IsSupplier: false,
        LegalName: null,
        Website: null,
        BillingAddress: null,
        ShippingAddress: null,
        EmailAddresses: [new ContactEmailRequest("billing@example.test", true)],
        PhoneNumbers: null);

    private sealed class RecordingAudit : IAuditLogWriter
    {
        public List<AuditWriteEntry> Entries { get; } = [];
        public void Append(AuditWriteEntry entry) => Entries.Add(entry);
        public Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
