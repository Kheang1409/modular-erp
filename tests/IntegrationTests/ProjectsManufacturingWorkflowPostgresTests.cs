using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Organization;
using Erp.Infrastructure.Persistence;
using Erp.Modules.Inventory.Contracts;
using Erp.Modules.Manufacturing;
using Erp.Modules.Manufacturing.Contracts;
using Erp.Modules.Products.Contracts;
using Erp.Modules.Projects;
using Erp.Modules.Projects.Contracts;
using Erp.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Erp.IntegrationTests;

public sealed class ProjectsManufacturingWorkflowPostgresTests : IClassFixture<StandaloneTestFixture>
{
    private readonly StandaloneTestFixture _fixture;

    public ProjectsManufacturingWorkflowPostgresTests(StandaloneTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ProjectsPersistOperationalWorkflowAndRejectInvalidTransitionsAcrossCompanyScopes()
    {
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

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
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Name = "Test Company",
                Code = "TEST",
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
        }

        var audit = new RecordingAudit();
        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<IAuditLogWriter>(audit);
        });
        var service = scope.GetRequiredService<IProjectsService>();
        var token = CancellationToken.None;

        var project = await service.CreateProjectAsync(new("  ERP rollout  ", "  phased delivery ",
            ProjectStatus.Planned, new(2026, 11, 1), new(2026, 12, 31)), token);
        Assert.Equal("ERP rollout", project.Name);
        Assert.Equal("phased delivery", project.Description);
        Assert.Equal(project.Id, (await service.GetProjectAsync(project.Id, token))!.Id);
        Assert.Single(await service.ListProjectsAsync(token));

        var started = await service.UpdateProjectAsync(project.Id,
            new(project.Name, project.Description, ProjectStatus.Active, project.StartDate, project.EndDate, project.ConcurrencyStamp), token);
        await Assert.ThrowsAsync<ProjectsValidationException>(() => service.UpdateProjectAsync(project.Id,
            new(project.Name, project.Description, ProjectStatus.Planned, project.StartDate, project.EndDate, started.ConcurrencyStamp), token));
        Assert.Equal(ProjectStatus.Active, (await service.GetProjectAsync(project.Id, token))!.Status);

        var milestone = await service.SaveMilestoneAsync(null,
            new(project.Id, "Foundation", null, new(2026, 11, 20), ProjectWorkStatus.NotStarted), token);
        var milestoneProgress = await service.SaveMilestoneAsync(milestone.Id,
            new(project.Id, "Foundation", null, new(2026, 11, 20), ProjectWorkStatus.InProgress, milestone.ConcurrencyStamp), token);
        var completedMilestone = await service.SaveMilestoneAsync(milestone.Id,
            new(project.Id, "Foundation", null, new(2026, 11, 20), ProjectWorkStatus.Completed, milestoneProgress.ConcurrencyStamp), token);
        await Assert.ThrowsAsync<ProjectsValidationException>(() => service.SaveMilestoneAsync(milestone.Id,
            new(project.Id, "Foundation", null, new(2026, 11, 20), ProjectWorkStatus.InProgress, completedMilestone.ConcurrencyStamp), token));
        var task = await service.SaveTaskAsync(null,
            new(project.Id, milestone.Id, "Configure tenant", null, new(2026, 11, 18), ProjectWorkStatus.NotStarted, null), token);
        Assert.Single(await service.ListTasksAsync(project.Id, milestone.Id, token));
        var progressing = await service.SaveTaskAsync(task.Id,
            new(project.Id, milestone.Id, task.Title, task.Description, task.DueDate, ProjectWorkStatus.InProgress, null, task.ConcurrencyStamp), token);
        var completed = await service.SaveTaskAsync(task.Id,
            new(project.Id, milestone.Id, task.Title, task.Description, task.DueDate, ProjectWorkStatus.Completed, null, progressing.ConcurrencyStamp), token);
        await Assert.ThrowsAsync<ProjectsValidationException>(() => service.SaveTaskAsync(task.Id,
            new(project.Id, milestone.Id, task.Title, task.Description, task.DueDate, ProjectWorkStatus.InProgress, null, completed.ConcurrencyStamp), token));

        var entry = await service.SaveTimeEntryAsync(null,
            new(project.Id, task.Id, new(2026, 11, 14), 7.5m, true, "Implementation"), token);
        Assert.Equal(7.5m, Assert.Single(await service.ListTimeEntriesAsync(project.Id, new(2026, 11, 1), new(2026, 11, 30), token)).Hours);
        await Assert.ThrowsAsync<ProjectsValidationException>(() => service.SaveTimeEntryAsync(null,
            new(project.Id, task.Id, new(2026, 11, 14), 24.01m, false, null), token));
        await Assert.ThrowsAsync<ProjectsValidationException>(() => service.UpdateProjectAsync(project.Id,
            new(project.Name, project.Description, ProjectStatus.Planned, project.StartDate, project.EndDate, started.ConcurrencyStamp), token));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.SaveTaskAsync(null,
            new(Guid.NewGuid(), null, "Orphan", null, null, ProjectWorkStatus.NotStarted, null), token));
        var onHold = await service.UpdateProjectAsync(project.Id,
            new(project.Name, project.Description, ProjectStatus.OnHold, project.StartDate, project.EndDate, started.ConcurrencyStamp), token);

        // Test concurrency with a second scope
        await using var scope2 = _fixture.CreateIsolatedScope(session, tenantId, companyId);
        var service2 = scope2.GetRequiredService<IProjectsService>();
        await Assert.ThrowsAsync<ProjectsConcurrencyException>(() => service2.UpdateProjectAsync(project.Id,
            new("Stale edit", project.Description, ProjectStatus.Active, project.StartDate, project.EndDate, started.ConcurrencyStamp), token));

        // Test company isolation
        var otherCompany = CompanyId.New();
        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            platformDb.Companies.Add(new Company
            {
                Id = otherCompany.Value,
                TenantId = tenantId.Value,
                Name = "Other Company",
                Code = "OTHER",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            platformDb.CompanyCurrencies.Add(new CompanyCurrency
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId.Value,
                CompanyId = otherCompany.Value,
                Code = "USD",
                Name = "US Dollar",
                Symbol = "$",
                MinorUnits = 2,
                IsActive = true,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            });
            await platformDb.SaveChangesAsync();
        }
        await using var otherCompanyScope = _fixture.CreateIsolatedScope(session, tenantId, otherCompany);
        var otherDb = otherCompanyScope.GetRequiredService<ProjectsDbContext>();
        Assert.Empty(await otherDb.Projects.ToListAsync());
        Assert.Empty(await otherDb.TimeEntries.ToListAsync());

        // Test tenant isolation
        var otherTenant = TenantId.New();
        var otherTenantCompanyId = CompanyId.New();
        await using (var setupScope = _fixture.CreateIsolatedScope(session, otherTenant))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + otherTenant.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = otherTenant.Value,
                Name = "Other Tenant",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = otherTenantCompanyId.Value,
                TenantId = otherTenant.Value,
                Name = "Test Company",
                Code = "TEST",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            platformDb.CompanyCurrencies.Add(new CompanyCurrency
            {
                Id = Guid.NewGuid(),
                TenantId = otherTenant.Value,
                CompanyId = otherTenantCompanyId.Value,
                Code = "USD",
                Name = "US Dollar",
                Symbol = "$",
                MinorUnits = 2,
                IsActive = true,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            });
            await platformDb.SaveChangesAsync();
        }
        await using var otherTenantScope = _fixture.CreateIsolatedScope(session, otherTenant, otherTenantCompanyId);
        var otherTenantDb = otherTenantScope.GetRequiredService<ProjectsDbContext>();
        Assert.Empty(await otherTenantDb.Projects.ToListAsync());

        // Verify original data still exists
        await using var verifyScope = _fixture.CreateIsolatedScope(session, tenantId, companyId);
        var verifyDb = verifyScope.GetRequiredService<ProjectsDbContext>();
        Assert.Equal("ERP rollout", (await verifyDb.Projects.SingleAsync()).Name);
        Assert.Equal(ProjectStatus.OnHold, (await verifyDb.Projects.SingleAsync()).Status);
        Assert.Equal(entry.Id, (await verifyDb.TimeEntries.SingleAsync()).Id);
        Assert.Contains(audit.Entries, x => x.Action == "projects.task.created");
    }

    [Fact]
    public async Task ManufacturingPersistsBomOrderCapacityQualityAndScopedInventoryLifecycle()
    {
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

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
                Id = companyId.Value,
                TenantId = tenantId.Value,
                Name = "Test Company",
                Code = "TEST",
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
        }

        var stock = new RecordingProductionStock();
        var products = new TestProductDirectory();
        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<IProductionStockWriter>(stock);
            services.AddSingleton<IProductDirectory>(products);
        });
        var service = scope.GetRequiredService<IManufacturingService>();
        var token = CancellationToken.None;
        var output = products.Add("ASSEMBLY", "Assembly");
        var component = products.Add("BOLT", "Bolt");
        var location = Guid.NewGuid();

        var bom = await service.CreateBillOfMaterialAsync(new("BOM-100", output.Id, "A", 1,
            [new(component.Id, 2, "EA", null, 1.25m)], null), token);
        await Assert.ThrowsAsync<ManufacturingConflictException>(() =>
            service.SetBillOfMaterialStateAsync(bom.Id, BillOfMaterialState.Retired, bom.ConcurrencyStamp, token));
        var activeBom = await service.SetBillOfMaterialStateAsync(bom.Id, BillOfMaterialState.Active, bom.ConcurrencyStamp, token);
        var capacity = await service.SetProductionCapacityAsync(new(16, null), token);
        Assert.Equal(16, capacity.HoursPerDay);
        await Assert.ThrowsAsync<ManufacturingConcurrencyException>(() => service.SetProductionCapacityAsync(new(20, "stale"), token));
        var start = new DateOnly(2026, 11, 16);
        var order = await service.CreateWorkOrderAsync(new("WO-100", activeBom.Id, 10, start, start,
            null, location, 8, "USD"), token);
        Assert.Equal(25m, order.PlannedMaterialCost);
        await Assert.ThrowsAsync<ManufacturingConflictException>(() => service.TransitionWorkOrderAsync(order.Id,
            new(WorkOrderState.InProgress, null, order.ConcurrencyStamp), token));
        await Assert.ThrowsAsync<ManufacturingConflictException>(() => service.CreateInspectionAsync(order.Id,
            new("QI-EARLY", 1, InspectionDecision.Accepted, null, null, null), token));
        var released = await service.TransitionWorkOrderAsync(order.Id,
            new(WorkOrderState.Released, null, order.ConcurrencyStamp), token);
        Assert.Equal(WorkOrderState.Released, released.State);
        Assert.Equal(new ProductionMaterialIssue(component.Id, 20), Assert.Single(stock.Reservations.Single().Requirements));
        var overCapacityOrder = await service.CreateWorkOrderAsync(new("WO-OVER", activeBom.Id, 2, start, start,
            null, location, 9, "USD"), token);
        await Assert.ThrowsAsync<ManufacturingConflictException>(() => service.TransitionWorkOrderAsync(overCapacityOrder.Id,
            new(WorkOrderState.Released, null, overCapacityOrder.ConcurrencyStamp), token));
        Assert.DoesNotContain(stock.Reservations, x => x.WorkOrder == overCapacityOrder.Id);
        var inProgress = await service.TransitionWorkOrderAsync(order.Id,
            new(WorkOrderState.InProgress, "Started", released.ConcurrencyStamp), token);
        var inspection = await service.CreateInspectionAsync(order.Id,
            new("QI-100", 2, InspectionDecision.Accepted, null, "Inspector", null), token);
        Assert.Equal("WO-100", inspection.WorkOrderNumber);
        var completed = await service.TransitionWorkOrderAsync(order.Id,
            new(WorkOrderState.Completed, "Finished", inProgress.ConcurrencyStamp, 9, 7.5m, 22.25m, 10m, 2.5m), token);
        Assert.Equal(9m, completed.CompletedQuantity);
        Assert.Equal(34.75m, completed.TotalProductionCost);
        Assert.Equal(18m, Assert.Single(stock.Completions).Issues.Single().Quantity);
        Assert.Equal(output.Id, stock.Completions.Single().OutputProduct);
        await Assert.ThrowsAsync<ManufacturingConflictException>(() => service.TransitionWorkOrderAsync(order.Id,
            new(WorkOrderState.Cancelled, null, completed.ConcurrencyStamp), token));

        var cancelOrder = await service.CreateWorkOrderAsync(new("WO-101", activeBom.Id, 2, start, start,
            null, location, 2, "USD"), token);
        var cancelReleased = await service.TransitionWorkOrderAsync(cancelOrder.Id,
            new(WorkOrderState.Released, null, cancelOrder.ConcurrencyStamp), token);
        var cancelled = await service.TransitionWorkOrderAsync(cancelOrder.Id,
            new(WorkOrderState.Cancelled, "Customer request", cancelReleased.ConcurrencyStamp), token);
        Assert.Equal(WorkOrderState.Cancelled, cancelled.State);
        Assert.Equal([WorkOrderState.Released, WorkOrderState.Cancelled],
            (await service.GetWorkOrderHistoryAsync(cancelOrder.Id, token)).Select(x => x.ToState));
        Assert.Equal(1, stock.Releases.Count(x => x == cancelOrder.Id));
        await Assert.ThrowsAsync<ManufacturingConflictException>(() => service.TransitionWorkOrderAsync(cancelOrder.Id,
            new(WorkOrderState.Cancelled, null, cancelled.ConcurrencyStamp), token));
        Assert.Equal(1, stock.Releases.Count(x => x == cancelOrder.Id));

        // Test company isolation
        var otherCompany = CompanyId.New();
        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            platformDb.Companies.Add(new Company
            {
                Id = otherCompany.Value,
                TenantId = tenantId.Value,
                Name = "Other Company",
                Code = "OTHER",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            platformDb.CompanyCurrencies.Add(new CompanyCurrency
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId.Value,
                CompanyId = otherCompany.Value,
                Code = "USD",
                Name = "US Dollar",
                Symbol = "$",
                MinorUnits = 2,
                IsActive = true,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            });
            await platformDb.SaveChangesAsync();
        }
        await using var otherCompanyScope = _fixture.CreateIsolatedScope(session, tenantId, otherCompany);
        var otherCompanyDb = otherCompanyScope.GetRequiredService<ManufacturingDbContext>();
        Assert.Empty(await otherCompanyDb.WorkOrders.ToListAsync());

        // Test tenant isolation
        var otherTenant = TenantId.New();
        var otherTenantCompanyId = CompanyId.New();
        await using (var setupScope = _fixture.CreateIsolatedScope(session, otherTenant))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            var slug = "test-tenant-" + otherTenant.Value.ToString("N")[..8];
            platformDb.Tenants.Add(new Tenant
            {
                Id = otherTenant.Value,
                Name = "Other Tenant",
                Slug = slug,
                TimeZoneId = "UTC",
                IsActive = true,
                CreatedAtUtc = DateTimeOffset.UtcNow
            });
            platformDb.Companies.Add(new Company
            {
                Id = otherTenantCompanyId.Value,
                TenantId = otherTenant.Value,
                Name = "Test Company",
                Code = "TEST",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            platformDb.CompanyCurrencies.Add(new CompanyCurrency
            {
                Id = Guid.NewGuid(),
                TenantId = otherTenant.Value,
                CompanyId = otherTenantCompanyId.Value,
                Code = "USD",
                Name = "US Dollar",
                Symbol = "$",
                MinorUnits = 2,
                IsActive = true,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            });
            await platformDb.SaveChangesAsync();
        }
        await using var otherTenantScope = _fixture.CreateIsolatedScope(session, otherTenant, otherTenantCompanyId);
        var otherTenantDb = otherTenantScope.GetRequiredService<ManufacturingDbContext>();
        Assert.Empty(await otherTenantDb.WorkOrders.ToListAsync());

        // Verify original data still exists
        await using var verifyScope = _fixture.CreateIsolatedScope(session, tenantId, companyId);
        var verifyDb = verifyScope.GetRequiredService<ManufacturingDbContext>();
        Assert.Equal(WorkOrderState.Completed, (await verifyDb.WorkOrders.SingleAsync(x => x.Id == order.Id)).State);
        Assert.Single(await verifyDb.QualityInspections.ToListAsync());
        Assert.Contains(WorkOrderState.Completed, (await service.GetWorkOrderHistoryAsync(order.Id, token)).Select(x => x.ToState));
    }

    private sealed class RecordingAudit : IAuditLogWriter
    {
        public List<AuditWriteEntry> Entries { get; } = [];
        public void Append(AuditWriteEntry entry) => Entries.Add(entry);
        public Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
    private sealed class TestProductDirectory : IProductDirectory
    {
        private readonly Dictionary<Guid, ProductReference> _products = [];
        public ProductReference Add(string sku, string name)
        {
            var product = new ProductReference(Guid.NewGuid(), ProductReferenceType.Product, sku, name, 0, "USD", "EA", true, false);
            _products.Add(product.Id, product);
            return product;
        }
        public Task<ProductReference?> FindAsync(Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult(_products.GetValueOrDefault(productId));
        public Task<IReadOnlyDictionary<Guid, ProductReference>> FindAsync(IReadOnlyCollection<Guid> productIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, ProductReference>>(productIds.Where(_products.ContainsKey).ToDictionary(id => id, id => _products[id]));
    }
    private sealed class RecordingProductionStock : IProductionStockWriter
    {
        public List<(Guid WorkOrder, Guid Location, IReadOnlyList<ProductionMaterialIssue> Requirements)> Reservations { get; } = [];
        public List<Guid> Releases { get; } = [];
        public List<(Guid WorkOrder, IReadOnlyList<ProductionMaterialIssue> Issues, Guid OutputProduct, decimal OutputQuantity)> Completions { get; } = [];
        public Task ReserveProductionMaterialsAsync(Guid workOrderId, Guid locationId, IReadOnlyList<ProductionMaterialIssue> materialRequirements, CancellationToken cancellationToken)
        { Reservations.Add((workOrderId, locationId, materialRequirements)); return Task.CompletedTask; }
        public Task ReleaseProductionMaterialsAsync(Guid workOrderId, CancellationToken cancellationToken)
        { Releases.Add(workOrderId); return Task.CompletedTask; }
        public Task CompleteProductionAsync(Guid workOrderId, Guid locationId, DateOnly businessDate, IReadOnlyList<ProductionMaterialIssue> materialIssues, Guid outputProductId, decimal outputQuantity, CancellationToken cancellationToken)
        { Completions.Add((workOrderId, materialIssues, outputProductId, outputQuantity)); return Task.CompletedTask; }
    }
}
