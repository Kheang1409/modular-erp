using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Abstractions.Jobs;
using Erp.Infrastructure;
using Erp.Infrastructure.Events;
using Erp.Infrastructure.Jobs;
using Erp.Infrastructure.Persistence;
using Erp.ModuleSystem;
using Erp.Modules.Accounting;
using Erp.Modules.Contacts;
using Erp.Modules.Inventory;
using Erp.Modules.Manufacturing;
using Erp.Modules.Products;
using Erp.Modules.Purchasing;
using Erp.Modules.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Erp.IntegrationTests;

public sealed class AtomicInventoryPostgresFixture : IAsyncLifetime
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

        // Ensure pg_trgm extension is created for GIN trigram indexes
        using (var conn = new Npgsql.NpgsqlConnection(Container.GetConnectionString()))
        {
            await conn.OpenAsync();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "CREATE EXTENSION IF NOT EXISTS pg_trgm;";
                await cmd.ExecuteNonQueryAsync();
            }
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = ConnectionString
            }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRouting(); // Required for AddAuthorizationBuilder in AddErpInfrastructure

        new ContactsModule().ConfigureServices(services, configuration);
        new ProductsModule().ConfigureServices(services, configuration);
        new SalesModule().ConfigureServices(services, configuration);
        new PurchasingModule().ConfigureServices(services, configuration);
        new InventoryModule().ConfigureServices(services, configuration);
        new ManufacturingModule().ConfigureServices(services, configuration);
        new AccountingModule().ConfigureServices(services, configuration);

        // Register IIntegrationEventRegistry and populate with events from modules that implement it
        var eventRegistry = new IntegrationEventRegistry();
        // Contacts and Products don't implement ConfigureIntegrationEvents - only Accounting, Inventory, Purchasing, Sales do
        new SalesModule().ConfigureIntegrationEvents(eventRegistry);
        new PurchasingModule().ConfigureIntegrationEvents(eventRegistry);
        new InventoryModule().ConfigureIntegrationEvents(eventRegistry);
        new AccountingModule().ConfigureIntegrationEvents(eventRegistry);
        services.AddSingleton<IIntegrationEventRegistry>(eventRegistry);

        // Register IBackgroundJobRegistry for background job services
        services.AddSingleton<IBackgroundJobRegistry, BackgroundJobRegistry>();

        services.AddErpInfrastructure(configuration, new PermissionRegistry());

        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var platform = scope.ServiceProvider.GetRequiredService<PlatformDbContext>();
        await platform.Database.MigrateAsync();
        var contacts = scope.ServiceProvider.GetRequiredService<ContactsDbContext>();
        await contacts.Database.MigrateAsync();
        var products = scope.ServiceProvider.GetRequiredService<ProductsDbContext>();
        await products.Database.MigrateAsync();
        var sales = scope.ServiceProvider.GetRequiredService<SalesDbContext>();
        await sales.Database.MigrateAsync();
        var purchasing = scope.ServiceProvider.GetRequiredService<PurchasingDbContext>();
        await purchasing.Database.MigrateAsync();
        var inventory = scope.ServiceProvider.GetRequiredService<InventoryDbContext>();
        await inventory.Database.MigrateAsync();
        var manufacturing = scope.ServiceProvider.GetRequiredService<ManufacturingDbContext>();
        await manufacturing.Database.MigrateAsync();
    }

    public async Task DisposeAsync() => await Container.DisposeAsync();
}