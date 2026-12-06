using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Abstractions.Modules;
using Erp.Abstractions.Persistence;
using Erp.Infrastructure;
using Erp.Infrastructure.Auditing;
using Erp.Infrastructure.Currencies;
using Erp.Infrastructure.Events;
using Erp.Infrastructure.Files;
using Erp.Infrastructure.Jobs;
using Erp.Infrastructure.Persistence;
using Erp.Infrastructure.Security;
using Erp.ModuleSystem;
using Erp.Modules.Accounting;
using Erp.Modules.Contacts;
using Erp.Modules.Crm;
using Erp.Modules.Hcm;
using Erp.Modules.Inventory;
using Erp.Modules.Manufacturing;
using Erp.Modules.Products;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Erp.Modules.Projects;
using Erp.Modules.Purchasing;
using Erp.Modules.Reporting;
using Erp.Modules.Sales;
using Erp.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;
using System.Data;
using System.Data.Common;
using System.Transactions;
using Testcontainers.PostgreSql;

#pragma warning disable CA1822

namespace Erp.IntegrationTests;

/// <summary>
/// Fixture for standalone integration tests that need a fully configured DI container.
/// Provides a PostgreSQL container and creates isolated service providers per test scope
/// with proper tenant/company context, using production DbContext pooling patterns.
/// </summary>
public sealed class StandaloneTestFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container;
    private IServiceProvider? _migrationProvider;
    private IServiceProvider? _sharedProvider;

    public StandaloneTestFixture()
    {
        _container = new PostgreSqlBuilder("postgres:17")
            .WithDatabase("erp_test")
            .WithUsername("erp")
            .WithPassword("erp")
            .Build();
    }

    public PostgreSqlContainer Container => _container;
    public string ConnectionString => _container.GetConnectionString();
    public IServiceProvider SharedServiceProvider => _sharedProvider ?? throw new InvalidOperationException("Fixture not initialized.");

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        // Ensure pg_trgm extension is created for GIN trigram indexes
        using (var conn = new NpgsqlConnection(_container.GetConnectionString()))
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

        // Create a temporary service provider for migrations
        var migrationServices = new ServiceCollection();
        migrationServices.AddLogging();

        // Configure all modules with production pooling
        new ContactsModule().ConfigureServices(migrationServices, configuration);
        new ProductsModule().ConfigureServices(migrationServices, configuration);
        new AccountingModule().ConfigureServices(migrationServices, configuration);
        new CrmModule().ConfigureServices(migrationServices, configuration);
        new SalesModule().ConfigureServices(migrationServices, configuration);
        new PurchasingModule().ConfigureServices(migrationServices, configuration);
        new InventoryModule().ConfigureServices(migrationServices, configuration);
        new HcmModule().ConfigureServices(migrationServices, configuration);
        new ManufacturingModule().ConfigureServices(migrationServices, configuration);
        new ProjectsModule().ConfigureServices(migrationServices, configuration);
        new ReportingModule().ConfigureServices(migrationServices, configuration);

        migrationServices.AddErpInfrastructure(configuration, new PermissionRegistry());

        _migrationProvider = migrationServices.BuildServiceProvider();

        // Also create a shared service provider for backward compatibility
        // Use scoped DbContexts (not pooled) so that scoped ITenantContext/ICompanyContext work correctly
        var sharedServices = new ServiceCollection();
        sharedServices.AddLogging();
        sharedServices.AddRouting(); // Required for AddAuthorizationBuilder in AddErpInfrastructure
        new ContactsModule().ConfigureServices(sharedServices, configuration);
        new ProductsModule().ConfigureServices(sharedServices, configuration);
        new AccountingModule().ConfigureServices(sharedServices, configuration);
        new CrmModule().ConfigureServices(sharedServices, configuration);
        new SalesModule().ConfigureServices(sharedServices, configuration);
        new PurchasingModule().ConfigureServices(sharedServices, configuration);
        new InventoryModule().ConfigureServices(sharedServices, configuration);
        new HcmModule().ConfigureServices(sharedServices, configuration);
        new ManufacturingModule().ConfigureServices(sharedServices, configuration);
        new ProjectsModule().ConfigureServices(sharedServices, configuration);
        new ReportingModule().ConfigureServices(sharedServices, configuration);
        sharedServices.AddErpInfrastructure(configuration, new PermissionRegistry());

        // Replace pooled DbContext registrations with scoped equivalents
        // This ensures scoped ITenantContext/ICompanyContext are properly resolved per scope
        ReplacePooledDbContextsWithConnectionString(sharedServices, ConnectionString);

        _sharedProvider = sharedServices.BuildServiceProvider();

        // Run migrations for all DbContexts
        await using var scope = _migrationProvider.CreateAsyncScope();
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

    public async Task DisposeAsync()
    {
        if (_migrationProvider is IDisposable disposable)
        {
            disposable.Dispose();
        }
        await _container.DisposeAsync();
    }

    /// <summary>
    /// Creates a new test session with a shared database connection.
    /// All scopes created from this session will share the same physical connection,
    /// enabling BusinessTransactionCoordinator to work correctly across scopes.
    /// </summary>
    public async Task<TestSession> CreateTestSession(CancellationToken cancellationToken = default)
    {
        var connectionString = ConnectionString + ";Pooling=false";
        var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        // Ensure pg_trgm extension exists
        await using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = "CREATE EXTENSION IF NOT EXISTS pg_trgm";
            await cmd.ExecuteNonQueryAsync(cancellationToken);
        }

        return new TestSession(this, connection);
    }

    /// <summary>
    /// Creates a new isolated service scope for test isolation with the specified tenant and company.
    /// Each scope gets its own service provider but shares the connection from the test session.
    /// </summary>
    public TestScope CreateIsolatedScope(TestSession session, TenantId? tenantId = null, CompanyId? companyId = null, Action<IServiceCollection>? configureServices = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = ConnectionString
            }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRouting(); // Required for AddAuthorizationBuilder in AddErpInfrastructure

        // Configure all modules with production pooling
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

        // Register IIntegrationEventRegistry and populate with events from modules that implement it
        var eventRegistry = new IntegrationEventRegistry();
        new AccountingModule().ConfigureIntegrationEvents(eventRegistry);
        new InventoryModule().ConfigureIntegrationEvents(eventRegistry);
        new PurchasingModule().ConfigureIntegrationEvents(eventRegistry);
        new SalesModule().ConfigureIntegrationEvents(eventRegistry);
        services.AddSingleton<IIntegrationEventRegistry>(eventRegistry);

        services.AddErpInfrastructure(configuration, new PermissionRegistry());

        // Allow additional service configuration (e.g., registering test-specific implementations)
        configureServices?.Invoke(services);

        // Replace pooled DbContext registrations with scoped equivalents that inject tenant/company context
        // and use the session's shared connection
        var effectiveTenantId = tenantId ?? TenantId.New();
        var effectiveCompanyId = companyId ?? CompanyId.New();

        services.AddSingleton<DbConnection>(session.Connection);
        services.AddScoped<ITenantContext>(_ => new TestTenantContext(effectiveTenantId));
        services.AddScoped<ICompanyContext>(_ => new TestCompanyContext(effectiveCompanyId));

        ReplacePooledDbContextsWithSharedConnection(services, session.Connection);

        // Register a test-specific BusinessTransactionCoordinator that uses the shared connection
        // and does NOT dispose it (unlike the production coordinator)
        // Inject the scoped PlatformDbContext via DI so it comes from the same scope as the services
        services.AddScoped<IBusinessTransactionCoordinator>(sp =>
            new TestBusinessTransactionCoordinator(
                session.Connection,
                sp.GetRequiredService<PlatformDbContext>()));

        // Build provider
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        return new TestScope(provider, session.Connection, effectiveTenantId, effectiveCompanyId);
    }

    /// <summary>
    /// Creates a system scope without tenant/company context injection.
    /// This allows testing database-level constraints (foreign keys, etc.) that would otherwise
    /// be caught by the application-level tenant validation.
    /// </summary>
    public TestScope CreateSystemScope(TestSession session, Action<IServiceCollection>? configureServices = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = ConnectionString
            }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRouting(); // Required for AddAuthorizationBuilder in AddErpInfrastructure

        // Configure all modules with production pooling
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

        // Register IIntegrationEventRegistry and populate with events from modules that implement it
        var eventRegistry = new IntegrationEventRegistry();
        new AccountingModule().ConfigureIntegrationEvents(eventRegistry);
        new InventoryModule().ConfigureIntegrationEvents(eventRegistry);
        new PurchasingModule().ConfigureIntegrationEvents(eventRegistry);
        new SalesModule().ConfigureIntegrationEvents(eventRegistry);
        services.AddSingleton<IIntegrationEventRegistry>(eventRegistry);

        services.AddErpInfrastructure(configuration, new PermissionRegistry());

        // Allow additional service configuration
        configureServices?.Invoke(services);

        // Replace pooled DbContext registrations with scoped equivalents that use the session's shared connection
        // but DO NOT inject tenant/company context (for system-level operations)
        services.AddSingleton<DbConnection>(session.Connection);
        // Note: No ITenantContext/ICompanyContext registration - DbContexts will receive null context

        ReplacePooledDbContextsWithSharedConnectionForSystem(services, session.Connection);

        // Register a test-specific BusinessTransactionCoordinator
        services.AddScoped<IBusinessTransactionCoordinator>(sp =>
            new TestBusinessTransactionCoordinator(
                session.Connection,
                sp.GetRequiredService<PlatformDbContext>()));

        // Build provider
        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });

        return new TestScope(provider, session.Connection, TenantId.New(), CompanyId.New());
    }

    /// <summary>
    /// Replaces pooled DbContext registrations with scoped equivalents that use a shared connection
    /// but do NOT inject tenant/company context (for system-level operations).
    /// </summary>
    private static void ReplacePooledDbContextsWithSharedConnectionForSystem(ServiceCollection services, DbConnection sharedConnection)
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
                        bool isPlatform = dbContextType == typeof(PlatformDbContext);
                        if (genericDefName == "DbContextOptions`1" ||
                            genericDefName == "IScopedDbContextLease`1" ||
                            genericDefName == "IDbContextFactory`1" ||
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

        // Register DbContexts with shared connection but NO tenant/company context injection
        RegisterPlatformDbContextWithSharedConnectionForSystem(services, sharedConnection);
        RegisterDbContextWithSharedConnectionForSystem<ContactsDbContext>(services, sharedConnection, "contacts");
        RegisterDbContextWithSharedConnectionForSystem<ProductsDbContext>(services, sharedConnection, "products");
        RegisterDbContextWithSharedConnectionForSystem<AccountingDbContext>(services, sharedConnection, "accounting");
        RegisterDbContextWithSharedConnectionForSystem<CrmDbContext>(services, sharedConnection, "crm");
        RegisterDbContextWithSharedConnectionForSystem<SalesDbContext>(services, sharedConnection, "sales");
        RegisterDbContextWithSharedConnectionForSystem<PurchasingDbContext>(services, sharedConnection, "purchasing");
        RegisterDbContextWithSharedConnectionForSystem<InventoryDbContext>(services, sharedConnection, "inventory");
        RegisterDbContextWithSharedConnectionForSystem<HcmDbContext>(services, sharedConnection, "hcm");
        RegisterDbContextWithSharedConnectionForSystem<ManufacturingDbContext>(services, sharedConnection, "manufacturing");
        RegisterDbContextWithSharedConnectionForSystem<ProjectsDbContext>(services, sharedConnection, "projects");
    }

    private static void RegisterPlatformDbContextWithSharedConnectionForSystem(ServiceCollection services, DbConnection sharedConnection)
    {
        // Register DbContextOptions as scoped so tests can add interceptors via configureServices
        services.AddScoped<DbContextOptions<PlatformDbContext>>(sp =>
        {
            var builder = new DbContextOptionsBuilder<PlatformDbContext>()
                .UseNpgsql(sharedConnection, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "platform"))
                .EnableSensitiveDataLogging(false);

            // Allow tests to register additional interceptors
            var saveChangesInterceptors = sp.GetServices<ISaveChangesInterceptor>();
            var commandInterceptors = sp.GetServices<DbCommandInterceptor>();
            var allInterceptors = saveChangesInterceptors.Cast<IInterceptor>().Concat(commandInterceptors.Cast<IInterceptor>());
            foreach (var interceptor in allInterceptors)
            {
                builder.AddInterceptors(interceptor);
            }

            return builder.Options;
        });

        // Register scoped PlatformDbContext WITHOUT tenant context injection
        services.AddScoped<PlatformDbContext>(sp =>
        {
            var options = sp.GetRequiredService<DbContextOptions<PlatformDbContext>>();
            return (PlatformDbContext)Activator.CreateInstance(typeof(PlatformDbContext), options, (ITenantContext?)null)!;
        });

        // Register factory adapter
        services.AddScoped<IDbContextFactory<PlatformDbContext>, SharedConnectionDbContextFactoryAdapter<PlatformDbContext>>();
    }

    private static void RegisterDbContextWithSharedConnectionForSystem<TContext>(
        ServiceCollection services,
        DbConnection sharedConnection,
        string schema) where TContext : DbContext
    {
        // Register DbContextOptions using shared connection
        services.AddScoped<DbContextOptions<TContext>>(sp =>
        {
            var options = new DbContextOptionsBuilder<TContext>()
                .UseNpgsql(sharedConnection, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", schema))
                .EnableSensitiveDataLogging(false)
                .Options;
            return options;
        });

        // Register DbContext WITHOUT tenant/company context injection
        services.AddScoped<TContext>(sp =>
        {
            var options = sp.GetRequiredService<DbContextOptions<TContext>>();
            return (TContext)Activator.CreateInstance(typeof(TContext), options)!;
        });

        // Register IDbContextFactory
        services.AddScoped<IDbContextFactory<TContext>, SharedConnectionDbContextFactoryAdapter<TContext>>();
    }

    /// <summary>
    /// Represents a test session with a shared database connection.
    /// All scopes created within this session share the same physical connection.
    /// </summary>
    public sealed class TestSession : IDisposable, IAsyncDisposable
    {
        private readonly StandaloneTestFixture _fixture;
        private bool _disposed;

        internal TestSession(StandaloneTestFixture fixture, DbConnection connection)
        {
            _fixture = fixture;
            Connection = connection;
        }

        public DbConnection Connection { get; }

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                Connection.Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                await Connection.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Test-specific BusinessTransactionCoordinator that uses a pre-existing shared connection
    /// and does NOT dispose it when the transaction completes. This allows multiple transactions
    /// to reuse the same connection within a test session.
    /// </summary>
    private sealed class TestBusinessTransactionCoordinator(
        DbConnection sharedConnection,
        PlatformDbContext scopedPlatformDbContext) : IBusinessTransactionCoordinator
    {
        private readonly HashSet<ITransactionParticipant> _participants = new(ReferenceEqualityComparer.Instance);
        private readonly List<TestBusinessTransactionScope> _scopes = [];
        private DbTransaction? _transaction;
        private readonly PlatformDbContext _platformContext = scopedPlatformDbContext;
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
                _transaction = await sharedConnection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, cancellationToken);

                // Use the scoped PlatformDbContext (from DI) for the platform context.
                // This ensures AuditLogService and other services using PlatformDbContext share the same instance.
                // Enlist the platform context in the transaction
                var platformContextHash = _platformContext.GetHashCode();
                var platformConnectionHash = _platformContext.Database.GetDbConnection().GetHashCode();
                var msg1 = $"[TBC] Enlisting PlatformDbContext #{platformContextHash} (conn #{platformConnectionHash}) in transaction";
                System.IO.File.AppendAllText(@"D:\Personal\My Achievement\Self\modular-erp\test_log.txt", msg1 + Environment.NewLine);
                await _platformContext.Database.UseTransactionAsync(_transaction, cancellationToken);
                var txHash = _platformContext.Database.CurrentTransaction?.TransactionId;
                var msg2 = $"[TBC] PlatformDbContext #{platformContextHash} enlisted. CurrentTransaction: {txHash}";
                System.IO.File.AppendAllText(@"D:\Personal\My Achievement\Self\modular-erp\test_log.txt", msg2 + Environment.NewLine);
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
                // Handle case where participant might be disposed (e.g., after a failed transaction retry)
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
                // For root transaction with PlatformDbContext participant, it's already enlisted as _platformContext.
                // For other cases, enlist the passed participant directly.
                ITransactionParticipant enlistedParticipant;
                if (isRoot && participant is PlatformDbContext)
                {
                    // Participant is PlatformDbContext - already enlisted as _platformContext
                    enlistedParticipant = _platformContext;
                }
                else
                {
                    // Enlist the passed participant (service's scoped DbContext) directly
                    var participantHash = participant.GetHashCode();
                    var participantDbContext = participant as DbContext;
                    var participantConnHash = participantDbContext?.Database.GetDbConnection().GetHashCode() ?? 0;
                    var msg1 = $"[TBC] Enlisting participant {participant.GetType().Name} #{participantHash} (conn #{participantConnHash}) in transaction";
                    System.IO.File.AppendAllText(@"D:\Personal\My Achievement\Self\modular-erp\test_log.txt", msg1 + Environment.NewLine);
                    await participant.EnlistAsync(_transaction!, cancellationToken);
                    var txHash = participantDbContext?.Database.CurrentTransaction?.TransactionId;
                    var msg2 = $"[TBC] Participant {participant.GetType().Name} #{participantHash} enlisted. CurrentTransaction: {txHash}";
                    System.IO.File.AppendAllText(@"D:\Personal\My Achievement\Self\modular-erp\test_log.txt", msg2 + Environment.NewLine);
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

        private async Task FinishAsync(bool rollback)
        {
            var transaction = _transaction;
            var participants = _participants.ToArray();
            _participants.Clear();
            var errors = new List<Exception>();

            var connStateBefore = sharedConnection.State;
            var txId = transaction?.GetHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null";
            System.Console.WriteLine($"[TBC] FinishAsync start: rollback={rollback}, transaction hash={txId}, connection state={connStateBefore}");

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

            var connStateAfter = sharedConnection.State;
            System.Console.WriteLine($"[TBC] FinishAsync end: connection state={connStateAfter}");

            // IMPORTANT: Do NOT dispose the scoped PlatformDbContext - it's owned by the DI scope
            // Do NOT dispose the shared connection - it's owned by the TestSession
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
                        // Match DbContextOptions<T>, IScopedDbContextLease<T>, IDbContextFactory<T>, and the DbContext itself
                        // Keep IDbContextPool<T> for PlatformDbContext to satisfy the pool's requirements.
                        bool isPlatform = dbContextType == typeof(PlatformDbContext);
                        if (genericDefName == "DbContextOptions`1" ||
                            genericDefName == "IScopedDbContextLease`1" ||
                            genericDefName == "IDbContextFactory`1" ||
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

            // Allow tests to register additional interceptors (both SaveChanges and Command interceptors)
            var saveChangesInterceptors = sp.GetServices<ISaveChangesInterceptor>();
            var commandInterceptors = sp.GetServices<DbCommandInterceptor>();
            var allInterceptors = saveChangesInterceptors.Cast<IInterceptor>().Concat(commandInterceptors.Cast<IInterceptor>());
            System.Console.WriteLine($"[DbContextOptions Factory] Found {allInterceptors.Count()} interceptors");
            foreach (var interceptor in allInterceptors)
            {
                System.Console.WriteLine($"[DbContextOptions Factory] Adding interceptor: {interceptor.GetType().Name}");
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

        // Register factory adapter that returns the scoped DbContext (using shared connection).
        services.AddScoped<IDbContextFactory<PlatformDbContext>, SharedConnectionDbContextFactoryAdapter<PlatformDbContext>>();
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
            var options = new DbContextOptionsBuilder<TContext>()
                .UseNpgsql(sharedConnection, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", schema))
                .EnableSensitiveDataLogging(false)
                .Options;
            return options;
        });

        // Register DbContext with tenant/company context injection
        if (isPlatformContext)
        {
            services.AddScoped<TContext>(sp =>
            {
                var options = sp.GetRequiredService<DbContextOptions<TContext>>();
                var tenantContext = sp.GetRequiredService<ITenantContext>();
                System.Console.WriteLine($"[ScopedDbContext] Creating {typeof(TContext).Name}: TenantId={tenantContext.TenantId?.Value}");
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
                System.Console.WriteLine($"[ScopedDbContext] Creating {typeof(TContext).Name}: TenantId={tenantContext.TenantId?.Value}, CompanyId={companyContext.CompanyId?.Value}");
                return (TContext)Activator.CreateInstance(typeof(TContext), options, tenantContext, companyContext)!;
            });
        }

        // Register IDbContextFactory that creates DbContexts using the shared connection
        services.AddScoped<IDbContextFactory<TContext>, SharedConnectionDbContextFactoryAdapter<TContext>>();
    }

    /// <summary>
    /// Replaces pooled DbContext registrations (AddDbContextPool) with scoped equivalents that use a connection string
    /// (not a shared connection). This enables scoped ITenantContext/ICompanyContext to work correctly
    /// with the shared service provider for backward compatibility.
    /// IMPORTANT: Does NOT replace IDbContextFactory/IDbContextPool from AddPooledDbContextFactory,
    /// as hosted services (like BackgroundJobWorker) resolve these from the root provider.
    /// </summary>
    private static void ReplacePooledDbContextsWithConnectionString(ServiceCollection services, string connectionString)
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
            // Remove pooled DbContext registrations (from AddDbContextPool)
            // Keep IDbContextFactory and IDbContextPool (from AddPooledDbContextFactory) for hosted services
            var descriptorsToRemove = services.Where(d =>
            {
                var serviceType = d.ServiceType;

                if (serviceType.IsGenericType)
                {
                    var typeArgs = serviceType.GetGenericArguments();
                    if (typeArgs.Length == 1 && typeArgs[0] == dbContextType)
                    {
                        var genericDefName = serviceType.GetGenericTypeDefinition().Name;
                        // Remove: DbContextOptions, IScopedDbContextLease (pool lease), and the DbContext itself
                        // Keep: IDbContextFactory, IDbContextPool (for AddPooledDbContextFactory)
                        if (genericDefName == "DbContextOptions`1" ||
                            genericDefName == "IScopedDbContextLease`1" ||
                            serviceType == dbContextType)
                        {
                            return true;
                        }
                    }
                }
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

        // Register DbContexts with connection string (scoped, not pooled)
        RegisterPlatformDbContextWithConnectionString(services, connectionString);
        RegisterDbContextWithConnectionString<ContactsDbContext>(services, connectionString, "contacts");
        RegisterDbContextWithConnectionString<ProductsDbContext>(services, connectionString, "products");
        RegisterDbContextWithConnectionString<AccountingDbContext>(services, connectionString, "accounting");
        RegisterDbContextWithConnectionString<CrmDbContext>(services, connectionString, "crm");
        RegisterDbContextWithConnectionString<SalesDbContext>(services, connectionString, "sales");
        RegisterDbContextWithConnectionString<PurchasingDbContext>(services, connectionString, "purchasing");
        RegisterDbContextWithConnectionString<InventoryDbContext>(services, connectionString, "inventory");
        RegisterDbContextWithConnectionString<HcmDbContext>(services, connectionString, "hcm");
        RegisterDbContextWithConnectionString<ManufacturingDbContext>(services, connectionString, "manufacturing");
        RegisterDbContextWithConnectionString<ProjectsDbContext>(services, connectionString, "projects");
    }

    private static void RegisterPlatformDbContextWithConnectionString(ServiceCollection services, string connectionString)
    {
        services.AddScoped<DbContextOptions<PlatformDbContext>>(sp =>
        {
            var builder = new DbContextOptionsBuilder<PlatformDbContext>()
                .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "platform"))
                .EnableSensitiveDataLogging(false);
            return builder.Options;
        });

        services.AddScoped<PlatformDbContext>(sp =>
        {
            var options = sp.GetRequiredService<DbContextOptions<PlatformDbContext>>();
            var tenantContext = sp.GetRequiredService<ITenantContext>();
            return (PlatformDbContext)Activator.CreateInstance(typeof(PlatformDbContext), options, tenantContext)!;
        });

        // Do NOT register IDbContextFactory here - preserve the singleton pooled factory from AddPooledDbContextFactory
        // which is required by hosted services (e.g., PostgresBackgroundJobWorker) resolving from root provider
    }

    private static void RegisterDbContextWithConnectionString<TContext>(
        ServiceCollection services,
        string connectionString,
        string schema) where TContext : DbContext
    {
        services.AddScoped<DbContextOptions<TContext>>(sp =>
        {
            var options = new DbContextOptionsBuilder<TContext>()
                .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", schema))
                .EnableSensitiveDataLogging(false)
                .Options;
            return options;
        });

        services.AddScoped<TContext>(sp =>
        {
            var options = sp.GetRequiredService<DbContextOptions<TContext>>();
            var tenantContext = sp.GetRequiredService<ITenantContext>();
            var companyContext = sp.GetRequiredService<ICompanyContext>();
            return (TContext)Activator.CreateInstance(typeof(TContext), options, tenantContext, companyContext)!;
        });

        // Do NOT register IDbContextFactory here - preserve the singleton pooled factory from AddPooledDbContextFactory
    }

    /// <summary>
    /// Adapter to make a DbContext (with connection string) work with IDbContextFactory.
    /// Creates a NEW instance each time, using the connection string and injecting tenant/company context.
    /// </summary>
    private sealed class ConnectionStringDbContextFactoryAdapter<TContext>(IServiceProvider serviceProvider) : IDbContextFactory<TContext>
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
            var connHash = "unknown";
            try
            {
                foreach (var ext in options.Extensions)
                {
                    var connProp = ext.GetType().GetProperty("Connection");
                    if (connProp != null)
                    {
                        var conn = connProp.GetValue(ext);
                        if (conn != null)
                        {
                            connHash = conn.GetHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture);
                            break;
                        }
                    }
                    var connStrProp = ext.GetType().GetProperty("ConnectionString");
                    if (connStrProp != null)
                    {
                        var connStr = connStrProp.GetValue(ext);
                        if (connStr != null)
                        {
                            connHash = "connString";
                            break;
                        }
                    }
                }
            }
            catch { }
            System.Console.WriteLine($"[FactoryAdapter] CreateDbContext: TContext={typeof(TContext).Name}, TenantId={tenantContext.TenantId?.Value}, CompanyId={serviceProvider.GetRequiredService<ICompanyContext>().CompanyId?.Value}, ConnHash={connHash}");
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

    /// <summary>
    /// Gets a required service from the migration service provider (for setup operations).
    /// </summary>
    public T GetMigrationService<T>() where T : notnull => _migrationProvider!.GetRequiredService<T>();

    /// <summary>
    /// Creates a BusinessTransactionCoordinator (parameterless - uses passed participant's connection).
    /// </summary>
    public IBusinessTransactionCoordinator CreateBusinessTransactionCoordinator() =>
        new BusinessTransactionCoordinator();

    /// <summary>
    /// Creates a new service scope for test isolation with the specified tenant and company (backward compatible API).
    /// Uses the shared service provider with scoped ExecutionOrganizationContext.
    /// </summary>
    public IServiceScope CreateScope(TenantId? tenantId = null, CompanyId? companyId = null)
    {
        var scope = _sharedProvider!.CreateScope();
        if (tenantId.HasValue || companyId.HasValue)
        {
            var orgContext = scope.ServiceProvider.GetRequiredService<ExecutionOrganizationContext>();
            orgContext.Set(tenantId ?? TenantId.New(), companyId ?? CompanyId.New());
        }
        return scope;
    }

    /// <summary>
    /// Creates a system scope without tenant/company context (backward compatible API).
    /// Creates a new service provider with the same configuration as the shared provider
    /// but with ITenantContext/ICompanyContext registered as singleton null implementations,
    /// allowing system-level operations like seeding tenants without tenant validation.
    /// Replaces pooled DbContexts with scoped equivalents that don't inject tenant/company context.
    /// </summary>
    public IServiceScope CreateSystemScope()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Postgres"] = ConnectionString
            }).Build();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddRouting(); // Required for AddAuthorizationBuilder in AddErpInfrastructure

        // Configure all modules with production pooling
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

        // Register IIntegrationEventRegistry and populate with events from modules that implement it
        var eventRegistry = new IntegrationEventRegistry();
        new AccountingModule().ConfigureIntegrationEvents(eventRegistry);
        new InventoryModule().ConfigureIntegrationEvents(eventRegistry);
        new PurchasingModule().ConfigureIntegrationEvents(eventRegistry);
        new SalesModule().ConfigureIntegrationEvents(eventRegistry);
        services.AddSingleton<IIntegrationEventRegistry>(eventRegistry);

        services.AddErpInfrastructure(configuration, new PermissionRegistry());

        // Register ITenantContext/ICompanyContext to resolve as null
        // This allows DbContext pooling to work (pool factory resolves from root provider)
        // while DbContext instances receive null tenant/company context, skipping validation
        services.AddSingleton<ITenantContext>(_ => null!);
        services.AddSingleton<ICompanyContext>(_ => null!);

        // Replace pooled DbContext registrations with scoped equivalents that don't inject tenant/company context
        ReplacePooledDbContextsWithConnectionStringForSystem(services, ConnectionString);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        return provider.CreateScope();
    }

    /// <summary>
    /// Replaces pooled DbContext registrations with scoped equivalents that use a connection string
    /// and do NOT inject tenant/company context (for system-level operations).
    /// </summary>
    private static void ReplacePooledDbContextsWithConnectionStringForSystem(ServiceCollection services, string connectionString)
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

                if (serviceType.IsGenericType)
                {
                    var typeArgs = serviceType.GetGenericArguments();
                    if (typeArgs.Length == 1 && typeArgs[0] == dbContextType)
                    {
                        var genericDefName = serviceType.GetGenericTypeDefinition().Name;
                        bool isPlatform = dbContextType == typeof(PlatformDbContext);
                        if (genericDefName == "DbContextOptions`1" ||
                            genericDefName == "IScopedDbContextLease`1" ||
                            genericDefName == "IDbContextFactory`1" ||
                            (genericDefName == "IDbContextPool`1" && !isPlatform) ||
                            serviceType == dbContextType)
                        {
                            return true;
                        }
                    }
                }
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

        // Register DbContexts with connection string (scoped, not pooled), NO tenant/company context
        RegisterPlatformDbContextWithConnectionStringForSystem(services, connectionString);
        RegisterDbContextWithConnectionStringForSystem<ContactsDbContext>(services, connectionString, "contacts");
        RegisterDbContextWithConnectionStringForSystem<ProductsDbContext>(services, connectionString, "products");
        RegisterDbContextWithConnectionStringForSystem<AccountingDbContext>(services, connectionString, "accounting");
        RegisterDbContextWithConnectionStringForSystem<CrmDbContext>(services, connectionString, "crm");
        RegisterDbContextWithConnectionStringForSystem<SalesDbContext>(services, connectionString, "sales");
        RegisterDbContextWithConnectionStringForSystem<PurchasingDbContext>(services, connectionString, "purchasing");
        RegisterDbContextWithConnectionStringForSystem<InventoryDbContext>(services, connectionString, "inventory");
        RegisterDbContextWithConnectionStringForSystem<HcmDbContext>(services, connectionString, "hcm");
        RegisterDbContextWithConnectionStringForSystem<ManufacturingDbContext>(services, connectionString, "manufacturing");
        RegisterDbContextWithConnectionStringForSystem<ProjectsDbContext>(services, connectionString, "projects");
    }

    private static void RegisterPlatformDbContextWithConnectionStringForSystem(ServiceCollection services, string connectionString)
    {
        services.AddScoped<DbContextOptions<PlatformDbContext>>(sp =>
        {
            var builder = new DbContextOptionsBuilder<PlatformDbContext>()
                .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", "platform"))
                .EnableSensitiveDataLogging(false);
            return builder.Options;
        });

        services.AddScoped<PlatformDbContext>(sp =>
        {
            var options = sp.GetRequiredService<DbContextOptions<PlatformDbContext>>();
            return (PlatformDbContext)Activator.CreateInstance(typeof(PlatformDbContext), options, (ITenantContext?)null)!;
        });

        // Register as singleton so hosted services can resolve from root provider
        services.AddSingleton<IDbContextFactory<PlatformDbContext>>(sp =>
        {
            var options = sp.GetRequiredService<DbContextOptions<PlatformDbContext>>();
            return new ConnectionStringDbContextFactoryAdapterForSystem<PlatformDbContext>(sp);
        });
    }

    private static void RegisterDbContextWithConnectionStringForSystem<TContext>(
        ServiceCollection services,
        string connectionString,
        string schema) where TContext : DbContext
    {
        services.AddScoped<DbContextOptions<TContext>>(sp =>
        {
            var options = new DbContextOptionsBuilder<TContext>()
                .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", schema))
                .EnableSensitiveDataLogging(false)
                .Options;
            return options;
        });

        services.AddScoped<TContext>(sp =>
        {
            var options = sp.GetRequiredService<DbContextOptions<TContext>>();
            return (TContext)Activator.CreateInstance(typeof(TContext), options)!;
        });

        // Register as singleton so hosted services can resolve from root provider
        services.AddSingleton<IDbContextFactory<TContext>>(sp =>
        {
            var options = sp.GetRequiredService<DbContextOptions<TContext>>();
            return new ConnectionStringDbContextFactoryAdapterForSystem<TContext>(sp);
        });
    }

    /// <summary>
    /// Adapter for system scope - creates DbContext without tenant/company context.
    /// </summary>
    private sealed class ConnectionStringDbContextFactoryAdapterForSystem<TContext>(IServiceProvider serviceProvider) : IDbContextFactory<TContext>
        where TContext : DbContext
    {
        public TContext CreateDbContext()
        {
            var options = serviceProvider.GetRequiredService<DbContextOptions<TContext>>();
            if (typeof(TContext) == typeof(PlatformDbContext))
            {
                return (TContext)Activator.CreateInstance(typeof(TContext), options, (ITenantContext?)null)!;
            }
            return (TContext)Activator.CreateInstance(typeof(TContext), options)!;
        }

        public async ValueTask<TContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            return CreateDbContext();
        }
    }

    /// <summary>
    /// Gets a required service from the shared service provider.
    /// </summary>
    public T GetRequiredService<T>() where T : notnull => _sharedProvider!.GetRequiredService<T>();

    /// <summary>
    /// Gets a required service from a specific scope (backward compatible API).
    /// </summary>
    public T GetRequiredService<T>(IServiceScope scope) where T : notnull => scope.ServiceProvider.GetRequiredService<T>();

    /// <summary>
    /// Creates a scoped tenant context (backward compatible API).
    /// </summary>
    public static ITenantContext CreateTenantContext(TenantId tenantId) => new TestTenantContext(tenantId);

    /// <summary>
    /// Creates a scoped company context (backward compatible API).
    /// </summary>
    public static ICompanyContext CreateCompanyContext(CompanyId companyId) => new TestCompanyContext(companyId);

    /// <summary>
    /// Creates a scoped tenant context (instance method, backward compatible API).
    /// </summary>
    public ITenantContext CreateTenantContextInstance(TenantId tenantId) => new TestTenantContext(tenantId);

    /// <summary>
    /// Creates a scoped company context (instance method, backward compatible API).
    /// </summary>
    public ICompanyContext CreateCompanyContextInstance(CompanyId companyId) => new TestCompanyContext(companyId);

    /// <summary>
    /// Creates a new tenant and company context for testing (backward compatible API).
    /// </summary>
    public static (TenantId TenantId, CompanyId CompanyId) CreateTestIdentities()
    {
        return (TenantId.New(), CompanyId.New());
    }

    private sealed class TestTenantContext(TenantId id) : ITenantContext
    {
        public TenantId? TenantId { get; } = id;
    }

    private sealed class TestCompanyContext(CompanyId id) : ICompanyContext
    {
        public CompanyId? CompanyId { get; } = id;
    }
}

