using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Infrastructure;
using Erp.Infrastructure.Persistence;
using Erp.ModuleSystem;
using Erp.Modules.Contacts;
using Erp.Modules.Products;
using Erp.Modules.Sales;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Erp.IntegrationTests;

public sealed class AtomicSalesPostgresFixture : IAsyncLifetime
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
    }

    public async Task DisposeAsync() => await Container.DisposeAsync();
}