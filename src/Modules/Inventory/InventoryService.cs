using System.Diagnostics;
using System.Security.Claims;
using System.Text.Json;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Context;
using Erp.Abstractions.Events;
using Erp.Abstractions.Persistence;
using Erp.Abstractions.Sequences;
using Erp.Abstractions.Observability;
using Erp.Modules.Products.Contracts;
using Erp.Modules.Inventory.Contracts;
using Erp.Modules.Purchasing.Contracts;
using Erp.Modules.Sales.Contracts;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using OpenTelemetry.Trace;
namespace Erp.Modules.Inventory;

public interface IInventoryService
{
    Task<IReadOnlyList<WarehouseDto>> WarehousesAsync(CancellationToken t); Task<WarehouseDto> SaveWarehouseAsync(Guid? id, WarehouseRequest r, CancellationToken t);
    Task<IReadOnlyList<LocationDto>> LocationsAsync(CancellationToken t); Task<LocationDto> SaveLocationAsync(Guid? id, LocationRequest r, CancellationToken t);
    Task<StockMovePage> SearchAsync(StockMoveQuery q, CancellationToken t); Task<StockMoveDto?> GetAsync(Guid id, CancellationToken t); Task<StockMoveDto> CreateAsync(StockMoveRequest r, CancellationToken t); Task<StockMoveBatchDto> CreateBatchAsync(StockMoveBatchRequest r, CancellationToken t); Task<StockMoveDto> CancelAsync(Guid id, string stamp, CancellationToken t); Task<StockMoveDto> CompleteAsync(Guid id, CompleteMoveRequest r, CancellationToken t); Task<StockMoveDto> CorrectAsync(Guid id, CancellationToken t);
    Task<StockBalanceDto> BalanceAsync(Guid productId, Guid locationId, CancellationToken t); Task<StockBalancePage> BalancesAsync(StockBalanceQuery q, CancellationToken t); Task<ReservationPage> ReservationsAsync(ReservationQuery q, CancellationToken t); Task<ReservationDto?> ReservationAsync(Guid id, CancellationToken t); Task<ReservationDto> ReserveAsync(ReserveStockRequest r, CancellationToken t); Task<ReservationDto> ReleaseAsync(Guid id, ReservationActionRequest r, CancellationToken t);
}

