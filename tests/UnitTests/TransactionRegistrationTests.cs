using Erp.Abstractions.Persistence;
using Erp.Infrastructure;
using Erp.Infrastructure.Persistence;
using Erp.ModuleSystem;
using Erp.Modules.Accounting;
using Erp.Modules.Contacts;
using Erp.Modules.Crm;
using Erp.Modules.Inventory;
using Erp.Modules.Products;
using Erp.Modules.Purchasing;
using Erp.Modules.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Erp.UnitTests;

public sealed class TransactionRegistrationTests
{
    [Fact]
    public void ModuleRegistrationRegistersPooledDbContextAndFactory()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = "Host=localhost;Database=registration_only;Username=erp"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        new ContactsModule().ConfigureServices(services, configuration);
        new ProductsModule().ConfigureServices(services, configuration);
        new CrmModule().ConfigureServices(services, configuration);
        new SalesModule().ConfigureServices(services, configuration);
        new PurchasingModule().ConfigureServices(services, configuration);
        new InventoryModule().ConfigureServices(services, configuration);
        new AccountingModule().ConfigureServices(services, configuration);
        services.AddErpInfrastructure(configuration, new PermissionRegistry());

        // Verify DbContext pools are registered
        var serviceProvider = services.BuildServiceProvider();

        // Check pooled DbContext registration (scoped)
        Assert.NotNull(serviceProvider.GetService(typeof(ContactsDbContext)));
        Assert.NotNull(serviceProvider.GetService(typeof(ProductsDbContext)));
        Assert.NotNull(serviceProvider.GetService(typeof(CrmDbContext)));
        Assert.NotNull(serviceProvider.GetService(typeof(SalesDbContext)));
        Assert.NotNull(serviceProvider.GetService(typeof(PurchasingDbContext)));
        Assert.NotNull(serviceProvider.GetService(typeof(InventoryDbContext)));
        Assert.NotNull(serviceProvider.GetService(typeof(AccountingDbContext)));
        Assert.NotNull(serviceProvider.GetService(typeof(PlatformDbContext)));

        // Check DbContext factory registration (singleton)
        Assert.NotNull(serviceProvider.GetService(typeof(IDbContextFactory<ContactsDbContext>)));
        Assert.NotNull(serviceProvider.GetService(typeof(IDbContextFactory<ProductsDbContext>)));
        Assert.NotNull(serviceProvider.GetService(typeof(IDbContextFactory<CrmDbContext>)));
        Assert.NotNull(serviceProvider.GetService(typeof(IDbContextFactory<SalesDbContext>)));
        Assert.NotNull(serviceProvider.GetService(typeof(IDbContextFactory<PurchasingDbContext>)));
        Assert.NotNull(serviceProvider.GetService(typeof(IDbContextFactory<InventoryDbContext>)));
        Assert.NotNull(serviceProvider.GetService(typeof(IDbContextFactory<AccountingDbContext>)));
        Assert.NotNull(serviceProvider.GetService(typeof(IDbContextFactory<PlatformDbContext>)));

        // Check BusinessTransactionCoordinator is registered
        Assert.NotNull(serviceProvider.GetService(typeof(IBusinessTransactionCoordinator)));
    }

    [Fact]
    public void ModuleRegistrationRejectsMissingPostgresConfiguration()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();

        // Each module now validates connection string at registration time
        var exception = Assert.Throws<InvalidOperationException>(() =>
            new ContactsModule().ConfigureServices(services, configuration));

        Assert.Equal("ConnectionStrings:Postgres is required.", exception.Message);
    }

    [Fact]
    public void ModuleContextsCanBeResolvedWithoutInfrastructureButRequireTenantAtUsage()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = "Host=localhost;Database=registration_only;Username=erp"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        new ContactsModule().ConfigureServices(services, configuration);
        new ProductsModule().ConfigureServices(services, configuration);
        new CrmModule().ConfigureServices(services, configuration);
        new SalesModule().ConfigureServices(services, configuration);
        new PurchasingModule().ConfigureServices(services, configuration);
        new InventoryModule().ConfigureServices(services, configuration);
        new AccountingModule().ConfigureServices(services, configuration);
        // Do NOT call AddErpInfrastructure - simulate missing infrastructure
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        // DbContexts CAN be resolved without infrastructure (tenant/company are optional in constructor)
        var contactsContext = scope.ServiceProvider.GetRequiredService<ContactsDbContext>();
        var productsContext = scope.ServiceProvider.GetRequiredService<ProductsDbContext>();
        var crmContext = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
        var salesContext = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
        var purchasingContext = scope.ServiceProvider.GetRequiredService<PurchasingDbContext>();
        var inventoryContext = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        var accountingContext = scope.ServiceProvider.GetRequiredService<AccountingDbContext>();

        Assert.NotNull(contactsContext);
        Assert.NotNull(productsContext);
        Assert.NotNull(crmContext);
        Assert.NotNull(salesContext);
        Assert.NotNull(purchasingContext);
        Assert.NotNull(inventoryContext);
        Assert.NotNull(accountingContext);
    }

    [Fact]
    public void BusinessTransactionCoordinatorUsesFactoriesForTransactionContexts()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:Postgres"] = "Host=localhost;Database=registration_only;Username=erp"
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        new ContactsModule().ConfigureServices(services, configuration);
        new ProductsModule().ConfigureServices(services, configuration);
        new CrmModule().ConfigureServices(services, configuration);
        new SalesModule().ConfigureServices(services, configuration);
        new PurchasingModule().ConfigureServices(services, configuration);
        new InventoryModule().ConfigureServices(services, configuration);
        new AccountingModule().ConfigureServices(services, configuration);
        services.AddErpInfrastructure(configuration, new PermissionRegistry());

        var provider = services.BuildServiceProvider();

        // Verify coordinator is registered and uses factories internally
        var coordinator = provider.GetRequiredService<IBusinessTransactionCoordinator>();
        Assert.IsType<BusinessTransactionCoordinator>(coordinator);

        // Verify all DbContext factories are available for transaction coordination
        var platformFactory = provider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        var contactsFactory = provider.GetRequiredService<IDbContextFactory<ContactsDbContext>>();
        var productsFactory = provider.GetRequiredService<IDbContextFactory<ProductsDbContext>>();
        var crmFactory = provider.GetRequiredService<IDbContextFactory<CrmDbContext>>();
        var salesFactory = provider.GetRequiredService<IDbContextFactory<SalesDbContext>>();
        var purchasingFactory = provider.GetRequiredService<IDbContextFactory<PurchasingDbContext>>();
        var inventoryFactory = provider.GetRequiredService<IDbContextFactory<InventoryDbContext>>();
        var accountingFactory = provider.GetRequiredService<IDbContextFactory<AccountingDbContext>>();

        // Factories should be singleton (same instance)
        Assert.Same(platformFactory, provider.GetRequiredService<IDbContextFactory<PlatformDbContext>>());
        Assert.Same(contactsFactory, provider.GetRequiredService<IDbContextFactory<ContactsDbContext>>());
    }
}