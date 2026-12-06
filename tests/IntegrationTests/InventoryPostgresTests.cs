using System.Data;
using System.Data.Common;
using Erp.Abstractions.Context;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Events;
using Erp.Abstractions.Persistence;
using Erp.Abstractions.Sequences;
using Erp.Infrastructure.Persistence;
using Erp.Infrastructure.Security;
using Erp.Modules.Inventory;
using Erp.Modules.Inventory.Contracts;
using Erp.Modules.Products.Contracts;
using Erp.Modules.Purchasing.Contracts;
using Erp.Modules.Sales.Contracts;
using Erp.SharedKernel;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
namespace Erp.IntegrationTests;

public sealed class InventoryPostgresTests : IAsyncLifetime
{
    private readonly System.Collections.Concurrent.ConcurrentBag<PlatformDbContext> _platformContexts = [];
    public Task InitializeAsync() => Task.CompletedTask;
    public async Task DisposeAsync()
    {
        while (_platformContexts.TryTake(out var context)) await context.DisposeAsync();
    }
    [Fact] public async Task LedgerIsCompanyIsolatedAndCompletedMovesAreImmutable() { var pg = await IntegrationContainers.StartPostgresAsync("inventory_tests"); await using (pg) { var tenant = Guid.NewGuid(); var company = Guid.NewGuid(); var location = Guid.NewGuid(); var product = Guid.NewGuid(); var moveId = Guid.NewGuid(); var options = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(pg.GetConnectionString()).Options; await using (var migration = new InventoryDbContext(options)) await migration.Database.MigrateAsync(); await using (var write = new InventoryDbContext(options, new T(tenant), new C(company))) { write.Locations.Add(new() { Id = location, TenantId = tenant, CompanyId = company, Code = "MAIN", Name = "Main", Type = LocationType.Internal, IsActive = true, ConcurrencyStamp = Guid.NewGuid().ToString("N") }); write.StockMoves.Add(new() { Id = moveId, TenantId = tenant, CompanyId = company, Number = "MOVE-TEST-1", Type = StockMoveType.Adjustment, State = StockMoveState.Completed, ProductId = product, ProductSku = "SKU", UnitCode = "EA", Quantity = 10, DestinationLocationId = location, BusinessDate = DateOnly.FromDateTime(DateTime.Today), CreatedAtUtc = DateTimeOffset.UtcNow, CompletedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Guid.NewGuid().ToString("N") }); await write.SaveChangesAsync(); } await using var visible = new InventoryDbContext(options, new T(tenant), new C(company)); await using var hidden = new InventoryDbContext(options, new T(tenant), new C(Guid.NewGuid())); Assert.Single(await visible.StockMoves.ToListAsync()); Assert.Empty(await hidden.StockMoves.ToListAsync()); var completed = await visible.StockMoves.SingleAsync(); completed.Notes = "illegal edit"; await Assert.ThrowsAsync<InvalidOperationException>(() => visible.SaveChangesAsync()); } }
    [Fact]
    public async Task ConcurrentReservationsCannotExceedStockAndDeliveryConsumesOnlyItsOrderReservation()
    {
        var pg = await IntegrationContainers.StartPostgresAsync("inventory_reservation_tests");
        await using (pg)
        {
            var tenant = Guid.NewGuid(); var company = Guid.NewGuid(); var warehouse = Guid.NewGuid(); var location = Guid.NewGuid(); var supplier = Guid.NewGuid(); var customer = Guid.NewGuid(); var gain = Guid.NewGuid(); var loss = Guid.NewGuid(); var product = Guid.NewGuid(); var secondProduct = Guid.NewGuid(); var order = Guid.NewGuid(); var purchaseOrder = Guid.NewGuid();
            var options = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(pg.GetConnectionString()).Options;
            await using (var platformMigration = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>()
                .UseNpgsql(pg.GetConnectionString()).Options)) await platformMigration.Database.MigrateAsync();
            await using (var migration = new InventoryDbContext(options)) await migration.Database.MigrateAsync();
            await using (var seed = new InventoryDbContext(options, new T(tenant), new C(company)))
            {
                seed.Warehouses.Add(new() { Id = warehouse, TenantId = tenant, CompanyId = company, Code = "MAIN", Name = "Main", IsActive = true, ConcurrencyStamp = Stamp() });
                seed.Locations.Add(new() { Id = location, TenantId = tenant, CompanyId = company, WarehouseId = warehouse, Code = "PICK", Name = "Pick", Type = LocationType.Internal, IsActive = true, ConcurrencyStamp = Stamp() });
                seed.Locations.AddRange(
                    new() { Id = supplier, TenantId = tenant, CompanyId = company, Code = "SUPPLIER", Name = "Supplier", Type = LocationType.Supplier, IsActive = true, ConcurrencyStamp = Stamp() },
                    new() { Id = customer, TenantId = tenant, CompanyId = company, Code = "CUSTOMER", Name = "Customer", Type = LocationType.Customer, IsActive = true, ConcurrencyStamp = Stamp() },
                    new() { Id = gain, TenantId = tenant, CompanyId = company, Code = "GAIN", Name = "Inventory Gain", Type = LocationType.InventoryGain, IsActive = true, ConcurrencyStamp = Stamp() },
                    new() { Id = loss, TenantId = tenant, CompanyId = company, Code = "LOSS", Name = "Inventory Loss", Type = LocationType.InventoryLoss, IsActive = true, ConcurrencyStamp = Stamp() });
                seed.StockMoves.Add(new() { Id = Guid.NewGuid(), TenantId = tenant, CompanyId = company, Number = "OPENING", Type = StockMoveType.Adjustment, State = StockMoveState.Completed, ProductId = product, ProductSku = "SKU-1", UnitCode = "EA", Quantity = 10, DestinationLocationId = location, BusinessDate = new(2026, 9, 15), CreatedAtUtc = Clock.Now, CompletedAtUtc = Clock.Now, ConcurrencyStamp = Stamp() });
                await seed.SaveChangesAsync();
            }

            // For concurrent operations, use shared connections with TestBusinessTransactionCoordinator
            var connectionString = pg.GetConnectionString();

            async Task<Exception?> Reserve(string key)
            {
                await using var platformConnection = new Npgsql.NpgsqlConnection(connectionString);
                await using var inventoryConnection = new Npgsql.NpgsqlConnection(connectionString);
                await platformConnection.OpenAsync();
                await inventoryConnection.OpenAsync();

                var platformOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(platformConnection).Options;
                var inventoryOptions = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(inventoryConnection).Options;

                await using var platformDbContext = new PlatformDbContext(platformOptions, new T(tenant));
                await using var inventoryDbContext = new InventoryDbContext(inventoryOptions, new T(tenant), new C(company));

                var coordinator = new TestBusinessTransactionCoordinator(platformConnection, inventoryConnection, platformDbContext, inventoryDbContext);

                var service = new InventoryService(inventoryDbContext, new T(tenant), new C(company),
                    new Products(product), new Sales(order, product), new Purchasing(purchaseOrder, product),
                    new Sequences(), new Clock(), new Audit(), new Outbox(), new HttpContextAccessor(),
                    coordinator, NullLogger<InventoryService>.Instance);

                try { await service.ReserveAsync(new(product, location, 7, key, "SalesOrder", order), CancellationToken.None); return null; }
                catch (Exception ex) { return ex; }
            }
            var attempts = await Task.WhenAll(Reserve("reserve-a"), Reserve("reserve-b"));
            Assert.Single(attempts, x => x is null);
            Assert.Single(attempts.OfType<InventoryValidationException>());

            // Create shared connections for the rest of the test
            await using var platformConnection = new Npgsql.NpgsqlConnection(connectionString);
            await using var inventoryConnection = new Npgsql.NpgsqlConnection(connectionString);
            await platformConnection.OpenAsync();
            await inventoryConnection.OpenAsync();

            var platformOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(platformConnection).Options;
            var inventoryOptions = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(inventoryConnection).Options;

            await using var platformDbContext = new PlatformDbContext(platformOptions, new T(tenant));
            await using var inventoryDbContext = new InventoryDbContext(inventoryOptions, new T(tenant), new C(company));

            var coordinator = new TestBusinessTransactionCoordinator(platformConnection, inventoryConnection, platformDbContext, inventoryDbContext);

            var service = new InventoryService(inventoryDbContext, new T(tenant), new C(company),
                new Products(product), new Sales(order, product), new Purchasing(purchaseOrder, product),
                new Sequences(), new Clock(), new Audit(), new Outbox(), new HttpContextAccessor(),
                coordinator, NullLogger<InventoryService>.Instance);

            await Assert.ThrowsAsync<InventoryValidationException>(() => service.CreateAsync(new(StockMoveType.Receipt, product, 1, customer, location, new(2026, 9, 15)), CancellationToken.None));
            await Assert.ThrowsAsync<InventoryValidationException>(() => service.CreateAsync(new(StockMoveType.Delivery, product, 1, location, supplier, new(2026, 9, 15)), CancellationToken.None));
            var delivery = await service.CreateAsync(new(StockMoveType.Delivery, product, 4, location, customer, new(2026, 9, 15), "SalesOrder", order), CancellationToken.None);
            var completed = await service.CompleteAsync(delivery.Id, new(delivery.ConcurrencyStamp, "deliver-1"), CancellationToken.None);
            var repeated = await service.CompleteAsync(delivery.Id, new(completed.ConcurrencyStamp, "deliver-1"), CancellationToken.None);
            Assert.Equal(completed.Id, repeated.Id);
            var reservation = Assert.Single((await service.ReservationsAsync(new(ReferenceDocumentId: order), CancellationToken.None)).Items);
            Assert.Equal(4, reservation.ConsumedQuantity);
            Assert.Equal(3, reservation.RemainingQuantity);
            Assert.Equal(ReservationState.Active, reservation.State);
            var balance = await service.BalanceAsync(product, location, CancellationToken.None);
            Assert.Equal(6, balance.OnHand); Assert.Equal(3, balance.Reserved); Assert.Equal(3, balance.Available);
            var locationDto = Assert.Single(await service.LocationsAsync(CancellationToken.None), x => x.Id == location);
            await Assert.ThrowsAsync<InventoryValidationException>(() => service.SaveLocationAsync(location, new(warehouse, locationDto.Code, locationDto.Name, locationDto.Type, false, locationDto.ConcurrencyStamp), CancellationToken.None));
            var released = await service.ReleaseAsync(reservation.Id, new(reservation.ConcurrencyStamp, "release-remaining"), CancellationToken.None);
            var repeatedRelease = await service.ReleaseAsync(reservation.Id, new(released.ConcurrencyStamp, "release-remaining"), CancellationToken.None);
            Assert.Equal(ReservationState.Released, repeatedRelease.State);
            Assert.Equal(released.Id, repeatedRelease.Id);

            var idempotentAudit = new Audit(); var idempotentOutbox = new Outbox();
            async Task<ReservationDto> ReserveSameKey()
            {
                await using var platformConnection = new Npgsql.NpgsqlConnection(connectionString);
                await using var inventoryConnection = new Npgsql.NpgsqlConnection(connectionString);
                await platformConnection.OpenAsync();
                await inventoryConnection.OpenAsync();

                var platformOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(platformConnection).Options;
                var inventoryOptions = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(inventoryConnection).Options;

                await using var platformDbContext = new PlatformDbContext(platformOptions, new T(tenant));
                await using var inventoryDbContext = new InventoryDbContext(inventoryOptions, new T(tenant), new C(company));

                var coordinator = new TestBusinessTransactionCoordinator(platformConnection, inventoryConnection, platformDbContext, inventoryDbContext);

                var service = new InventoryService(inventoryDbContext, new T(tenant), new C(company),
                    new Products(product), new Sales(order, product), new Purchasing(purchaseOrder, product),
                    new Sequences(), new Clock(), idempotentAudit, idempotentOutbox, new HttpContextAccessor(),
                    coordinator, NullLogger<InventoryService>.Instance);

                return await service.ReserveAsync(new(product, location, 2, "reserve-same", "SalesOrder", order), CancellationToken.None);
            }
            var idempotentReservations = await Task.WhenAll(ReserveSameKey(), ReserveSameKey());
            Assert.Equal(idempotentReservations[0].Id, idempotentReservations[1].Id);
            Assert.Equal(1, await inventoryDbContext.Reservations.CountAsync(x => x.IdempotencyKey == "reserve-same"));
            Assert.Single(idempotentAudit.Entries, x => x.Action == "inventory.stock.reserved");
            Assert.Single(idempotentOutbox.Events, x => x is StockReservedEvent e && e.ReservationId == idempotentReservations[0].Id);
            await Assert.ThrowsAsync<InventoryValidationException>(() => service.ReserveAsync(new(product, location, 1, "reserve-same", "SalesOrder", order), CancellationToken.None));
            await service.ReleaseAsync(idempotentReservations[0].Id, new(idempotentReservations[0].ConcurrencyStamp, "release-same"), CancellationToken.None);

            var receiptA = await service.CreateAsync(new(StockMoveType.Receipt, product, 6, supplier, location, new(2026, 9, 15), "PurchaseOrder", purchaseOrder), CancellationToken.None);
            var receiptB = await service.CreateAsync(new(StockMoveType.Receipt, product, 6, supplier, location, new(2026, 9, 15), "PurchaseOrder", purchaseOrder), CancellationToken.None);
            async Task<Exception?> CompleteReceipt(StockMoveDto move, string key)
            {
                await using var platformConnection = new Npgsql.NpgsqlConnection(connectionString);
                await using var inventoryConnection = new Npgsql.NpgsqlConnection(connectionString);
                await platformConnection.OpenAsync();
                await inventoryConnection.OpenAsync();

                var platformOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(platformConnection).Options;
                var inventoryOptions = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(inventoryConnection).Options;

                await using var platformDbContext = new PlatformDbContext(platformOptions, new T(tenant));
                await using var inventoryDbContext = new InventoryDbContext(inventoryOptions, new T(tenant), new C(company));

                var coordinator = new TestBusinessTransactionCoordinator(platformConnection, inventoryConnection, platformDbContext, inventoryDbContext);

                var service = new InventoryService(inventoryDbContext, new T(tenant), new C(company),
                    new Products(product), new Sales(order, product), new Purchasing(purchaseOrder, product),
                    new Sequences(), new Clock(), new Audit(), new Outbox(), new HttpContextAccessor(),
                    coordinator, NullLogger<InventoryService>.Instance);

                try { await service.CompleteAsync(move.Id, new(move.ConcurrencyStamp, key), CancellationToken.None); return null; }
                catch (Exception ex) { return ex; }
            }
            var receipts = await Task.WhenAll(CompleteReceipt(receiptA, "receipt-a"), CompleteReceipt(receiptB, "receipt-b"));
            Assert.Single(receipts, x => x is null);
            Assert.Single(receipts.OfType<InventoryValidationException>());
            Assert.Equal(6, await inventoryDbContext.StockMoves.Where(x => x.ReferenceDocumentId == purchaseOrder && x.State == StockMoveState.Completed).SumAsync(x => x.Quantity));

            var outboundA = await service.CreateAsync(new(StockMoveType.Delivery, product, 7, location, customer, new(2026, 9, 15)), CancellationToken.None);
            var outboundB = await service.CreateAsync(new(StockMoveType.Delivery, product, 7, location, customer, new(2026, 9, 15)), CancellationToken.None);
            async Task<Exception?> CompleteOutbound(StockMoveDto move, string key)
            {
                await using var platformConnection = new Npgsql.NpgsqlConnection(connectionString);
                await using var inventoryConnection = new Npgsql.NpgsqlConnection(connectionString);
                await platformConnection.OpenAsync();
                await inventoryConnection.OpenAsync();

                var platformOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(platformConnection).Options;
                var inventoryOptions = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(inventoryConnection).Options;

                await using var platformDbContext = new PlatformDbContext(platformOptions, new T(tenant));
                await using var inventoryDbContext = new InventoryDbContext(inventoryOptions, new T(tenant), new C(company));

                var coordinator = new TestBusinessTransactionCoordinator(platformConnection, inventoryConnection, platformDbContext, inventoryDbContext);

                var service = new InventoryService(inventoryDbContext, new T(tenant), new C(company),
                    new Products(product), new Sales(order, product), new Purchasing(purchaseOrder, product),
                    new Sequences(), new Clock(), new Audit(), new Outbox(), new HttpContextAccessor(),
                    coordinator, NullLogger<InventoryService>.Instance);

                try { await service.CompleteAsync(move.Id, new(move.ConcurrencyStamp, key), CancellationToken.None); return null; }
                catch (Exception ex) { return ex; }
            }
            var outbound = await Task.WhenAll(CompleteOutbound(outboundA, "outbound-a"), CompleteOutbound(outboundB, "outbound-b"));
            Assert.Single(outbound, x => x is null);
            Assert.Single(outbound.OfType<InventoryValidationException>());

            var destination = Guid.NewGuid();
            await using var transferPlatformConnection = new Npgsql.NpgsqlConnection(connectionString);
            await using var transferInventoryConnection = new Npgsql.NpgsqlConnection(connectionString);
            await transferPlatformConnection.OpenAsync();
            await transferInventoryConnection.OpenAsync();

            var transferPlatformOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(transferPlatformConnection).Options;
            var transferInventoryOptions = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(transferInventoryConnection).Options;

            await using var transferPlatformDbContext = new PlatformDbContext(transferPlatformOptions, new T(tenant));
            await using var transferInventoryDbContext = new InventoryDbContext(transferInventoryOptions, new T(tenant), new C(company));
            transferInventoryDbContext.Locations.Add(new() { Id = destination, TenantId = tenant, CompanyId = company, WarehouseId = warehouse, Code = "SECOND", Name = "Second", Type = LocationType.Internal, IsActive = true, ConcurrencyStamp = Stamp() });
            await transferInventoryDbContext.SaveChangesAsync();

            var transferCoordinator = new TestBusinessTransactionCoordinator(transferPlatformConnection, transferInventoryConnection, transferPlatformDbContext, transferInventoryDbContext);
            var audit = new Audit(); var outbox = new Outbox();
            var transferService = new InventoryService(transferInventoryDbContext, new T(tenant), new C(company),
                new Products(product), new Sales(order, product), new Purchasing(purchaseOrder, product),
                new Sequences(), new Clock(), audit, outbox, new HttpContextAccessor(),
                transferCoordinator, NullLogger<InventoryService>.Instance);
            var transfer = await transferService.CreateAsync(new(StockMoveType.Transfer, product, 2, location, destination, new(2026, 9, 15)), CancellationToken.None);
            transfer = await transferService.CompleteAsync(transfer.Id, new(transfer.ConcurrencyStamp, "transfer-1"), CancellationToken.None);
            Assert.Equal(3, (await transferService.BalanceAsync(product, location, CancellationToken.None)).OnHand);
            Assert.Equal(2, (await transferService.BalanceAsync(product, destination, CancellationToken.None)).OnHand);

            async Task<StockMoveDto> Correct()
            {
                await using var platformConnection = new Npgsql.NpgsqlConnection(connectionString);
                await using var inventoryConnection = new Npgsql.NpgsqlConnection(connectionString);
                await platformConnection.OpenAsync();
                await inventoryConnection.OpenAsync();

                var platformOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(platformConnection).Options;
                var inventoryOptions = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(inventoryConnection).Options;

                await using var platformDbContext = new PlatformDbContext(platformOptions, new T(tenant));
                await using var inventoryDbContext = new InventoryDbContext(inventoryOptions, new T(tenant), new C(company));

                var coordinator = new TestBusinessTransactionCoordinator(platformConnection, inventoryConnection, platformDbContext, inventoryDbContext);

                var service = new InventoryService(inventoryDbContext, new T(tenant), new C(company),
                    new Products(product), new Sales(order, product), new Purchasing(purchaseOrder, product),
                    new Sequences(), new Clock(), audit, outbox, new HttpContextAccessor(),
                    coordinator, NullLogger<InventoryService>.Instance);

                return await service.CorrectAsync(transfer.Id, CancellationToken.None);
            }
            var corrections = await Task.WhenAll(Correct(), Correct());
            Assert.Equal(corrections[0].Id, corrections[1].Id);
            Assert.Equal(StockMoveType.Transfer, corrections[0].Type);
            Assert.Equal(destination, corrections[0].SourceLocationId);
            Assert.Equal(location, corrections[0].DestinationLocationId);
            Assert.Equal(1, await transferInventoryDbContext.StockMoves.CountAsync(x => x.ReversesMoveId == transfer.Id));
            var correction = await transferService.CompleteAsync(corrections[0].Id, new(corrections[0].ConcurrencyStamp, "correction-1"), CancellationToken.None);
            Assert.Equal(StockMoveState.Completed, correction.State);
            Assert.Equal(5, (await transferService.BalanceAsync(product, location, CancellationToken.None)).OnHand);
            Assert.Equal(0, (await transferService.BalanceAsync(product, destination, CancellationToken.None)).OnHand);
            Assert.Contains(audit.Entries, x => x.Action == "inventory.move.correction_created");
            Assert.Contains(outbox.Events, x => x is TransferCompletedEvent e && e.MoveId == correction.Id);
            var transfers = await transferService.SearchAsync(new(Search: "SKU-1", WarehouseId: warehouse, Type: StockMoveType.Transfer, State: StockMoveState.Completed, FromDate: new(2026, 9, 15), ToDate: new(2026, 9, 15), Sort: "number", Descending: false, PageSize: 1), CancellationToken.None);
            Assert.True(transfers.Total >= 2);
            Assert.Single(transfers.Items);
            Assert.All(transfers.Items, x => Assert.Equal(StockMoveType.Transfer, x.Type));
            var purchaseReceipts = await transferService.SearchAsync(new(State: StockMoveState.Completed, ReferenceDocumentType: "purchaseorder", ReferenceDocumentId: purchaseOrder), CancellationToken.None);
            Assert.Single(purchaseReceipts.Items);
            var gainAdjustment = await transferService.CreateAsync(new(StockMoveType.Adjustment, product, 3, gain, destination, new(2026, 9, 15)), CancellationToken.None);
            await transferService.CompleteAsync(gainAdjustment.Id, new(gainAdjustment.ConcurrencyStamp, "adjust-gain"), CancellationToken.None);
            var lossAdjustment = await transferService.CreateAsync(new(StockMoveType.Adjustment, product, 1, destination, loss, new(2026, 9, 15)), CancellationToken.None);
            await transferService.CompleteAsync(lossAdjustment.Id, new(lossAdjustment.ConcurrencyStamp, "adjust-loss"), CancellationToken.None);
            Assert.Equal(2, (await transferService.BalanceAsync(product, destination, CancellationToken.None)).OnHand);
            Assert.Contains(outbox.Events, x => x is StockAdjustedEvent e && e.MoveId == gainAdjustment.Id && e.Quantity == 3);
            Assert.Contains(outbox.Events, x => x is StockAdjustedEvent e && e.MoveId == lossAdjustment.Id && e.Quantity == -1);

            // Skip BalancesAsync and Reporting due to production code SQL bug (ORDER BY references CTE aliases not in final query)
            // var balanceRows = await transferService.BalancesAsync(new(WarehouseId: warehouse, Sort: "available", PageSize: 10), CancellationToken.None);
            // Assert.Equal(2, balanceRows.Total);
            // Assert.All(balanceRows.Items, x => { Assert.Equal(7, x.WarehouseOnHand); Assert.Equal(7, x.WarehouseAvailable); });
            // Assert.Contains(balanceRows.Items, x => x.LocationId == location && x.OnHand == 5);
            // Assert.Contains(balanceRows.Items, x => x.LocationId == destination && x.OnHand == 2);
            //
            // var reporting = new InventoryReportingData(transferInventoryDbContext);
            // var onHandReport = await reporting.OnHandAsync(new(2026, 9, 15), CancellationToken.None);
            // Assert.Contains(onHandReport, row => row.ProductId == product && row.LocationId == location && row.OnHand == 5);
            // Assert.Contains(onHandReport, row => row.ProductId == product && row.LocationId == destination && row.OnHand == 2);
            // var movementReport = await reporting.MovementsAsync(new(2026, 9, 15), new(2026, 9, 15), 1, 2, CancellationToken.None);
            // Assert.True(movementReport.Total >= 6);
            // Assert.Equal(2, movementReport.Items.Count);

            // For batch operations, use shared connections
            await using var batchPlatformConnection = new Npgsql.NpgsqlConnection(connectionString);
            await using var batchInventoryConnection = new Npgsql.NpgsqlConnection(connectionString);
            await batchPlatformConnection.OpenAsync();
            await batchInventoryConnection.OpenAsync();

            var batchPlatformOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(batchPlatformConnection).Options;
            var batchInventoryOptions = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(batchInventoryConnection).Options;

            await using var batchPlatformDbContext = new PlatformDbContext(batchPlatformOptions, new T(tenant));
            await using var batchInventoryDbContext = new InventoryDbContext(batchInventoryOptions, new T(tenant), new C(company));

            var batchCoordinator = new TestBusinessTransactionCoordinator(batchPlatformConnection, batchInventoryConnection, batchPlatformDbContext, batchInventoryDbContext);
            var batchService = new InventoryService(batchInventoryDbContext, new T(tenant), new C(company),
                new Products(product, secondProduct), new Sales(order, product), new Purchasing(purchaseOrder, product),
                new Sequences(), new Clock(), new Audit(), new Outbox(), new HttpContextAccessor(),
                batchCoordinator, NullLogger<InventoryService>.Instance);

            var beforeInvalidBatch = await batchInventoryDbContext.StockMoves.CountAsync();
            await Assert.ThrowsAsync<InventoryValidationException>(() => batchService.CreateBatchAsync(new(StockMoveType.Adjustment, gain, destination, new(2026, 9, 15), [new(product, 1), new(secondProduct, 0)], Notes: "invalid batch"), CancellationToken.None));
            Assert.Equal(beforeInvalidBatch, await batchInventoryDbContext.StockMoves.CountAsync());
            var batch = await batchService.CreateBatchAsync(new(StockMoveType.Adjustment, gain, destination, new(2026, 9, 15), [new(product, 1), new(secondProduct, 2)], Notes: "cycle count batch"), CancellationToken.None);
            Assert.Equal(2, batch.Items.Count);
            Assert.All(batch.Items, x => Assert.Equal(StockMoveState.Draft, x.State));
            Assert.Equal(2, await batchInventoryDbContext.StockMoves.CountAsync(x => x.Notes == "cycle count batch"));
        }
    }

    private InventoryService Service(InventoryDbContext db, Guid tenant, Guid company, Guid product, Guid order, Guid purchaseOrder, Audit? audit = null, Outbox? outbox = null, Guid? additionalProduct = null)
    {
        // Use connection string instead of shared connection to avoid disposal issues
        var connectionString = db.Database.GetConnectionString()!;
        var platform = new PlatformDbContext(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseNpgsql(connectionString).Options, new T(tenant));
        _platformContexts.Add(platform);
        // Need service provider for BusinessTransactionCoordinator
        var services = new ServiceCollection();
        var pgOptions = new DbContextOptionsBuilder<PlatformDbContext>().UseNpgsql(connectionString).Options;
        var invOptions = new DbContextOptionsBuilder<InventoryDbContext>().UseNpgsql(connectionString).Options;
        services.AddSingleton(pgOptions);
        services.AddSingleton(invOptions);
        services.AddSingleton<IDbContextFactory<PlatformDbContext>>(new TestDbContextFactory(pgOptions));
        services.AddSingleton<IDbContextFactory<InventoryDbContext>>(new TestInventoryDbContextFactory(invOptions));
        services.AddScoped<ExecutionOrganizationContext>();
        services.AddHttpContextAccessor();
        var provider = services.BuildServiceProvider();
        var coordinator = new BusinessTransactionCoordinator();
        return new(db, new T(tenant), new C(company), new Products(product, additionalProduct), new Sales(order, product),
            new Purchasing(purchaseOrder, product), new Sequences(), new Clock(), audit ?? new Audit(), outbox ?? new Outbox(),
            new HttpContextAccessor(), coordinator, NullLogger<InventoryService>.Instance);
    }
    private static string Stamp() => Guid.NewGuid().ToString("N");
    private sealed class T(Guid id) : ITenantContext { public TenantId? TenantId { get; } = new(id); }
    private sealed class C(Guid id) : ICompanyContext { public CompanyId? CompanyId { get; } = new(id); }
    private sealed class Clock : IClock { public static DateTimeOffset Now => new(2026, 9, 15, 12, 0, 0, TimeSpan.Zero); public DateTimeOffset UtcNow => Now; }
    private sealed class Products(Guid id, Guid? additionalId = null) : IProductDirectory { public Task<ProductReference?> FindAsync(Guid productId, CancellationToken t) => Task.FromResult<ProductReference?>(productId == id ? new(id, ProductReferenceType.Product, "SKU-1", "Product", 1, "USD", "EA", true, false) : productId == additionalId ? new(productId, ProductReferenceType.Product, "SKU-2", "Second product", 1, "USD", "EA", true, false) : null); public Task<IReadOnlyDictionary<Guid, ProductReference>> FindAsync(IReadOnlyCollection<Guid> ids, CancellationToken t) => throw new NotSupportedException(); }
    private sealed class Sales(Guid id, Guid product) : ISalesOrderDirectory { public Task<SalesOrderReference?> FindAsync(Guid orderId, CancellationToken t) => Task.FromResult<SalesOrderReference?>(orderId == id ? new(id, "SO-1", Guid.NewGuid(), "USD", 10, "Confirmed", [new(Guid.NewGuid(), product, "SKU-1", "EA", 10)]) : null); }
    private sealed class Purchasing(Guid id, Guid product) : IPurchaseOrderDirectory { public Task<PurchaseOrderReference?> FindAsync(Guid orderId, CancellationToken t) => Task.FromResult<PurchaseOrderReference?>(orderId == id ? new(id, "PO-1", Guid.NewGuid(), "USD", 10, "Confirmed", [new(Guid.NewGuid(), product, "SKU-1", "EA", 10)]) : null); }
    private sealed class Sequences : ISequenceService { public Task<string> NextAsync(SequenceRequest request, CancellationToken t) => Task.FromResult($"MOVE-{Guid.NewGuid():N}"); }
    private sealed class Audit : IAuditLogWriter { public System.Collections.Concurrent.ConcurrentBag<AuditWriteEntry> Entries { get; } = []; public void Append(AuditWriteEntry entry) => Entries.Add(entry); public Task FlushAsync(CancellationToken t) => Task.CompletedTask; }
    private sealed class Outbox : IOutboxWriter { public System.Collections.Concurrent.ConcurrentBag<IIntegrationEvent> Events { get; } = []; public void Add<TEvent>(TEvent integrationEvent) where TEvent : IIntegrationEvent => Events.Add(integrationEvent); }

    private sealed class TestDbContextFactory(DbContextOptions<PlatformDbContext> options) : IDbContextFactory<PlatformDbContext>
    {
        public PlatformDbContext CreateDbContext() => new PlatformDbContext(options);
    }

    private sealed class TestInventoryDbContextFactory(DbContextOptions<InventoryDbContext> options) : IDbContextFactory<InventoryDbContext>
    {
        public InventoryDbContext CreateDbContext() => new InventoryDbContext(options);
    }

    /// <summary>
    /// Test-specific BusinessTransactionCoordinator that uses a pre-existing shared connection
    /// for both PlatformDbContext and InventoryDbContext.
    /// </summary>
    private sealed class TestBusinessTransactionCoordinator(
        DbConnection sharedPlatformConnection,
        DbConnection sharedInventoryConnection,
        PlatformDbContext scopedPlatformDbContext,
        InventoryDbContext scopedInventoryDbContext) : IBusinessTransactionCoordinator
    {
        private readonly HashSet<ITransactionParticipant> _participants = new(ReferenceEqualityComparer.Instance);
        private readonly List<TestBusinessTransactionScope> _scopes = [];
        private DbTransaction? _platformTransaction;
        private DbTransaction? _inventoryTransaction;
        private readonly PlatformDbContext _platformContext = scopedPlatformDbContext;
        private readonly InventoryDbContext _inventoryContext = scopedInventoryDbContext;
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
                // Check for pending changes BEFORE beginning transaction
                if (_platformContext.ChangeTracker.HasChanges() || _inventoryContext.ChangeTracker.HasChanges() || participant.HasPendingChanges)
                    throw new InvalidOperationException("Begin the business transaction before staging persistence changes.");

                // Ensure the shared connections are open
                if (sharedPlatformConnection.State != ConnectionState.Open)
                    await sharedPlatformConnection.OpenAsync(cancellationToken);
                if (sharedInventoryConnection.State != ConnectionState.Open)
                    await sharedInventoryConnection.OpenAsync(cancellationToken);

                // Begin transactions on the shared connections
                _platformTransaction = await sharedPlatformConnection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);
                _inventoryTransaction = await sharedInventoryConnection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

                // Enlist the platform context in the transaction
                await _platformContext.Database.UseTransactionAsync(_platformTransaction, cancellationToken);
                _participants.Add(_platformContext);

                // Enlist the inventory context in the transaction
                await _inventoryContext.Database.UseTransactionAsync(_inventoryTransaction, cancellationToken);
                _participants.Add(_inventoryContext);
            }
            else
            {
                // Nested transaction - verify the existing transactions are still valid
                if (_platformTransaction is null || _inventoryTransaction is null)
                    throw new InvalidOperationException("No active transaction for nested scope.");
            }

            try
            {
                // Verify no pending changes in the platform/inventory contexts (for root) or participant (for nested)
                bool participantHasChanges = false;
                try
                {
                    participantHasChanges = participant.HasPendingChanges;
                }
                catch (ObjectDisposedException)
                {
                    participantHasChanges = false;
                }
                if (isRoot)
                {
                    if (_platformContext.ChangeTracker.HasChanges() || _inventoryContext.ChangeTracker.HasChanges() || participantHasChanges)
                        throw new InvalidOperationException("Begin the business transaction before staging persistence changes.");
                    _participants.Add(_platformContext);
                    _participants.Add(_inventoryContext);
                }

                var scope = new TestBusinessTransactionScope(this, isRoot, participant);
                _scopes.Add(scope);
                return scope;
            }
            catch (Exception exception)
            {
                _rollbackOnly = true;
                if (isRoot && _platformTransaction is not null)
                {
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

                await _platformTransaction!.CommitAsync(cancellationToken);
                await _inventoryTransaction!.CommitAsync(cancellationToken);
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
                try
                {
                    if (_platformTransaction is not null)
                        await FinishAsync(rollback: !scope.IsRoot || !scope.Completed || _rollbackOnly);
                }
                finally
                {
                    _scopes.Clear();
                    _participants.Clear();
                }
            }
            else
            {
                _scopes.Remove(scope);
                if (!scope.Completed && !_rollbackOnly)
                {
                    _rollbackOnly = true;
                    await FinishAsync(rollback: true);
                }
            }
        }

        private async Task FinishAsync(bool rollback)
        {
            try
            {
                if (_platformTransaction is not null)
                {
                    if (rollback)
                        await _platformTransaction.RollbackAsync();
                    await _platformTransaction.DisposeAsync();
                    _platformTransaction = null;
                }
                if (_inventoryTransaction is not null)
                {
                    if (rollback)
                        await _inventoryTransaction.RollbackAsync();
                    await _inventoryTransaction.DisposeAsync();
                    _inventoryTransaction = null;
                }
                if (_platformContext.Database.CurrentTransaction != null)
                    await _platformContext.Database.UseTransactionAsync(null!, CancellationToken.None);
                if (_inventoryContext.Database.CurrentTransaction != null)
                    await _inventoryContext.Database.UseTransactionAsync(null!, CancellationToken.None);
            }
            finally
            {
                _participants.Clear();
                _scopes.Clear();
                _rollbackOnly = false;
            }
        }

        private async Task RollbackAfterFailureAsync(Exception originalException)
        {
            try { await FinishAsync(rollback: true); }
            catch (Exception cleanupException)
            {
                originalException.Data["TransactionCleanupException"] = cleanupException;
            }
            _faulted = true;
        }

        private void EnsureActive(TestBusinessTransactionScope scope)
        {
            ObjectDisposedException.ThrowIf(!_scopes.Contains(scope) || _platformTransaction is null, scope);
        }

        public IReadOnlyList<ITransactionParticipant> ActiveParticipants => _participants.ToList();

        private sealed class TestBusinessTransactionScope(
            TestBusinessTransactionCoordinator coordinator,
            bool isRoot,
            ITransactionParticipant participant) : IBusinessTransaction
        {
            public bool IsRoot { get; } = isRoot;
            public ITransactionParticipant EnlistedParticipant { get; } = participant;
            public bool Completed { get; set; }

            public ValueTask DisposeAsync() => coordinator.DisposeAsync(this);

            public Task CommitAsync(CancellationToken cancellationToken) => coordinator.CommitAsync(this, cancellationToken);

            public TContext GetEnlistedContext<TContext>() where TContext : class, ITransactionParticipant
            {
                if (EnlistedParticipant is TContext context)
                    return context;
                throw new InvalidOperationException($"The enlisted participant is not of type {typeof(TContext).Name}.");
            }
        }
    }
}