public sealed class InventoryService(InventoryDbContext db, ITenantContext tenant, ICompanyContext company,
    IProductDirectory products, ISalesOrderDirectory sales, IPurchaseOrderDirectory purchasing, ISequenceService sequences,
    IClock clock, IAuditLogWriter audit, IOutboxWriter outbox, IHttpContextAccessor http,
    IBusinessTransactionCoordinator transactions, ILogger<InventoryService> logger) : IInventoryService, IProductionStockWriter
{
    public async Task ReserveProductionMaterialsAsync(Guid workOrderId, Guid locationId,
        IReadOnlyList<ProductionMaterialIssue> materialRequirements, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.production.reserve_materials", ActivityKind.Internal);
        try
        {
            if (workOrderId == Guid.Empty || locationId == Guid.Empty ||
                materialRequirements.Any(x => x.ProductId == Guid.Empty || x.Quantity <= 0) ||
                materialRequirements.Select(x => x.ProductId).Distinct().Count() != materialRequirements.Count)
                throw new ProductionStockConflictException("Production reservations require a work order, location, and unique positive material quantities.");
            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            await InternalLocation(locationId, cancellationToken);
            foreach (var requirement in materialRequirements)
                await ReserveForProductionAsync(workOrderId, requirement, locationId, cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.work_order_id", workOrderId.ToString());
            activity?.SetTag("erp.material_count", materialRequirements.Count);

            InventoryLog.ProductionMaterialsReserved(logger, workOrderId, materialRequirements.Count);
            InventoryMetrics.ProductionMaterialsReserved.Add(materialRequirements.Count);
        }
        catch (InventoryValidationException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, string.Join(" ", exception.Errors.Values.SelectMany(messages => messages)));
            throw new ProductionStockConflictException(string.Join(" ", exception.Errors.Values.SelectMany(messages => messages)));
        }
        catch (InventoryConcurrencyException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            throw new ProductionStockConflictException(exception.Message);
        }
    }

    public async Task ReleaseProductionMaterialsAsync(Guid workOrderId, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.production.release_materials", ActivityKind.Internal);
        try
        {
            if (workOrderId == Guid.Empty) throw new ProductionStockConflictException("A work order is required to release production reservations.");
            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            var reservations = await db.Reservations.Where(x => x.ReferenceDocumentType == "ManufacturingWorkOrder" &&
                x.ReferenceDocumentId == workOrderId && x.State == ReservationState.Active).ToListAsync(cancellationToken);
            foreach (var reservation in reservations)
                await ReleaseAsync(reservation.Id, new ReservationActionRequest(reservation.ConcurrencyStamp,
                    $"mfg-{workOrderId:N}-release-{reservation.ProductId:N}"), cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.work_order_id", workOrderId.ToString());
            activity?.SetTag("erp.reservation_count", reservations.Count);
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public async Task CompleteProductionAsync(Guid workOrderId, Guid locationId, DateOnly businessDate,
        IReadOnlyList<ProductionMaterialIssue> materialIssues, Guid outputProductId, decimal outputQuantity,
        CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.production.complete", ActivityKind.Internal);
        try
        {
            if (workOrderId == Guid.Empty || outputProductId == Guid.Empty || outputQuantity <= 0 || businessDate == default)
                throw Error("production", "A work order, output product, positive output quantity, and business date are required.");
            if (materialIssues.Any(issue => issue.ProductId == Guid.Empty || issue.Quantity <= 0) ||
                materialIssues.Select(issue => issue.ProductId).Distinct().Count() != materialIssues.Count)
                throw Error("materials", "Production material issues must have unique products and positive quantities.");

            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            await InternalLocation(locationId, cancellationToken);
            await ReleaseProductionMaterialsAsync(workOrderId, cancellationToken);
            var lossLocation = await EnsureProductionAdjustmentLocationAsync(
                LocationType.InventoryLoss, "MFG-ISSUE", "Manufacturing component issue", cancellationToken);
            var gainLocation = await EnsureProductionAdjustmentLocationAsync(
                LocationType.InventoryGain, "MFG-OUTPUT", "Manufacturing finished output", cancellationToken);

            if (materialIssues.Count > 0)
            {
                var issueMoves = await CreateBatchAsync(new StockMoveBatchRequest(
                    StockMoveType.Adjustment, locationId, lossLocation, businessDate,
                    materialIssues.Select(x => new StockMoveBatchLineRequest(x.ProductId, x.Quantity)).ToArray(),
                    "ManufacturingWorkOrder", workOrderId, $"Material issue for work order {workOrderId:N}"), cancellationToken);
                foreach (var move in issueMoves.Items)
                    await CompleteAsync(move.Id, new(move.ConcurrencyStamp,
                        $"mfg-{workOrderId:N}-issue-{move.ProductId:N}"), cancellationToken);
            }

            var outputMoves = await CreateBatchAsync(new StockMoveBatchRequest(
                StockMoveType.Adjustment, gainLocation, locationId, businessDate,
                [new StockMoveBatchLineRequest(outputProductId, outputQuantity)],
                "ManufacturingWorkOrder", workOrderId, $"Finished output for work order {workOrderId:N}"), cancellationToken);
            var outputMove = outputMoves.Items[0];
            await CompleteAsync(outputMove.Id, new(outputMove.ConcurrencyStamp,
                $"mfg-{workOrderId:N}-output"), cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.work_order_id", workOrderId.ToString());
            activity?.SetTag("erp.output_product_id", outputProductId.ToString());
            activity?.SetTag("erp.output_quantity", outputQuantity);

            InventoryLog.ProductionCompleted(logger, workOrderId, outputProductId, outputQuantity);
            InventoryMetrics.ProductionCompleted.Add(1);
            InventoryMetrics.ProductionOutputQuantity.Record((double)outputQuantity);
        }
        catch (InventoryValidationException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, string.Join(" ", exception.Errors.Values.SelectMany(messages => messages)));
            throw new ProductionStockConflictException(string.Join(" ", exception.Errors.Values.SelectMany(messages => messages)));
        }
        catch (InventoryConcurrencyException exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            throw new ProductionStockConflictException(exception.Message);
        }
    }

    private async Task<Guid> EnsureProductionAdjustmentLocationAsync(
        LocationType type, string codePrefix, string name, CancellationToken cancellationToken)
    {
        var location = await db.Locations.AsNoTracking().Where(x => x.Type == type && x.IsActive)
            .OrderBy(x => x.Code).FirstOrDefaultAsync(cancellationToken);
        if (location is not null) return location.Id;

        var suffix = 0;
        string code;
        do
        {
            code = suffix == 0 ? codePrefix : $"{codePrefix}-{suffix}";
            suffix++;
        } while (await db.Locations.AnyAsync(x => x.Code == code, cancellationToken));
        var created = new StockLocation
        {
            Id = Guid.NewGuid(),
            TenantId = Tenant(),
            CompanyId = Company(),
            Code = code,
            Name = name,
            Type = type,
            IsActive = true,
            ConcurrencyStamp = Stamp()
        };
        db.Locations.Add(created);
        await Save(cancellationToken);
        await Audit("inventory.location.system-created", created.Id, LocationDtoOf(created), cancellationToken);
        return created.Id;
    }

    public async Task<IReadOnlyList<WarehouseDto>> WarehousesAsync(CancellationToken t) => (await db.Warehouses.AsNoTracking().OrderBy(x => x.Code).ToListAsync(t)).Select(WarehouseDtoOf).ToList();
    public async Task<WarehouseDto> SaveWarehouseAsync(Guid? id, WarehouseRequest r, CancellationToken t)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.warehouse.save", ActivityKind.Internal);
        try
        {
            ValidateText(r.Code, r.Name, r.ConcurrencyStamp, id.HasValue);
            await using var transaction = await transactions.BeginAsync(db, t);
            Warehouse x; if (id is null) { x = new() { Id = Guid.NewGuid(), TenantId = Tenant(), CompanyId = Company(), Code = r.Code!.Trim().ToUpperInvariant(), Name = r.Name!.Trim(), IsActive = r.IsActive, ConcurrencyStamp = Stamp() }; db.Add(x); } else { x = await db.Warehouses.SingleOrDefaultAsync(v => v.Id == id, t) ?? throw new KeyNotFoundException(); Check(x.ConcurrencyStamp, r.ConcurrencyStamp!); if (x.IsActive && !r.IsActive && await db.Locations.AnyAsync(v => v.WarehouseId == x.Id && v.IsActive, t)) throw Error("isActive", "Deactivate all warehouse locations first."); x.Code = r.Code!.Trim().ToUpperInvariant(); x.Name = r.Name!.Trim(); x.IsActive = r.IsActive; x.ConcurrencyStamp = Stamp(); }
            await Save(t); await Audit("inventory.warehouse.saved", x.Id, WarehouseDtoOf(x), t);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.warehouse_id", x.Id.ToString());
            activity?.SetTag("erp.is_new", id is null);

            if (id is null)
            {
                InventoryLog.WarehouseCreated(logger, x.Id);
                InventoryMetrics.WarehousesCreated.Add(1);
            }
            else
            {
                InventoryLog.WarehouseUpdated(logger, x.Id, User());
                InventoryMetrics.WarehousesUpdated.Add(1);
            }
            var result = WarehouseDtoOf(x);
            await transaction.CommitAsync(t);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<IReadOnlyList<LocationDto>> LocationsAsync(CancellationToken t) => (await db.Locations.AsNoTracking().OrderBy(x => x.Code).ToListAsync(t)).Select(LocationDtoOf).ToList();
    public async Task<LocationDto> SaveLocationAsync(Guid? id, LocationRequest r, CancellationToken t)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.location.save", ActivityKind.Internal);
        try
        {
            ValidateText(r.Code, r.Name, r.ConcurrencyStamp, id.HasValue); if (r.Type == LocationType.Internal && r.WarehouseId is null) throw Error("warehouseId", "Internal locations require a warehouse.");
            await using var transaction = await transactions.BeginAsync(db, t);
            if (r.WarehouseId is not null && !await db.Warehouses.AnyAsync(x => x.Id == r.WarehouseId && (!r.IsActive || x.IsActive), t)) throw Error("warehouseId", "An active warehouse in the current company is required.");
            StockLocation x; if (id is null) { x = new() { Id = Guid.NewGuid(), TenantId = Tenant(), CompanyId = Company(), WarehouseId = r.WarehouseId, Code = r.Code!.Trim().ToUpperInvariant(), Name = r.Name!.Trim(), Type = r.Type, IsActive = r.IsActive, ConcurrencyStamp = Stamp() }; db.Add(x); } else { x = await db.Locations.SingleOrDefaultAsync(v => v.Id == id, t) ?? throw new KeyNotFoundException(); Check(x.ConcurrencyStamp, r.ConcurrencyStamp!); if (x.IsActive && !r.IsActive) { var hasReservations = await db.Reservations.AnyAsync(v => v.LocationId == x.Id && v.State == ReservationState.Active, t); var hasDraftMoves = await db.StockMoves.AnyAsync(v => v.State == StockMoveState.Draft && (v.SourceLocationId == x.Id || v.DestinationLocationId == x.Id), t); if (hasReservations || hasDraftMoves) throw Error("isActive", "Release active reservations and complete or cancel draft movements before deactivating this location."); } x.WarehouseId = r.WarehouseId; x.Code = r.Code!.Trim().ToUpperInvariant(); x.Name = r.Name!.Trim(); x.Type = r.Type; x.IsActive = r.IsActive; x.ConcurrencyStamp = Stamp(); }
            await Save(t); await Audit("inventory.location.saved", x.Id, LocationDtoOf(x), t);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.location_id", x.Id.ToString());
            activity?.SetTag("erp.is_new", id is null);

            if (id is null)
            {
                InventoryLog.LocationCreated(logger, x.Id);
                InventoryMetrics.LocationsCreated.Add(1);
            }
            else
            {
                InventoryLog.LocationUpdated(logger, x.Id, User());
                InventoryMetrics.LocationsUpdated.Add(1);
            }
            var result = LocationDtoOf(x);
            await transaction.CommitAsync(t);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<StockMovePage> SearchAsync(StockMoveQuery q, CancellationToken t) { if (q.Page < 1 || q.PageSize is < 1 or > 100) throw Error("page", "Invalid paging parameters."); if (q.FromDate is DateOnly from && q.ToDate is DateOnly to && from > to) throw Error("date", "From date must not be after to date."); var s = db.StockMoves.AsNoTracking().AsQueryable(); var search = Clean(q.Search); if (search is not null) { var pattern = $"%{search}%"; s = s.Where(x => EF.Functions.ILike(x.Number, pattern) || EF.Functions.ILike(x.ProductSku, pattern) || x.Notes != null && EF.Functions.ILike(x.Notes, pattern)); } if (q.ProductId is not null) s = s.Where(x => x.ProductId == q.ProductId); if (q.WarehouseId is Guid warehouse) { var locations = db.Locations.Where(x => x.WarehouseId == warehouse).Select(x => x.Id); s = s.Where(x => x.SourceLocationId != null && locations.Contains(x.SourceLocationId.Value) || x.DestinationLocationId != null && locations.Contains(x.DestinationLocationId.Value)); } if (q.LocationId is not null) s = s.Where(x => x.SourceLocationId == q.LocationId || x.DestinationLocationId == q.LocationId); if (q.Type is not null) s = s.Where(x => x.Type == q.Type); if (q.State is not null) s = s.Where(x => x.State == q.State); if (q.FromDate is DateOnly minimum) s = s.Where(x => x.BusinessDate >= minimum); if (q.ToDate is DateOnly maximum) s = s.Where(x => x.BusinessDate <= maximum); if (!string.IsNullOrWhiteSpace(q.ReferenceDocumentType)) s = s.Where(x => x.ReferenceDocumentType == CanonicalDocumentType(q.ReferenceDocumentType)); if (q.ReferenceDocumentId is not null) s = s.Where(x => x.ReferenceDocumentId == q.ReferenceDocumentId); s = (q.Sort.ToLowerInvariant(), q.Descending) switch { ("number", false) => s.OrderBy(x => x.Number), ("number", true) => s.OrderByDescending(x => x.Number), ("date", false) => s.OrderBy(x => x.BusinessDate).ThenBy(x => x.Number), ("date", true) => s.OrderByDescending(x => x.BusinessDate).ThenByDescending(x => x.Number), ("sku", false) => s.OrderBy(x => x.ProductSku).ThenBy(x => x.Number), ("sku", true) => s.OrderByDescending(x => x.ProductSku).ThenByDescending(x => x.Number), ("created", false) => s.OrderBy(x => x.CreatedAtUtc), ("created", true) => s.OrderByDescending(x => x.CreatedAtUtc), _ => throw Error("sort", "Sort must be created, number, date, or sku.") }; var count = await s.CountAsync(t); var rows = await s.Skip((q.Page - 1) * q.PageSize).Take(q.PageSize).ToListAsync(t); return new(q.Page, q.PageSize, count, rows.Select(MoveDto).ToList()); }
    public async Task<StockMoveDto?> GetAsync(Guid id, CancellationToken t) => (await db.StockMoves.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, t)) is { } x ? MoveDto(x) : null;
    public async Task<StockMoveDto> CreateAsync(StockMoveRequest r, CancellationToken t)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.move.create", ActivityKind.Internal);
        try
        {
            await using var transaction = await transactions.BeginAsync(db, t);
            await ValidateMove(r, t); var x = await NewMove(r, t); db.Add(x); await Save(t); await Audit("inventory.move.created", x.Id, MoveDto(x), t);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.move_id", x.Id.ToString());
            activity?.SetTag("erp.move_type", x.Type.ToString());
            activity?.SetTag("erp.product_id", x.ProductId.ToString());
            activity?.SetTag("erp.quantity", x.Quantity);

            InventoryLog.StockMoveCreated(logger, x.Id, x.Type.ToString(), x.ProductId, x.Quantity);
            InventoryMetrics.StockMovesCreated.Add(1);
            InventoryMetrics.StockMoveQuantity.Record((double)x.Quantity);
            var result = MoveDto(x);
            await transaction.CommitAsync(t);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<StockMoveBatchDto> CreateBatchAsync(StockMoveBatchRequest r, CancellationToken t)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.move.batch_create", ActivityKind.Internal);
        try
        {
            if (r.Lines is not { Count: > 0 and <= 100 }) throw Error("lines", "A batch requires between 1 and 100 movement lines.");
            if (r.Lines.Select(x => x.ProductId).Distinct().Count() != r.Lines.Count) throw Error("lines", "Each product may appear only once in a movement batch.");
            var requests = r.Lines.Select(x => new StockMoveRequest(r.Type, x.ProductId, x.Quantity, r.SourceLocationId, r.DestinationLocationId, r.BusinessDate, r.ReferenceDocumentType, r.ReferenceDocumentId, r.Notes)).ToList();
            await using var transaction = await transactions.BeginAsync(db, t);
            foreach (var request in requests) await ValidateMove(request, t);
            var moves = new List<StockMove>(requests.Count);
            foreach (var request in requests) { var move = await NewMove(request, t); moves.Add(move); db.Add(move); }
            await Save(t);
            foreach (var move in moves) await Audit("inventory.move.created", move.Id, MoveDto(move), t);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.move_type", r.Type.ToString());
            activity?.SetTag("erp.batch_count", moves.Count);

            InventoryLog.StockMoveBatchCreated(logger, moves.Count);
            InventoryMetrics.StockMovesCreated.Add(moves.Count);
            var result = new StockMoveBatchDto(moves.Select(MoveDto).ToList());
            await transaction.CommitAsync(t);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<StockMoveDto> CancelAsync(Guid id, string stamp, CancellationToken t)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.move.cancel", ActivityKind.Internal);
        try
        {
            await using var transaction = await transactions.BeginAsync(db, t);
            var x = await FindMove(id, t); Check(x.ConcurrencyStamp, stamp); if (x.State != StockMoveState.Draft) throw Error("state", "Only draft moves can be cancelled."); x.State = StockMoveState.Cancelled; x.ConcurrencyStamp = Stamp(); await Save(t); await Audit("inventory.move.cancelled", x.Id, MoveDto(x), t);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.move_id", x.Id.ToString());

            InventoryLog.StockMoveCancelled(logger, x.Id, User());
            InventoryMetrics.StockMovesCancelled.Add(1);
            var result = MoveDto(x);
            await transaction.CommitAsync(t);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<StockMoveDto> CompleteAsync(Guid id, CompleteMoveRequest r, CancellationToken t)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.move.complete", ActivityKind.Internal);
        try
        {
            if (string.IsNullOrWhiteSpace(r.IdempotencyKey) || r.IdempotencyKey.Length > 100) throw Error("idempotencyKey", "An idempotency key up to 100 characters is required.");
            await using var transaction = await transactions.BeginAsync(db, t);
            var existing = await db.StockMoves.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, t) ?? throw new KeyNotFoundException();
            if (existing.State == StockMoveState.Completed && existing.CompletionKey == r.IdempotencyKey.Trim())
            {
                var replay = MoveDto(existing);
                await transaction.CommitAsync(t);
                return replay;
            }
            Check(existing.ConcurrencyStamp, r.ConcurrencyStamp); if (existing.State != StockMoveState.Draft) throw Error("state", "Only draft moves can be completed.");
            var x = await db.StockMoves.SingleAsync(v => v.Id == id, t); var sourceType = await ValidateStoredMoveLocations(x, t); FulfillmentProgress? progress = null;
            if (x.ReferenceDocumentId is Guid documentId && x.ReferenceDocumentType is "PurchaseOrder" or "SalesOrder") { await LockDocument(x.ReferenceDocumentType, documentId, x.ProductId, t); progress = await ValidateFulfillment(x, documentId, t); }
            if (x.SourceLocationId is Guid source && sourceType == LocationType.Internal) { await Lock(x.ProductId, source, t); if (x.Type == StockMoveType.Delivery && x.ReferenceDocumentId is Guid orderId && x.ReferenceDocumentType == "SalesOrder") await ConsumeReservations(x, orderId, source, t); else { var balance = await BalanceAsync(x.ProductId, source, t); if (balance.Available < x.Quantity) throw Error("quantity", "Insufficient available stock."); } }
            x.State = StockMoveState.Completed; x.CompletionKey = r.IdempotencyKey.Trim(); x.CompletedAtUtc = clock.UtcNow; x.CompletedBy = User(); x.ConcurrencyStamp = Stamp(); await Save(t); AddEvent(x, progress, sourceType); await Audit("inventory.move.completed", x.Id, MoveDto(x), t);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.move_id", x.Id.ToString());
            activity?.SetTag("erp.move_type", x.Type.ToString());

            InventoryLog.StockMoveCompleted(logger, x.Id, User());
            InventoryMetrics.StockMovesCompleted.Add(1);
            var result = MoveDto(x);
            await transaction.CommitAsync(t);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<StockMoveDto> CorrectAsync(Guid id, CancellationToken t)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.move.correct", ActivityKind.Internal);
        try
        {
            await using var transaction = await transactions.BeginAsync(db, t);
            await LockCorrection(id, t);
            if (await db.StockMoves.AsNoTracking().SingleOrDefaultAsync(x => x.ReversesMoveId == id, t) is { } prior)
            {
                var replay = MoveDto(prior);
                await transaction.CommitAsync(t);
                return replay;
            }
            var original = await db.StockMoves.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, t) ?? throw new KeyNotFoundException();
            if (original.State != StockMoveState.Completed) throw Error("state", "Only completed moves can be corrected.");
            var reverse = new StockMove { Id = Guid.NewGuid(), TenantId = Tenant(), CompanyId = Company(), Number = await sequences.NextAsync(new("inventory.move", "MOVE-{yyyy}-", 7, DateOnly.FromDateTime(clock.UtcNow.UtcDateTime)), t), Type = ReverseType(original), State = StockMoveState.Draft, ProductId = original.ProductId, ProductSku = original.ProductSku, UnitCode = original.UnitCode, Quantity = original.Quantity, SourceLocationId = original.DestinationLocationId, DestinationLocationId = original.SourceLocationId, ReferenceDocumentType = "StockMove", ReferenceDocumentId = original.Id, BusinessDate = DateOnly.FromDateTime(clock.UtcNow.UtcDateTime), Notes = $"Compensating reversal of {original.Number}", ReversesMoveId = original.Id, CreatedAtUtc = clock.UtcNow, CreatedBy = User(), ConcurrencyStamp = Stamp() };
            db.StockMoves.Add(reverse);
            await Save(t);
            await Audit("inventory.move.correction_created", reverse.Id, MoveDto(reverse), t);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.move_id", original.Id.ToString());
            activity?.SetTag("erp.reversal_id", reverse.Id.ToString());

            InventoryLog.StockMoveCorrected(logger, original.Id, reverse.Id, User());
            InventoryMetrics.StockMovesCorrected.Add(1);
            var result = MoveDto(reverse);
            await transaction.CommitAsync(t);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    public async Task<StockBalanceDto> BalanceAsync(Guid productId, Guid locationId, CancellationToken t)
    {
        const string sql = """
            SELECT
                (SELECT COALESCE(SUM(CASE WHEN sm."DestinationLocationId" = @locationId THEN sm."Quantity" END), 0)
                 FROM "inventory"."stock_moves" sm
                 WHERE sm."ProductId" = @productId
                   AND sm."State" = 'Completed'
                   AND (sm."DestinationLocationId" = @locationId OR sm."SourceLocationId" = @locationId)
                   AND sm."TenantId" = @tenantId
                   AND sm."CompanyId" = @companyId) AS "Inbound",
                (SELECT COALESCE(SUM(CASE WHEN sm."SourceLocationId" = @locationId THEN sm."Quantity" END), 0)
                 FROM "inventory"."stock_moves" sm
                 WHERE sm."ProductId" = @productId
                   AND sm."State" = 'Completed'
                   AND (sm."DestinationLocationId" = @locationId OR sm."SourceLocationId" = @locationId)
                   AND sm."TenantId" = @tenantId
                   AND sm."CompanyId" = @companyId) AS "Outbound",
                (SELECT COALESCE(SUM(r."Quantity" - r."ConsumedQuantity"), 0)
                 FROM "inventory"."reservations" r
                 WHERE r."ProductId" = @productId
                   AND r."LocationId" = @locationId
                   AND r."State" = 'Active'
                   AND r."TenantId" = @tenantId
                   AND r."CompanyId" = @companyId) AS "Reserved"
            """;

        var tenantId = Tenant();
        var companyId = Company();
        var result = await db.Database.SqlQueryRaw<BalanceRawResult>(sql,
            new NpgsqlParameter("productId", productId),
            new NpgsqlParameter("locationId", locationId),
            new NpgsqlParameter("tenantId", tenantId),
            new NpgsqlParameter("companyId", companyId))
            .SingleAsync(t);

        var onHand = result.Inbound - result.Outbound;
        return new(productId, locationId, onHand, result.Reserved, onHand - result.Reserved);
    }

    private sealed record BalanceRawResult(decimal Inbound, decimal Outbound, decimal Reserved);

    public async Task<StockBalancePage> BalancesAsync(StockBalanceQuery q, CancellationToken t)
    {
        if (q.Page < 1 || q.PageSize is < 1 or > 100) throw Error("page", "Invalid paging parameters.");

        var tenantId = Tenant();
        var companyId = Company();

        // Build the WHERE clause dynamically based on filters
        var whereClauses = new List<string>
        {
            @"l.""Type"" = 'Internal'",
            @"l.""TenantId"" = @tenantId",
            @"l.""CompanyId"" = @companyId",
            @"w.""TenantId"" = @tenantId",
            @"w.""CompanyId"" = @companyId"
        };
        var parameters = new List<NpgsqlParameter>
        {
            new("tenantId", tenantId),
            new("companyId", companyId)
        };

        if (q.ProductId.HasValue)
        {
            whereClauses.Add(@"sm.""ProductId"" = @productId");
            parameters.Add(new("productId", q.ProductId.Value));
        }
        if (q.WarehouseId.HasValue)
        {
            whereClauses.Add(@"l.""WarehouseId"" = @warehouseId");
            parameters.Add(new("warehouseId", q.WarehouseId.Value));
        }
        if (q.LocationId.HasValue)
        {
            whereClauses.Add(@"l.""Id"" = @locationId");
            parameters.Add(new("locationId", q.LocationId.Value));
        }

        var whereSql = string.Join(" AND ", whereClauses);

        // Build ORDER BY clause - use column names from the final query result (balance_with_warehouse_totals)
        var sortColumn = q.Sort.ToLowerInvariant() switch
        {
            "sku" => "\"ProductSku\"",
            "location" => "\"LocationCode\"",
            "warehouse" => "\"WarehouseCode\"",
            "available" => "\"Available\"",
            _ => throw Error("sort", "Sort must be sku, location, warehouse, or available.")
        };
        var sortDirection = q.Descending ? "DESC" : "ASC";
        var orderBySql = $"\"{sortColumn.Trim('"')}\" {sortDirection}, \"ProductSku\" {sortDirection}";

        // Search filter - use column names from the final query result
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var searchParam = $"%{q.Search.Trim()}%";
            whereClauses.Add($@"(""ProductSku"" ILIKE @search OR ""LocationCode"" ILIKE @search OR ""LocationName"" ILIKE @search OR ""WarehouseCode"" ILIKE @search OR ""WarehouseName"" ILIKE @search)");
            parameters.Add(new("search", searchParam));
        }

        // IncludeZero filter
        if (!q.IncludeZero)
        {
            whereClauses.Add(@"(on_hand <> 0 OR reserved <> 0)");
        }

        // Build the complete query with CTEs
        var sql = $"""
            WITH internal_locations AS (
                SELECT l."Id" AS location_id, l."Code" AS location_code, l."Name" AS location_name,
                       l."WarehouseId", w."Id" AS warehouse_id, w."Code" AS warehouse_code, w."Name" AS warehouse_name
                FROM "inventory"."locations" l
                JOIN "inventory"."warehouses" w ON w."Id" = l."WarehouseId"
                WHERE l."Type" = 'Internal'
                  AND l."TenantId" = @tenantId
                  AND l."CompanyId" = @companyId
                  AND w."TenantId" = @tenantId
                  AND w."CompanyId" = @companyId
            ),
            move_aggregates AS (
                SELECT
                    sm."ProductId",
                    sm."ProductSku",
                    sm."UnitCode",
                    sm."DestinationLocationId" AS location_id,
                    SUM(sm."Quantity") AS inbound_qty,
                    0 AS outbound_qty
                FROM "inventory"."stock_moves" sm
                WHERE sm."State" = 'Completed'
                  AND sm."TenantId" = @tenantId
                  AND sm."CompanyId" = @companyId
                  AND sm."DestinationLocationId" IS NOT NULL
                GROUP BY sm."ProductId", sm."ProductSku", sm."UnitCode", sm."DestinationLocationId"
                UNION ALL
                SELECT
                    sm."ProductId",
                    sm."ProductSku",
                    sm."UnitCode",
                    sm."SourceLocationId" AS location_id,
                    0 AS inbound_qty,
                    SUM(sm."Quantity") AS outbound_qty
                FROM "inventory"."stock_moves" sm
                WHERE sm."State" = 'Completed'
                  AND sm."TenantId" = @tenantId
                  AND sm."CompanyId" = @companyId
                  AND sm."SourceLocationId" IS NOT NULL
                GROUP BY sm."ProductId", sm."ProductSku", sm."UnitCode", sm."SourceLocationId"
            ),
            move_totals AS (
                SELECT
                    "ProductId",
                    "ProductSku",
                    "UnitCode",
                    location_id,
                    SUM(inbound_qty) AS total_inbound,
                    SUM(outbound_qty) AS total_outbound
                FROM move_aggregates
                GROUP BY "ProductId", "ProductSku", "UnitCode", location_id
            ),
            reservation_totals AS (
                SELECT
                    r."ProductId",
                    r."LocationId" AS location_id,
                    SUM(r."Quantity" - r."ConsumedQuantity") AS reserved_qty
                FROM "inventory"."reservations" r
                WHERE r."State" = 'Active'
                  AND r."TenantId" = @tenantId
                  AND r."CompanyId" = @companyId
                GROUP BY r."ProductId", r."LocationId"
            ),
            balance_base AS (
                SELECT
                    il.location_id,
                    il.location_code,
                    il.location_name,
                    il.warehouse_id,
                    il.warehouse_code,
                    il.warehouse_name,
                    COALESCE(mt."ProductId", rt."ProductId") AS product_id,
                    COALESCE(mt."ProductSku", '') AS product_sku,
                    COALESCE(mt."UnitCode", '') AS unit_code,
                    COALESCE(mt.total_inbound, 0) - COALESCE(mt.total_outbound, 0) AS on_hand,
                    COALESCE(rt.reserved_qty, 0) AS reserved,
                    (COALESCE(mt.total_inbound, 0) - COALESCE(mt.total_outbound, 0)) - COALESCE(rt.reserved_qty, 0) AS available
                FROM internal_locations il
                LEFT JOIN move_totals mt ON mt.location_id = il.location_id
                LEFT JOIN reservation_totals rt ON rt.location_id = il.location_id AND rt."ProductId" = mt."ProductId"
                WHERE {whereSql}
            ),
            balance_with_warehouse_totals AS (
                SELECT
                    *,
                    SUM(on_hand) OVER (PARTITION BY product_id, warehouse_id) AS warehouse_on_hand,
                    SUM(reserved) OVER (PARTITION BY product_id, warehouse_id) AS warehouse_reserved,
                    SUM(available) OVER (PARTITION BY product_id, warehouse_id) AS warehouse_available,
                    COUNT(*) OVER () AS total_count
                FROM balance_base
            )
            SELECT
                product_id AS "ProductId",
                product_sku AS "ProductSku",
                unit_code AS "UnitCode",
                location_id AS "LocationId",
                location_code AS "LocationCode",
                location_name AS "LocationName",
                warehouse_id AS "WarehouseId",
                warehouse_code AS "WarehouseCode",
                warehouse_name AS "WarehouseName",
                on_hand AS "OnHand",
                reserved AS "Reserved",
                available AS "Available",
                warehouse_on_hand AS "WarehouseOnHand",
                warehouse_reserved AS "WarehouseReserved",
                warehouse_available AS "WarehouseAvailable",
                total_count AS "TotalCount"
            FROM balance_with_warehouse_totals
            ORDER BY {orderBySql}
            LIMIT @pageSize OFFSET @offset;
            """;

        parameters.Add(new("pageSize", q.PageSize));
        parameters.Add(new("offset", (q.Page - 1) * q.PageSize));

        var rows = await db.Database.SqlQueryRaw<StockBalanceRawRow>(sql, parameters.ToArray()).ToListAsync(t);

        var total = rows.Count > 0 ? (int)rows[0].TotalCount : 0;
        var items = rows.Select(r => new StockBalanceRowDto(
            r.ProductId, r.ProductSku, r.UnitCode,
            r.LocationId, r.LocationCode, r.LocationName,
            r.WarehouseId, r.WarehouseCode, r.WarehouseName,
            r.OnHand, r.Reserved, r.Available,
            r.WarehouseOnHand, r.WarehouseReserved, r.WarehouseAvailable
        )).ToList();

        return new(q.Page, q.PageSize, total, items);
    }

    private sealed record StockBalanceRawRow(
        Guid ProductId,
        string ProductSku,
        string UnitCode,
        Guid LocationId,
        string LocationCode,
        string LocationName,
        Guid WarehouseId,
        string WarehouseCode,
        string WarehouseName,
        decimal OnHand,
        decimal Reserved,
        decimal Available,
        decimal WarehouseOnHand,
        decimal WarehouseReserved,
        decimal WarehouseAvailable,
        long TotalCount
    );
    public async Task<ReservationPage> ReservationsAsync(ReservationQuery q, CancellationToken t) { if (q.Page < 1 || q.PageSize is < 1 or > 100) throw Error("page", "Invalid paging parameters."); var query = db.Reservations.AsNoTracking().AsQueryable(); if (q.State is not null) query = query.Where(x => x.State == q.State); if (q.ProductId is not null) query = query.Where(x => x.ProductId == q.ProductId); if (q.LocationId is not null) query = query.Where(x => x.LocationId == q.LocationId); if (q.ReferenceDocumentId is not null) query = query.Where(x => x.ReferenceDocumentId == q.ReferenceDocumentId); var total = await query.CountAsync(t); var rows = await query.OrderByDescending(x => x.CreatedAtUtc).Skip((q.Page - 1) * q.PageSize).Take(q.PageSize).ToListAsync(t); return new(q.Page, q.PageSize, total, rows.Select(ReservationDtoOf).ToList()); }
    public async Task<ReservationDto?> ReservationAsync(Guid id, CancellationToken t) => (await db.Reservations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, t)) is { } x ? ReservationDtoOf(x) : null;
    public async Task<ReservationDto> ReserveAsync(ReserveStockRequest r, CancellationToken t)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.reserve", ActivityKind.Internal);
        try
        {
            if (r.Quantity <= 0) throw Error("quantity", "Quantity must be greater than zero.");
            ValidateKey(r.IdempotencyKey);
            await using var transaction = await transactions.BeginAsync(db, t);
            await Product(r.ProductId, t);
            await InternalLocation(r.LocationId, t);
            if (!string.Equals(r.ReferenceDocumentType, "SalesOrder", StringComparison.OrdinalIgnoreCase) || r.ReferenceDocumentId is not Guid orderId) throw Error("referenceDocumentId", "Reservations must reference a confirmed sales order.");
            var order = await sales.FindAsync(orderId, t);
            if (order is null || order.State is not ("Confirmed" or "PartiallyFulfilled")) throw Error("referenceDocumentId", "A confirmed sales order is required.");
            ValidateDocumentLine(order.Lines.Select(x => (x.ProductId, x.UnitCode, x.Quantity)), r.ProductId, r.Quantity);
            var key = r.IdempotencyKey.Trim();
            await LockReservationKey(key, t);
            if (await db.Reservations.AsNoTracking().SingleOrDefaultAsync(x => x.IdempotencyKey == key, t) is { } prior)
            {
                if (prior.ProductId != r.ProductId || prior.LocationId != r.LocationId || prior.Quantity != r.Quantity || prior.ReferenceDocumentType != "SalesOrder" || prior.ReferenceDocumentId != orderId) throw Error("idempotencyKey", "The idempotency key has already been used for a different reservation request.");
                var replay = ReservationDtoOf(prior);
                await transaction.CommitAsync(t);
                return replay;
            }
            await LockDocument("SalesOrder", orderId, r.ProductId, t);
            await Lock(r.ProductId, r.LocationId, t);
            var fulfilled = await db.StockMoves.Where(x => x.ReferenceDocumentType == "SalesOrder" && x.ReferenceDocumentId == orderId && x.ProductId == r.ProductId && x.Type == StockMoveType.Delivery && x.State == StockMoveState.Completed).SumAsync(x => (decimal?)x.Quantity, t) ?? 0;
            var activeForOrder = await db.Reservations.Where(x => x.ReferenceDocumentId == orderId && x.ProductId == r.ProductId && x.State == ReservationState.Active).SumAsync(x => (decimal?)(x.Quantity - x.ConsumedQuantity), t) ?? 0;
            var ordered = order.Lines.Where(x => x.ProductId == r.ProductId).Sum(x => x.Quantity);
            if (fulfilled + activeForOrder + r.Quantity > ordered) throw Error("quantity", "Reservation exceeds the remaining sales-order quantity.");
            var balance = await BalanceAsync(r.ProductId, r.LocationId, t);
            if (balance.Available < r.Quantity) throw Error("quantity", "Reservation exceeds available stock.");
            var x = new StockReservation { Id = Guid.NewGuid(), TenantId = Tenant(), CompanyId = Company(), ProductId = r.ProductId, LocationId = r.LocationId, Quantity = r.Quantity, State = ReservationState.Active, IdempotencyKey = key, ReferenceDocumentType = "SalesOrder", ReferenceDocumentId = orderId, CreatedAtUtc = clock.UtcNow, ConcurrencyStamp = Stamp() };
            db.Add(x);
            await Save(t);
            outbox.Add(new StockReservedEvent(Guid.NewGuid(), clock.UtcNow, x.Id, x.ProductId, x.LocationId, x.Quantity));
            await Audit("inventory.stock.reserved", x.Id, ReservationDtoOf(x), t);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.reservation_id", x.Id.ToString());
            activity?.SetTag("erp.product_id", x.ProductId.ToString());
            activity?.SetTag("erp.location_id", x.LocationId.ToString());
            activity?.SetTag("erp.quantity", x.Quantity);

            InventoryLog.StockReserved(logger, x.Id, x.ProductId, x.LocationId, x.Quantity);
            InventoryMetrics.StockReserved.Add(1);
            InventoryMetrics.ReservationQuantity.Record((double)x.Quantity);
            var result = ReservationDtoOf(x);
            await transaction.CommitAsync(t);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    private async Task<ReservationDto> ReserveForProductionAsync(Guid workOrderId,
        ProductionMaterialIssue requirement, Guid locationId, CancellationToken cancellationToken)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.production.reserve", ActivityKind.Internal);
        try
        {
            var key = $"mfg-{workOrderId:N}-reserve-{requirement.ProductId:N}";
            await using var transaction = await transactions.BeginAsync(db, cancellationToken);
            await Product(requirement.ProductId, cancellationToken);
            await InternalLocation(locationId, cancellationToken);
            await LockReservationKey(key, cancellationToken);

            if (await db.Reservations.AsNoTracking().SingleOrDefaultAsync(x => x.IdempotencyKey == key,
                    cancellationToken) is { } prior)
            {
                if (prior.ProductId != requirement.ProductId || prior.LocationId != locationId ||
                    prior.Quantity != requirement.Quantity || prior.ReferenceDocumentType != "ManufacturingWorkOrder" ||
                    prior.ReferenceDocumentId != workOrderId)
                    throw Error("idempotencyKey", "The production reservation key has already been used for a different request.");
                var replay = ReservationDtoOf(prior);
                await transaction.CommitAsync(cancellationToken);
                return replay;
            }

            await Lock(requirement.ProductId, locationId, cancellationToken);
            var balance = await BalanceAsync(requirement.ProductId, locationId, cancellationToken);
            if (balance.Available < requirement.Quantity)
                throw Error("quantity", "Production reservation exceeds available stock.");

            var reservation = new StockReservation
            {
                Id = Guid.NewGuid(),
                TenantId = Tenant(),
                CompanyId = Company(),
                ProductId = requirement.ProductId,
                LocationId = locationId,
                Quantity = requirement.Quantity,
                State = ReservationState.Active,
                IdempotencyKey = key,
                ReferenceDocumentType = "ManufacturingWorkOrder",
                ReferenceDocumentId = workOrderId,
                CreatedAtUtc = clock.UtcNow,
                ConcurrencyStamp = Stamp()
            };
            db.Reservations.Add(reservation);
            await Save(cancellationToken);
            outbox.Add(new StockReservedEvent(Guid.NewGuid(), clock.UtcNow, reservation.Id,
                reservation.ProductId, reservation.LocationId, reservation.Quantity));
            await Audit("inventory.stock.reserved", reservation.Id, ReservationDtoOf(reservation), cancellationToken);
            var result = ReservationDtoOf(reservation);
            await transaction.CommitAsync(cancellationToken);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.work_order_id", workOrderId.ToString());
            activity?.SetTag("erp.reservation_id", reservation.Id.ToString());
            activity?.SetTag("erp.product_id", reservation.ProductId.ToString());
            activity?.SetTag("erp.location_id", reservation.LocationId.ToString());
            activity?.SetTag("erp.quantity", reservation.Quantity);

            InventoryLog.ProductionMaterialsReserved(logger, workOrderId, 1);
            InventoryMetrics.ProductionMaterialsReserved.Add(1);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }

    public async Task<ReservationDto> ReleaseAsync(Guid id, ReservationActionRequest r, CancellationToken t)
    {
        using var activity = ActivitySources.Inventory.StartActivity("inventory.reservation.release", ActivityKind.Internal);
        try
        {
            ValidateKey(r.IdempotencyKey);
            await using var transaction = await transactions.BeginAsync(db, t);
            var existing = await db.Reservations.AsNoTracking().SingleOrDefaultAsync(v => v.Id == id, t) ?? throw new KeyNotFoundException();
            if (existing.State == ReservationState.Released && existing.ReleaseKey == r.IdempotencyKey.Trim())
            {
                var replay = ReservationDtoOf(existing);
                await transaction.CommitAsync(t);
                return replay;
            }
            Check(existing.ConcurrencyStamp, r.ConcurrencyStamp); if (existing.State != ReservationState.Active) throw Error("state", "Only active reservations can be released.");
            await Lock(existing.ProductId, existing.LocationId, t);
            var x = await db.Reservations.SingleAsync(v => v.Id == id, t);
            await db.Entry(x).ReloadAsync(t);
            if (x.State == ReservationState.Released && x.ReleaseKey == r.IdempotencyKey.Trim())
            {
                var replay = ReservationDtoOf(x);
                await transaction.CommitAsync(t);
                return replay;
            }
            Check(x.ConcurrencyStamp, r.ConcurrencyStamp); if (x.State != ReservationState.Active) throw Error("state", "Only active reservations can be released.");
            x.State = ReservationState.Released; x.ReleaseKey = r.IdempotencyKey.Trim(); x.ReleasedAtUtc = clock.UtcNow; x.ConcurrencyStamp = Stamp(); await Save(t); outbox.Add(new StockReservationReleasedEvent(Guid.NewGuid(), clock.UtcNow, x.Id, x.Quantity - x.ConsumedQuantity)); await Audit("inventory.stock.released", x.Id, ReservationDtoOf(x), t);

            activity?.SetTag("erp.tenant_id", Tenant().ToString());
            activity?.SetTag("erp.company_id", Company().ToString());
            activity?.SetTag("erp.reservation_id", x.Id.ToString());

            InventoryLog.StockReservationReleased(logger, x.Id, User());
            InventoryMetrics.StockReservationsReleased.Add(1);
            var result = ReservationDtoOf(x);
            await transaction.CommitAsync(t);
            return result;
        }
        catch (Exception ex)
        {
            activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
            throw;
        }
    }
    private async Task ValidateMove(StockMoveRequest r, CancellationToken t) { if (r.Quantity <= 0) throw Error("quantity", "Quantity must be greater than zero."); if (r.BusinessDate == default) throw Error("businessDate", "Business date is required."); if (r.ReversesMoveId is not null) throw Error("reversesMoveId", "Corrections must be created through the correction endpoint."); await Product(r.ProductId, t); var sourceType = await LocationTypeOf(r.SourceLocationId, t); var destinationType = await LocationTypeOf(r.DestinationLocationId, t); ValidateLocationMatrix(r.Type, sourceType, destinationType); if (r.ReferenceDocumentId is Guid doc && string.Equals(r.ReferenceDocumentType, "PurchaseOrder", StringComparison.OrdinalIgnoreCase)) { if (r.Type != StockMoveType.Receipt) throw Error("type", "Purchase orders can only be fulfilled by receipts."); if (sourceType != LocationType.Supplier) throw Error("sourceLocationId", "Purchase-order receipts must originate at a supplier location."); var po = await purchasing.FindAsync(doc, t); if (po is null || po.State is not ("Confirmed" or "PartiallyReceived")) throw Error("referenceDocumentId", "A confirmed purchase order is required."); ValidateDocumentLine(po.Lines.Select(x => (x.ProductId, x.UnitCode, x.Quantity)), r.ProductId, r.Quantity); } if (r.ReferenceDocumentId is Guid so && string.Equals(r.ReferenceDocumentType, "SalesOrder", StringComparison.OrdinalIgnoreCase)) { if (r.Type != StockMoveType.Delivery) throw Error("type", "Sales orders can only be fulfilled by deliveries."); if (destinationType != LocationType.Customer) throw Error("destinationLocationId", "Sales-order deliveries must terminate at a customer location."); var order = await sales.FindAsync(so, t); if (order is null || order.State is not ("Confirmed" or "PartiallyFulfilled")) throw Error("referenceDocumentId", "A confirmed sales order is required."); ValidateDocumentLine(order.Lines.Select(x => (x.ProductId, x.UnitCode, x.Quantity)), r.ProductId, r.Quantity); } }
    private async Task<LocationType?> ValidateStoredMoveLocations(StockMove move, CancellationToken t)
    {
        var sourceType = await LocationTypeOf(move.SourceLocationId, t);
        var destinationType = await LocationTypeOf(move.DestinationLocationId, t);
        if (move.ReversesMoveId is Guid originalId)
        {
            var original = await db.StockMoves.AsNoTracking().SingleOrDefaultAsync(x => x.Id == originalId && x.State == StockMoveState.Completed, t) ?? throw Error("reversesMoveId", "The completed movement being corrected was not found.");
            if (move.ReferenceDocumentType != "StockMove" || move.ReferenceDocumentId != original.Id || move.ProductId != original.ProductId || move.Quantity != original.Quantity || move.SourceLocationId != original.DestinationLocationId || move.DestinationLocationId != original.SourceLocationId || move.Type != ReverseType(original)) throw Error("reversesMoveId", "The correction no longer matches its original movement.");
            return sourceType;
        }
        ValidateLocationMatrix(move.Type, sourceType, destinationType);
        return sourceType;
    }
    private async Task<LocationType?> LocationTypeOf(Guid? id, CancellationToken t)
    {
        if (id is null) return null;
        var location = await db.Locations.AsNoTracking().Where(x => x.Id == id.Value && x.IsActive).Select(x => new { x.Type }).SingleOrDefaultAsync(t);
        return location?.Type ?? throw Error("locationId", "An active location in the current company is required.");
    }
    private static void ValidateLocationMatrix(StockMoveType moveType, LocationType? sourceType, LocationType? destinationType)
    {
        var valid = moveType switch
        {
            StockMoveType.Receipt => sourceType is LocationType.Supplier or LocationType.InventoryGain && destinationType == LocationType.Internal,
            StockMoveType.Delivery => sourceType == LocationType.Internal && destinationType is LocationType.Customer or LocationType.InventoryLoss,
            StockMoveType.Transfer => sourceType == LocationType.Internal && destinationType == LocationType.Internal,
            StockMoveType.Adjustment => sourceType == LocationType.InventoryGain && destinationType == LocationType.Internal || sourceType == LocationType.Internal && destinationType == LocationType.InventoryLoss,
            _ => false
        };
        if (!valid) throw Error("locations", "Move locations do not match the permitted source and destination types.");
    }
    private async Task Product(Guid id, CancellationToken t) { var p = await products.FindAsync(id, t); if (p is null || p.IsArchived || !p.TracksInventory) throw Error("productId", "An active inventory-tracked product is required."); }
    private async Task<StockMove> NewMove(StockMoveRequest r, CancellationToken t) { var p = await products.FindAsync(r.ProductId, t) ?? throw Error("productId", "Product was not found."); return new() { Id = Guid.NewGuid(), TenantId = Tenant(), CompanyId = Company(), Number = await sequences.NextAsync(new("inventory.move", "MOVE-{yyyy}-", 7, r.BusinessDate), t), Type = r.Type, State = StockMoveState.Draft, ProductId = p.Id, ProductSku = p.Sku, UnitCode = p.SalesUnitCode, Quantity = r.Quantity, SourceLocationId = r.SourceLocationId, DestinationLocationId = r.DestinationLocationId, ReferenceDocumentType = CanonicalDocumentType(r.ReferenceDocumentType), ReferenceDocumentId = r.ReferenceDocumentId, BusinessDate = r.BusinessDate, Notes = Clean(r.Notes), ReversesMoveId = r.ReversesMoveId, CreatedAtUtc = clock.UtcNow, CreatedBy = User(), ConcurrencyStamp = Stamp() }; }
    private async Task InternalLocation(Guid id, CancellationToken t) { if (!await db.Locations.AnyAsync(x => x.Id == id && x.IsActive && x.Type == LocationType.Internal, t)) throw Error("locationId", "An active internal location is required."); }
    private async Task ConsumeReservations(StockMove move, Guid orderId, Guid locationId, CancellationToken t)
    {
        var balance = await BalanceAsync(move.ProductId, locationId, t);
        if (balance.OnHand < move.Quantity) throw Error("quantity", "Insufficient on-hand stock.");
        var reservations = await db.Reservations.Where(x => x.ProductId == move.ProductId && x.LocationId == locationId && x.ReferenceDocumentId == orderId && x.ReferenceDocumentType == "SalesOrder" && x.State == ReservationState.Active).OrderBy(x => x.CreatedAtUtc).ToListAsync(t);
        if (reservations.Sum(x => x.Quantity - x.ConsumedQuantity) < move.Quantity) throw Error("quantity", "Delivery exceeds stock reserved for this sales order.");
        var remaining = move.Quantity;
        foreach (var reservation in reservations)
        {
            var consumed = Math.Min(remaining, reservation.Quantity - reservation.ConsumedQuantity);
            if (consumed <= 0) continue;
            reservation.ConsumedQuantity += consumed;
            reservation.ConcurrencyStamp = Stamp();
            remaining -= consumed;
            if (reservation.ConsumedQuantity == reservation.Quantity) { reservation.State = ReservationState.Consumed; reservation.ConsumedAtUtc = clock.UtcNow; }
            outbox.Add(new StockReservationConsumedEvent(Guid.NewGuid(), clock.UtcNow, reservation.Id, move.Id, consumed));
            if (remaining == 0) break;
        }
    }
    private async Task<FulfillmentProgress> ValidateFulfillment(StockMove move, Guid documentId, CancellationToken t)
    {
        decimal ordered;
        if (move.ReferenceDocumentType == "PurchaseOrder")
        {
            var document = await purchasing.FindAsync(documentId, t) ?? throw Error("referenceDocumentId", "Purchase order was not found.");
            ordered = document.Lines.Where(x => x.ProductId == move.ProductId).Sum(x => x.Quantity);
        }
        else
        {
            var document = await sales.FindAsync(documentId, t) ?? throw Error("referenceDocumentId", "Sales order was not found.");
            ordered = document.Lines.Where(x => x.ProductId == move.ProductId).Sum(x => x.Quantity);
        }
        var fulfilled = await db.StockMoves.Where(x => x.Id != move.Id && x.ReferenceDocumentType == move.ReferenceDocumentType && x.ReferenceDocumentId == documentId && x.ProductId == move.ProductId && x.Type == move.Type && x.State == StockMoveState.Completed).SumAsync(x => (decimal?)x.Quantity, t) ?? 0;
        if (ordered <= 0 || fulfilled + move.Quantity > ordered) throw Error("quantity", "Movement exceeds the remaining source-document quantity.");
        return new(ordered, fulfilled + move.Quantity);
    }
    private static void ValidateDocumentLine(IEnumerable<(Guid ProductId, string UnitCode, decimal Quantity)> lines, Guid productId, decimal quantity)
    {
        var ordered = lines.Where(x => x.ProductId == productId).Sum(x => x.Quantity);
        if (ordered <= 0) throw Error("productId", "Product is not present on the source document.");
        if (quantity > ordered) throw Error("quantity", "Movement exceeds the ordered quantity.");
    }
    private Task<int> Lock(Guid p, Guid l, CancellationToken t) => db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({Tenant() + ":" + Company() + ":" + p + ":" + l}, 0))", t);
    private Task<int> LockDocument(string type, Guid documentId, Guid productId, CancellationToken t) => db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({Tenant() + ":" + Company() + ":" + type + ":" + documentId + ":" + productId}, 0))", t);
    private Task<int> LockReservationKey(string key, CancellationToken t) => db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({Tenant() + ":" + Company() + ":ReservationKey:" + key}, 0))", t);
    private Task<int> LockCorrection(Guid moveId, CancellationToken t) => db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({Tenant() + ":" + Company() + ":StockMoveCorrection:" + moveId}, 0))", t);
    private static StockMoveType ReverseType(StockMove original) => original.Type switch { StockMoveType.Receipt => StockMoveType.Delivery, StockMoveType.Delivery => StockMoveType.Receipt, StockMoveType.Transfer => StockMoveType.Transfer, _ => StockMoveType.Adjustment };
    private void AddEvent(StockMove x, FulfillmentProgress? progress, LocationType? sourceType) { var now = clock.UtcNow; switch (x.Type) { case StockMoveType.Receipt: outbox.Add(new GoodsReceivedEvent(Guid.NewGuid(), now, x.Id, x.ProductId, x.DestinationLocationId!.Value, x.Quantity, x.ReferenceDocumentType == "PurchaseOrder" ? x.ReferenceDocumentId : null)); if (x.ReferenceDocumentId is Guid po && progress is not null) outbox.Add(new PurchaseOrderFulfillmentProgressEvent(Guid.NewGuid(), now, po, x.ProductId, progress.Ordered, progress.Fulfilled, progress.Ordered == progress.Fulfilled)); break; case StockMoveType.Delivery: outbox.Add(new ShipmentCompletedEvent(Guid.NewGuid(), now, x.Id, x.ProductId, x.SourceLocationId!.Value, x.Quantity, x.ReferenceDocumentType == "SalesOrder" ? x.ReferenceDocumentId : null)); if (x.ReferenceDocumentId is Guid so && progress is not null) outbox.Add(new SalesOrderFulfillmentProgressEvent(Guid.NewGuid(), now, so, x.ProductId, progress.Ordered, progress.Fulfilled, progress.Ordered == progress.Fulfilled)); break; case StockMoveType.Transfer: outbox.Add(new TransferCompletedEvent(Guid.NewGuid(), now, x.Id, x.ProductId, x.SourceLocationId!.Value, x.DestinationLocationId!.Value, x.Quantity)); break; default: outbox.Add(new StockAdjustedEvent(Guid.NewGuid(), now, x.Id, x.ProductId, sourceType == LocationType.Internal ? -x.Quantity : x.Quantity)); break; } }
    private async Task<StockMove> FindMove(Guid id, CancellationToken t) => await db.StockMoves.SingleOrDefaultAsync(x => x.Id == id, t) ?? throw new KeyNotFoundException(); private async Task Save(CancellationToken t) { try { await db.SaveChangesAsync(t); } catch (DbUpdateConcurrencyException) { throw new InventoryConcurrencyException(); } }
    private async Task Audit(string action, Guid id, object value, CancellationToken t) { audit.Append(new(action, value.GetType().Name, id.ToString(), null, null, JsonSerializer.Serialize(value))); await audit.FlushAsync(t); }
    private Guid Tenant() => tenant.TenantId?.Value ?? throw new InvalidOperationException("An active tenant is required."); private Guid Company() => company.CompanyId?.Value ?? throw new InvalidOperationException("An active company is required."); private Guid? User() => Guid.TryParse(http.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
    private static void ValidateText(string? code, string? name, string? stamp, bool update) { var e = new Dictionary<string, string[]>(); if (string.IsNullOrWhiteSpace(code) || code.Length > 50) e["code"] = ["Code is required and limited to 50 characters."]; if (string.IsNullOrWhiteSpace(name) || name.Length > 200) e["name"] = ["Name is required and limited to 200 characters."]; if (update && string.IsNullOrWhiteSpace(stamp)) e["concurrencyStamp"] = ["Concurrency stamp is required."]; if (e.Count > 0) throw new InventoryValidationException(e); }
    private static void Check(string actual, string supplied) { if (!StringComparer.Ordinal.Equals(actual, supplied)) throw new InventoryConcurrencyException(); }
    private static void ValidateKey(string key) { if (string.IsNullOrWhiteSpace(key) || key.Length > 100) throw Error("idempotencyKey", "An idempotency key up to 100 characters is required."); }
    private static string Stamp() => Guid.NewGuid().ToString("N"); private static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim(); private static string? CanonicalDocumentType(string? value) => value?.Trim().ToUpperInvariant() switch { "PURCHASEORDER" => "PurchaseOrder", "SALESORDER" => "SalesOrder", _ => Clean(value) }; private static InventoryValidationException Error(string k, string m) => new(new Dictionary<string, string[]> { { k, [m] } });
    private sealed record FulfillmentProgress(decimal Ordered, decimal Fulfilled);
    private static WarehouseDto WarehouseDtoOf(Warehouse x) => new(x.Id, x.Code, x.Name, x.IsActive, x.ConcurrencyStamp); private static LocationDto LocationDtoOf(StockLocation x) => new(x.Id, x.WarehouseId, x.Code, x.Name, x.Type, x.IsActive, x.ConcurrencyStamp); private static StockMoveDto MoveDto(StockMove x) => new(x.Id, x.Number, x.Type, x.State, x.ProductId, x.ProductSku, x.UnitCode, x.Quantity, x.SourceLocationId, x.DestinationLocationId, x.ReferenceDocumentType, x.ReferenceDocumentId, x.BusinessDate, x.Notes, x.ReversesMoveId, x.CreatedAtUtc, x.CompletedAtUtc, x.ConcurrencyStamp); private static ReservationDto ReservationDtoOf(StockReservation x) => new(x.Id, x.ProductId, x.LocationId, x.Quantity, x.ConsumedQuantity, x.Quantity - x.ConsumedQuantity, x.State, x.IdempotencyKey, x.ReferenceDocumentType, x.ReferenceDocumentId, x.CreatedAtUtc, x.ReleasedAtUtc, x.ConsumedAtUtc, x.ConcurrencyStamp);
}