/// <summary>
/// Represents an isolated test scope with its own service provider, connection, and tenant/company context.
/// </summary>
public sealed class TestScope : IDisposable, IAsyncDisposable
{
    private readonly IServiceProvider _provider;
    private readonly IServiceScope _scope;
    private readonly DbConnection _connection;
    private bool _disposed;

    public TestScope(IServiceProvider provider, DbConnection connection, TenantId tenantId, CompanyId companyId)
    {
        _provider = provider;
        _connection = connection;
        _scope = provider.CreateScope();
        TenantId = tenantId;
        CompanyId = companyId;
    }

    public TenantId TenantId { get; }
    public CompanyId CompanyId { get; }

    /// <summary>
    /// Gets the root service provider (for creating BusinessTransactionCoordinator, etc.).
    /// </summary>
    public IServiceProvider RootProvider => _provider;

    /// <summary>
    /// Gets the scoped service provider for resolving scoped services.
    /// </summary>
    public IServiceProvider ScopedProvider => _scope.ServiceProvider;

    public T GetRequiredService<T>() where T : notnull => _scope.ServiceProvider.GetRequiredService<T>();

    public void Dispose()
    {
        if (!_disposed)
        {
            _scope.Dispose();
            if (_provider is IDisposable disposable)
            {
                disposable.Dispose();
            }
            // Note: Don't dispose the connection here - it's owned by the TestSession
            _disposed = true;
        }
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        await Task.CompletedTask;
    }
}

