using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Infrastructure;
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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Erp.IntegrationTests;

public sealed class AtomicPurchasingPostgresFixture : IAsyncLifetime
{
    public PostgreSqlContainer Container { get; } = new PostgreSqlBuilder("postgres:17")
        .WithDatabase("erp_test")
        .WithUsername("erp")
        .WithPassword("erp")
        .Build();

    public string ConnectionString => Container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await Container.StartAsync();
        // Run migrations using the module registration pattern
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = ConnectionString
            }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        new ContactsModule().ConfigureServices(services, configuration);
        new ProductsModule().ConfigureServices(services, configuration);
        new SalesModule().ConfigureServices(services, configuration);
        new PurchasingModule().ConfigureServices(services, configuration);
        new InventoryModule().ConfigureServices(services, configuration);
        new AccountingModule().ConfigureServices(services, configuration);
        new CrmModule().ConfigureServices(services, configuration);
        new HcmModule().ConfigureServices(services, configuration);
        new ProjectsModule().ConfigureServices(services, configuration);
        services.AddErpInfrastructure(configuration, new PermissionRegistry());

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var platform = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        await platform.Database.MigrateAsync();
        var contacts = scope.ServiceProvider.GetRequiredService<ContactsDbContext>();
        await contacts.Database.MigrateAsync();
        var products = scope.ServiceProvider.GetRequiredService<ProductsDbContext>();
        await products.Database.MigrateAsync();
        var purchasing = scope.ServiceProvider.GetRequiredService<PurchasingDbContext>();
        await purchasing.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await Container.DisposeAsync();
}