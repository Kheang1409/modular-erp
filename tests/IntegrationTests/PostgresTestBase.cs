using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Abstractions.Modules;
using Erp.Infrastructure;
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
using Erp.Modules.Reporting;
using Erp.Modules.Sales;
using Erp.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;
using Xunit;

#pragma warning disable CA1822

namespace Erp.IntegrationTests;

/// <summary>
/// Base class for PostgreSQL integration tests that provides a fully configured DI container.
/// </summary>
public abstract class PostgresTestBase : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container;
    private IServiceProvider? _serviceProvider;
    private AsyncServiceScope? _scope;

    protected PostgresTestBase()
    {
        _container = new PostgreSqlBuilder("postgres:17")
            .WithDatabase("erp_test")
            .WithUsername("erp")
            .WithPassword("erp")
            .Build();
    }

    public string ConnectionString => _container.GetConnectionString();

    public virtual async Task InitializeAsync()
    {
        await _container.StartAsync();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = ConnectionString
            }).Build();

        var services = new ServiceCollection();
        services.AddLogging();

        // Configure all modules
        new ContactsModule().ConfigureServices(services, configuration);
        new ProductsModule().ConfigureServices(services, configuration);
        new AccountingModule().ConfigureServices(services, configuration);
        new CrmModule().ConfigureServices(services, configuration);
        new SalesModule().ConfigureServices(services, configuration);
        new PurchasingModule().ConfigureServices(services, configuration);
        new InventoryModule().ConfigureServices(services, configuration);
        new HcmModule().ConfigureServices(services, configuration);
        new ManufacturingModule().ConfigureServices(services, configuration);
        new ProjectsModule().ConfigureServices(services, configuration);
        new ReportingModule().ConfigureServices(services, configuration);

        services.AddErpInfrastructure(configuration, new PermissionRegistry());

        // Replace pooled DbContext registrations with scoped equivalents
        // to avoid tenant context capture issues in pooled contexts
        ReplacePooledDbContextsWithScoped(services, configuration);

        _serviceProvider = services.BuildServiceProvider();
        _scope = _serviceProvider.CreateAsyncScope();

        // Run migrations for all DbContexts using factories to avoid pooling issues with tenant context
        await using var scope = _serviceProvider.CreateAsyncScope();
        var platformFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PlatformDbContext>>();
        await using (var platform = await platformFactory.CreateDbContextAsync()) await platform.Database.MigrateAsync();

        var contactsFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ContactsDbContext>>();
        await using (var contacts = await contactsFactory.CreateDbContextAsync()) await contacts.Database.MigrateAsync();

        var productsFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ProductsDbContext>>();
        await using (var products = await productsFactory.CreateDbContextAsync()) await products.Database.MigrateAsync();

        var accountingFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AccountingDbContext>>();
        await using (var accounting = await accountingFactory.CreateDbContextAsync()) await accounting.Database.MigrateAsync();

        var crmFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<CrmDbContext>>();
        await using (var crm = await crmFactory.CreateDbContextAsync()) await crm.Database.MigrateAsync();

        var salesFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<SalesDbContext>>();
        await using (var sales = await salesFactory.CreateDbContextAsync()) await sales.Database.MigrateAsync();

        var purchasingFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<PurchasingDbContext>>();
        await using (var purchasing = await purchasingFactory.CreateDbContextAsync()) await purchasing.Database.MigrateAsync();

        var inventoryFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<InventoryDbContext>>();
        await using (var inventory = await inventoryFactory.CreateDbContextAsync()) await inventory.Database.MigrateAsync();

        var hcmFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<HcmDbContext>>();
        await using (var hcm = await hcmFactory.CreateDbContextAsync()) await hcm.Database.MigrateAsync();

        var manufacturingFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ManufacturingDbContext>>();
        await using (var manufacturing = await manufacturingFactory.CreateDbContextAsync()) await manufacturing.Database.MigrateAsync();

        var projectsFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<ProjectsDbContext>>();
        await using (var projects = await projectsFactory.CreateDbContextAsync()) await projects.Database.MigrateAsync();
    }

    /// <summary>
    /// Replaces pooled DbContext registrations with scoped equivalents
    /// to avoid tenant context capture issues in pooled contexts.
    /// </summary>
    private static void ReplacePooledDbContextsWithScoped(ServiceCollection services, IConfiguration configuration)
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
            // Remove pooled DbContext registration (DbContextOptions with pooled implementation)
            var pooledOptionsDescriptor = services.FirstOrDefault(d =>
                d.ServiceType == typeof(DbContextOptions<>).MakeGenericType(dbContextType) &&
                (d.ImplementationType?.Name.Contains("Pooled", StringComparison.Ordinal) == true ||
                 d.Lifetime == ServiceLifetime.Singleton));
            if (pooledOptionsDescriptor != null) services.Remove(pooledOptionsDescriptor);

            // Remove pooled factory registration
            var pooledFactoryDescriptor = services.FirstOrDefault(d =>
                d.ServiceType == typeof(IDbContextFactory<>).MakeGenericType(dbContextType) &&
                (d.ImplementationType?.Name.Contains("Pooled", StringComparison.Ordinal) == true ||
                 d.Lifetime == ServiceLifetime.Singleton));
            if (pooledFactoryDescriptor != null) services.Remove(pooledFactoryDescriptor);
        }

        var connectionString = configuration.GetConnectionString("Postgres");
        if (!string.IsNullOrEmpty(connectionString))
        {
            // PlatformDbContext - inject ITenantContext
            services.AddScoped<PlatformDbContext>(sp =>
            {
                var options = new DbContextOptionsBuilder<PlatformDbContext>()
                    .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "platform"))
                    .EnableSensitiveDataLogging(false)
                    .Options;
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                return new PlatformDbContext(options, tenantContext);
            });
            services.AddScoped<IDbContextFactory<PlatformDbContext>>(sp =>
                new DbContextFactoryAdapter<PlatformDbContext>(sp));

            // ContactsDbContext - inject ITenantContext and ICompanyContext
            services.AddScoped<ContactsDbContext>(sp =>
            {
                var options = new DbContextOptionsBuilder<ContactsDbContext>()
                    .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "contacts"))
                    .EnableSensitiveDataLogging(false)
                    .Options;
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                var companyContext = sp.GetRequiredService<ICompanyContext>();
                return new ContactsDbContext(options, tenantContext, companyContext);
            });
            services.AddScoped<IDbContextFactory<ContactsDbContext>>(sp =>
                new DbContextFactoryAdapter<ContactsDbContext>(sp));

            // ProductsDbContext - inject ITenantContext and ICompanyContext
            services.AddScoped<ProductsDbContext>(sp =>
            {
                var options = new DbContextOptionsBuilder<ProductsDbContext>()
                    .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "products"))
                    .EnableSensitiveDataLogging(false)
                    .Options;
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                var companyContext = sp.GetRequiredService<ICompanyContext>();
                return new ProductsDbContext(options, tenantContext, companyContext);
            });
            services.AddScoped<IDbContextFactory<ProductsDbContext>>(sp =>
                new DbContextFactoryAdapter<ProductsDbContext>(sp));

            // AccountingDbContext - inject ITenantContext and ICompanyContext
            services.AddScoped<AccountingDbContext>(sp =>
            {
                var options = new DbContextOptionsBuilder<AccountingDbContext>()
                    .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "accounting"))
                    .EnableSensitiveDataLogging(false)
                    .Options;
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                var companyContext = sp.GetRequiredService<ICompanyContext>();
                return new AccountingDbContext(options, tenantContext, companyContext);
            });
            services.AddScoped<IDbContextFactory<AccountingDbContext>>(sp =>
                new DbContextFactoryAdapter<AccountingDbContext>(sp));

            // CrmDbContext - inject ITenantContext and ICompanyContext
            services.AddScoped<CrmDbContext>(sp =>
            {
                var options = new DbContextOptionsBuilder<CrmDbContext>()
                    .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "crm"))
                    .EnableSensitiveDataLogging(false)
                    .Options;
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                var companyContext = sp.GetRequiredService<ICompanyContext>();
                return new CrmDbContext(options, tenantContext, companyContext);
            });
            services.AddScoped<IDbContextFactory<CrmDbContext>>(sp =>
                new DbContextFactoryAdapter<CrmDbContext>(sp));

            // SalesDbContext - inject ITenantContext and ICompanyContext
            services.AddScoped<SalesDbContext>(sp =>
            {
                var options = new DbContextOptionsBuilder<SalesDbContext>()
                    .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "sales"))
                    .EnableSensitiveDataLogging(false)
                    .Options;
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                var companyContext = sp.GetRequiredService<ICompanyContext>();
                return new SalesDbContext(options, tenantContext, companyContext);
            });
            services.AddScoped<IDbContextFactory<SalesDbContext>>(sp =>
                new DbContextFactoryAdapter<SalesDbContext>(sp));

            // PurchasingDbContext - inject ITenantContext and ICompanyContext
            services.AddScoped<PurchasingDbContext>(sp =>
            {
                var options = new DbContextOptionsBuilder<PurchasingDbContext>()
                    .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "purchasing"))
                    .EnableSensitiveDataLogging(false)
                    .Options;
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                var companyContext = sp.GetRequiredService<ICompanyContext>();
                return new PurchasingDbContext(options, tenantContext, companyContext);
            });
            services.AddScoped<IDbContextFactory<PurchasingDbContext>>(sp =>
                new DbContextFactoryAdapter<PurchasingDbContext>(sp));

            // InventoryDbContext - inject ITenantContext and ICompanyContext
            services.AddScoped<InventoryDbContext>(sp =>
            {
                var options = new DbContextOptionsBuilder<InventoryDbContext>()
                    .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "inventory"))
                    .EnableSensitiveDataLogging(false)
                    .Options;
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                var companyContext = sp.GetRequiredService<ICompanyContext>();
                return new InventoryDbContext(options, tenantContext, companyContext);
            });
            services.AddScoped<IDbContextFactory<InventoryDbContext>>(sp =>
                new DbContextFactoryAdapter<InventoryDbContext>(sp));

            // HcmDbContext - inject ITenantContext and ICompanyContext
            services.AddScoped<HcmDbContext>(sp =>
            {
                var options = new DbContextOptionsBuilder<HcmDbContext>()
                    .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "hcm"))
                    .EnableSensitiveDataLogging(false)
                    .Options;
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                var companyContext = sp.GetRequiredService<ICompanyContext>();
                return new HcmDbContext(options, tenantContext, companyContext);
            });
            services.AddScoped<IDbContextFactory<HcmDbContext>>(sp =>
                new DbContextFactoryAdapter<HcmDbContext>(sp));

            // ManufacturingDbContext - inject ITenantContext and ICompanyContext
            services.AddScoped<ManufacturingDbContext>(sp =>
            {
                var options = new DbContextOptionsBuilder<ManufacturingDbContext>()
                    .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "manufacturing"))
                    .EnableSensitiveDataLogging(false)
                    .Options;
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                var companyContext = sp.GetRequiredService<ICompanyContext>();
                return new ManufacturingDbContext(options, tenantContext, companyContext);
            });
            services.AddScoped<IDbContextFactory<ManufacturingDbContext>>(sp =>
                new DbContextFactoryAdapter<ManufacturingDbContext>(sp));

            // ProjectsDbContext - inject ITenantContext and ICompanyContext
            services.AddScoped<ProjectsDbContext>(sp =>
            {
                var options = new DbContextOptionsBuilder<ProjectsDbContext>()
                    .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "projects"))
                    .EnableSensitiveDataLogging(false)
                    .Options;
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                var companyContext = sp.GetRequiredService<ICompanyContext>();
                return new ProjectsDbContext(options, tenantContext, companyContext);
            });
            services.AddScoped<IDbContextFactory<ProjectsDbContext>>(sp =>
                new DbContextFactoryAdapter<ProjectsDbContext>(sp));
        }
    }

    /// <summary>
    /// Adapter to make a scoped DbContext work with IDbContextFactory.
    /// </summary>
    private sealed class DbContextFactoryAdapter<TContext>(IServiceProvider serviceProvider) : IDbContextFactory<TContext>
        where TContext : DbContext
    {
        public TContext CreateDbContext() => serviceProvider.GetRequiredService<TContext>();
        public async ValueTask<TContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            var context = serviceProvider.GetRequiredService<TContext>();
            await Task.CompletedTask;
            return context;
        }
    }

    public virtual async Task DisposeAsync()
    {
        _scope?.Dispose();
        if (_serviceProvider is IDisposable disposable)
        {
            disposable.Dispose();
        }
        await _container.DisposeAsync();
    }

    /// <summary>
    /// Creates a new service scope for test isolation.
    /// </summary>
    protected IServiceScope CreateScope() => _serviceProvider!.CreateScope();

    /// <summary>
    /// Gets a required service from a new scope.
    /// </summary>
    protected T GetRequiredService<T>() where T : notnull => _serviceProvider!.GetRequiredService<T>();

    /// <summary>
    /// Gets a required service from a specific scope.
    /// </summary>
    protected T GetRequiredService<T>(IServiceScope scope) where T : notnull => scope.ServiceProvider.GetRequiredService<T>();

    /// <summary>
    /// Creates a new tenant and company context for testing.
    /// </summary>
    protected (TenantId TenantId, CompanyId CompanyId) CreateTestIdentities()
    {
        return (TenantId.New(), CompanyId.New());
    }

    /// <summary>
    /// Creates a scoped tenant context.
    /// </summary>
    protected ITenantContext CreateTenantContext(TenantId tenantId) => new TestTenantContext(tenantId);

    /// <summary>
    /// Creates a scoped company context.
    /// </summary>
    protected ICompanyContext CreateCompanyContext(CompanyId companyId) => new TestCompanyContext(companyId);

    private sealed class TestTenantContext(TenantId id) : ITenantContext
    {
        public TenantId? TenantId { get; } = id;
    }

    private sealed class TestCompanyContext(CompanyId id) : ICompanyContext
    {
        public CompanyId? CompanyId { get; } = id;
    }
}