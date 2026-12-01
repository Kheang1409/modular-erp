using Erp.Abstractions.Context;
using Erp.Abstractions.Auditing;
using Erp.Abstractions.Events;
using Erp.Abstractions.Persistence;
using Erp.Infrastructure.Persistence;
using Erp.Modules.Accounting;
using Erp.Modules.Accounting.Contracts;
using Erp.Modules.Purchasing;
using Erp.Modules.Purchasing.Contracts;
using Erp.Modules.Sales;
using Erp.Modules.Sales.Contracts;
using Erp.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Data;
using System.Data.Common;
using System.Diagnostics;

#pragma warning disable CA1822

namespace Erp.IntegrationTests;

public sealed class AccountingPostgresTests : IClassFixture<StandaloneTestFixture>
{
    private readonly StandaloneTestFixture _fixture;

    public AccountingPostgresTests(StandaloneTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task PostingReceivablesPayablesPaymentsAndReversalsPreserveLedgerInvariants()
    {
        // Create a test session with a shared connection for all scopes in this test
        await using var session = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

        var audit = new Audit();
        var outbox = new Outbox();
        var salesOrder = SalesOrder();
        var purchaseOrder = PurchaseOrder();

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

        // Seed sales order in Sales database
        await using (var salesScope = _fixture.CreateIsolatedScope(session, tenantId, companyId))
        {
            var salesDb = salesScope.GetRequiredService<SalesDbContext>();
            var productId = Guid.NewGuid();
            var customerId = salesOrder.CustomerId;
            var now = DateTimeOffset.UtcNow;
            var salesOrderEntity = new Erp.Modules.Sales.SalesOrder
            {
                Id = salesOrder.Id,
                TenantId = tenantId.Value,
                CompanyId = companyId.Value,
                Number = salesOrder.Number,
                CustomerId = customerId,
                CustomerName = salesOrder.CustomerName,
                CustomerTaxNumber = salesOrder.CustomerTaxNumber,
                CurrencyCode = salesOrder.CurrencyCode,
                BaseCurrencyCode = salesOrder.BaseCurrencyCode,
                ExchangeRate = salesOrder.ExchangeRate,
                OrderDate = new(2026, 6, 1),
                Subtotal = salesOrder.Subtotal,
                DiscountTotal = salesOrder.DiscountTotal,
                TaxTotal = salesOrder.TaxTotal,
                Total = salesOrder.Total,
                State = Erp.Modules.Sales.SalesOrderState.Confirmed,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            };
            var line = new Erp.Modules.Sales.SalesOrderLine
            {
                Id = salesOrder.Lines[0].Id,
                TenantId = tenantId.Value,
                CompanyId = companyId.Value,
                SalesOrderId = salesOrder.Id,
                Sequence = 1,
                ProductId = productId,
                ProductSku = "SKU-1",
                Description = "Service",
                UnitCode = "EA",
                Quantity = 1,
                UnitPrice = 100m,
                DiscountPercent = 0,
                TaxPercent = 10,
                Subtotal = 100m,
                DiscountAmount = 0,
                TaxAmount = 10m,
                Total = 110m
            };
            salesOrderEntity.Lines.Add(line);
            salesDb.SalesOrders.Add(salesOrderEntity);
            await salesDb.SaveChangesAsync();
        }

        // Seed purchase order in Purchasing database
        await using (var purchasingScope = _fixture.CreateIsolatedScope(session, tenantId, companyId))
        {
            var purchasingDb = purchasingScope.GetRequiredService<PurchasingDbContext>();
            var productId = Guid.NewGuid();
            var supplierId = purchaseOrder.SupplierId;
            var now = DateTimeOffset.UtcNow;
            var purchaseOrderEntity = new Erp.Modules.Purchasing.PurchaseOrder
            {
                Id = purchaseOrder.Id,
                TenantId = tenantId.Value,
                CompanyId = companyId.Value,
                Number = purchaseOrder.Number,
                SupplierId = supplierId,
                SupplierName = purchaseOrder.SupplierName,
                SupplierTaxNumber = purchaseOrder.SupplierTaxNumber,
                CurrencyCode = purchaseOrder.CurrencyCode,
                BaseCurrencyCode = purchaseOrder.BaseCurrencyCode,
                ExchangeRate = purchaseOrder.ExchangeRate,
                OrderDate = new(2026, 6, 2),
                Subtotal = purchaseOrder.Subtotal,
                DiscountTotal = purchaseOrder.DiscountTotal,
                TaxTotal = purchaseOrder.TaxTotal,
                Total = purchaseOrder.Total,
                State = Erp.Modules.Purchasing.PurchaseOrderState.Confirmed,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            };
            var line = new Erp.Modules.Purchasing.PurchaseOrderLine
            {
                Id = purchaseOrder.Lines[0].Id,
                TenantId = tenantId.Value,
                CompanyId = companyId.Value,
                PurchaseOrderId = purchaseOrder.Id,
                Sequence = 1,
                ProductId = productId,
                ProductSku = "SKU-2",
                Description = "Materials",
                UnitCode = "EA",
                Quantity = 1,
                UnitPrice = 50m,
                DiscountPercent = 0,
                TaxPercent = 10,
                Subtotal = 50m,
                DiscountAmount = 0,
                TaxAmount = 5m,
                Total = 55m
            };
            purchaseOrderEntity.Lines.Add(line);
            purchasingDb.PurchaseOrders.Add(purchaseOrderEntity);
            await purchasingDb.SaveChangesAsync();
        }

        // Seed accounting reference data in a separate scope that commits and disposes
        // This matches the pattern used in the second test and ensures query filters work correctly
        var periodId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var bankId = Guid.NewGuid();
        var receivableId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var taxPayableId = Guid.NewGuid();
        var payableId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var taxRecoverableId = Guid.NewGuid();

        await using (var seedScope = _fixture.CreateIsolatedScope(session, tenantId, companyId))
        {
            var seedDb = seedScope.GetRequiredService<AccountingDbContext>();
            seedDb.FiscalPeriods.Add(new FiscalPeriod { Id = periodId, TenantId = tenantId.Value, CompanyId = companyId.Value, Name = "FY26", StartsOn = new(2026, 1, 1), EndsOn = new(2026, 12, 31), State = FiscalPeriodState.Open, CreatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            seedDb.Journals.Add(new Journal { Id = journalId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "GJ", Name = "General", IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            seedDb.Accounts.Add(new Account { Id = bankId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "1000", Name = "Bank", Type = AccountType.Asset, NormalBalance = NormalBalance.Debit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            seedDb.Accounts.Add(new Account { Id = receivableId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "1100", Name = "Receivable", Type = AccountType.Asset, NormalBalance = NormalBalance.Debit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            seedDb.Accounts.Add(new Account { Id = revenueId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "4000", Name = "Revenue", Type = AccountType.Revenue, NormalBalance = NormalBalance.Credit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            seedDb.Accounts.Add(new Account { Id = taxPayableId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "2100", Name = "Tax payable", Type = AccountType.Liability, NormalBalance = NormalBalance.Credit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            seedDb.Accounts.Add(new Account { Id = payableId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "2000", Name = "Payable", Type = AccountType.Liability, NormalBalance = NormalBalance.Credit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            seedDb.Accounts.Add(new Account { Id = expenseId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "5000", Name = "Expense", Type = AccountType.Expense, NormalBalance = NormalBalance.Debit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            seedDb.Accounts.Add(new Account { Id = taxRecoverableId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "1200", Name = "Tax recoverable", Type = AccountType.Asset, NormalBalance = NormalBalance.Debit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            await seedDb.SaveChangesAsync();
            Console.WriteLine($"[DEBUG] Seed scope saved. PeriodId={periodId}, JournalId={journalId}");
        }

        // Verify seed data is visible in a new scope
        await using (var verifyScope = _fixture.CreateIsolatedScope(session, tenantId, companyId))
        {
            var verifyDb = verifyScope.GetRequiredService<AccountingDbContext>();
            var periods = await verifyDb.FiscalPeriods.AsNoTracking().ToListAsync();
            Console.WriteLine($"[DEBUG] Verify scope: Fiscal periods count = {periods.Count}");
            foreach (var p in periods)
            {
                Console.WriteLine($"[DEBUG] Verify scope: Period {p.Name}, {p.StartsOn}-{p.EndsOn}, State={p.State}");
            }
        }

        // Test scope with tenant and company - register test-specific implementations
        // This scope is used for all service operations and assertions
        await using var scope = _fixture.CreateIsolatedScope(session, tenantId, companyId, services =>
        {
            services.AddSingleton<IAuditLogWriter>(audit);
            services.AddSingleton<IOutboxWriter>(outbox);
        });
        var db = scope.GetRequiredService<AccountingDbContext>();
        var transactions = scope.GetRequiredService<IBusinessTransactionCoordinator>();
        var clock = scope.GetRequiredService<IClock>();
        var invoiceService = scope.GetRequiredService<ICustomerInvoiceService>();
        var billService = scope.GetRequiredService<ISupplierBillService>();
        var payments = scope.GetRequiredService<IPaymentService>();
        var ledger = scope.GetRequiredService<IGeneralLedgerService>();

        // Debug: Check if fiscal period is visible in this scope
        var testScopePeriods = await db.FiscalPeriods.AsNoTracking().ToListAsync();
        Console.WriteLine($"[DEBUG] Fiscal periods in test scope: {testScopePeriods.Count}");
        foreach (var p in testScopePeriods)
        {
            Console.WriteLine($"[DEBUG] Period: {p.Name}, {p.StartsOn} - {p.EndsOn}, State={p.State}, TenantId={p.TenantId}, CompanyId={p.CompanyId}");
        }
        var openPeriods = await db.FiscalPeriods.AsNoTracking().Where(x => x.State == FiscalPeriodState.Open && x.StartsOn <= new DateOnly(2026, 6, 1) && x.EndsOn >= new DateOnly(2026, 6, 1)).ToListAsync();
        Console.WriteLine($"[DEBUG] Open periods for 2026-06-01: {openPeriods.Count}");

        var invoice = await invoiceService.CreateFromSalesOrderAsync(new(salesOrder.Id, new(2026, 6, 1), new(2026, 6, 30), "invoice-create"), default);
        var sameInvoice = await invoiceService.CreateFromSalesOrderAsync(new(salesOrder.Id, new(2026, 6, 1), new(2026, 6, 30), "invoice-create"), default);
        Assert.Equal(invoice.Id, sameInvoice.Id);

        invoice = await invoiceService.PostAsync(invoice.Id, new(journalId, receivableId, revenueId, taxPayableId, invoice.ConcurrencyStamp, "invoice-post"), CancellationToken.None);
        Assert.Equal(CustomerInvoiceState.Posted, invoice.State);
        Assert.Equal(110m, invoice.AmountDue);

        var bill = await billService.CreateFromPurchaseOrderAsync(new(purchaseOrder.Id, "SUP-001", new(2026, 6, 2), new(2026, 7, 2), "bill-create"), default);
        bill = await billService.PostAsync(bill.Id, new(journalId, payableId, expenseId, taxRecoverableId, bill.ConcurrencyStamp, "bill-post"), default);
        Assert.Equal(SupplierBillState.Posted, bill.State);

        await Assert.ThrowsAsync<AccountingValidationException>(() => payments.CreateAsync(new(PaymentDirection.CustomerReceipt, salesOrder.CustomerId, salesOrder.CustomerName, new(2026, 6, 5), "USD", 1.25m, 111m, "TOO-MUCH", [new(invoice.Id, 111m)], "payment-overallocate"), default));
        var receipt = await payments.CreateAsync(new(PaymentDirection.CustomerReceipt, salesOrder.CustomerId, salesOrder.CustomerName, new(2026, 6, 5), "USD", 1.25m, 60m, "RCPT-001", [new(invoice.Id, 60m)], "payment-receipt"), default);
        // CustomerReceipt: BankAccountId=bankId (where money comes in), ControlAccountId=receivableId (AR)
        var postReceiptRequest = new PostPaymentRequest(journalId, bankId, receivableId, receipt.ConcurrencyStamp, "payment-receipt-post");
        receipt = await payments.PostAsync(receipt.Id, postReceiptRequest, default);
        var repeatedReceipt = await payments.PostAsync(receipt.Id, postReceiptRequest, default);
        Assert.Equal(receipt.Id, repeatedReceipt.Id);
        Assert.Equal(CustomerInvoiceState.PartiallyPaid, (await invoiceService.GetAsync(invoice.Id, default)).State);
        receipt = await payments.ReverseAsync(receipt.Id, new(new(2026, 6, 6), "payment-receipt-reverse"), default);
        Assert.Equal(PaymentState.Reversed, receipt.State);

        // Verify invoice state after reversal using a fresh DbContext from factory to avoid EF Core caching
        var verifyDbFactory = scope.GetRequiredService<IDbContextFactory<AccountingDbContext>>();
        await using (var verifyDb = await verifyDbFactory.CreateDbContextAsync())
        {
            var verifiedInvoice = await verifyDb.CustomerInvoices.AsNoTracking().SingleAsync(x => x.Id == invoice.Id);
            Assert.Equal(CustomerInvoiceState.Posted, verifiedInvoice.State);
            Assert.Equal(110m, verifiedInvoice.Total - verifiedInvoice.AmountPaid);
        }

        // Continue with supplier payment using main scope services
        var supplierPayment = await payments.CreateAsync(new(PaymentDirection.SupplierPayment, purchaseOrder.SupplierId, purchaseOrder.SupplierName, new(2026, 6, 7), "USD", 1.25m, 55m, "PAY-001", [new(bill.Id, 55m)], "supplier-payment"), default);
        var postSupplierPaymentRequest = new PostPaymentRequest(journalId, bankId, payableId, supplierPayment.ConcurrencyStamp, "supplier-payment-post");
        supplierPayment = await payments.PostAsync(supplierPayment.Id, postSupplierPaymentRequest, default);
        Assert.Equal(SupplierBillState.Paid, (await billService.GetAsync(bill.Id, default)).State);

        await Assert.ThrowsAsync<AccountingValidationException>(() => ledger.CreateAsync(new(journalId, new(2026, 6, 8), "Unbalanced", "USD", 1, [new(bankId, "Debit", 10, 0), new(revenueId, "Credit", 0, 9)], "unbalanced-create"), default));
        var draft = await ledger.CreateAsync(new(journalId, new(2026, 6, 8), "Manual entry", "USD", 1.25m, [new(bankId, "Debit", 20, 0), new(revenueId, "Credit", 0, 20)], "manual-create"), default);

        // Post the draft journal entry
        var posted = await ledger.PostAsync(draft.Id, new(draft.ConcurrencyStamp, "manual-post"), default);
        Assert.Equal(JournalEntryState.Posted, posted.State);

        // Verify only one journal entry exists
        Assert.Equal(1, await db.JournalEntries.CountAsync(entry => entry.Id == draft.Id));
        await db.Entry(await db.JournalEntries.SingleAsync(x => x.Id == draft.Id)).ReloadAsync();
        var reversal = await ledger.ReverseAsync(posted.Id, new(new(2026, 6, 9), "Correction", "manual-reverse"), default);
        var repeatedReversal = await ledger.ReverseAsync(posted.Id, new(new(2026, 6, 9), "Correction", "manual-reverse"), default);
        Assert.Equal(reversal.Id, repeatedReversal.Id);
        Assert.Equal(posted.ExchangeRate, reversal.ExchangeRate);
        Assert.Equal(posted.Lines.Sum(x => x.Debit), reversal.Lines.Sum(x => x.Credit));
        Assert.Equal(posted.Lines.Sum(x => x.Credit), reversal.Lines.Sum(x => x.Debit));

        var closedDateDraft = await ledger.CreateAsync(new(journalId, new(2027, 1, 1), "Closed date", "USD", 1, [new(bankId, "Debit", 1, 0), new(revenueId, "Credit", 0, 1)], "closed-create"), default);
        await Assert.ThrowsAsync<AccountingValidationException>(() => ledger.PostAsync(closedDateDraft.Id, new(closedDateDraft.ConcurrencyStamp, "closed-post"), default));

        var entries = await db.JournalEntries.AsNoTracking().Include(x => x.Lines).Where(x => x.State == JournalEntryState.Posted).ToListAsync();
        Assert.All(entries, entry => Assert.Equal(entry.Lines.Sum(x => x.BaseDebit), entry.Lines.Sum(x => x.BaseCredit)));
        Assert.Contains(audit.Entries, item => item.Action == "accounting.invoice.posted");
        Assert.Contains(audit.Entries, item => item.Action == "accounting.bill.posted");
        Assert.Contains(audit.Entries, item => item.Action == "accounting.payment.reversed");
        Assert.Contains(outbox.Events, item => item is CustomerInvoicePostedEvent);
        Assert.Contains(outbox.Events, item => item is SupplierBillPostedEvent);
        Assert.Contains(outbox.Events, item => item is PaymentPostedEvent);
        Assert.Contains(outbox.Events, item => item is PaymentReversedEvent);
    }

    [Fact]
    public async Task ConfigurationIsCompanyIsolatedConcurrentAndPeriodAware()
    {
        // Create a test session with a shared connection for all scopes in this test
        await using var session = await _fixture.CreateTestSession();
        var tenantId = TenantId.New();
        var companyId = CompanyId.New();

        var salesOrder = SalesOrder();
        var purchaseOrder = PurchaseOrder();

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

        // Seed sales order in Sales database
        await using (var salesScope = _fixture.CreateIsolatedScope(session, tenantId, companyId))
        {
            var salesDb = salesScope.GetRequiredService<SalesDbContext>();
            var productId = Guid.NewGuid();
            var customerId = salesOrder.CustomerId;
            var now = DateTimeOffset.UtcNow;
            var salesOrderEntity = new Erp.Modules.Sales.SalesOrder
            {
                Id = salesOrder.Id,
                TenantId = tenantId.Value,
                CompanyId = companyId.Value,
                Number = salesOrder.Number,
                CustomerId = customerId,
                CustomerName = salesOrder.CustomerName,
                CustomerTaxNumber = salesOrder.CustomerTaxNumber,
                CurrencyCode = salesOrder.CurrencyCode,
                BaseCurrencyCode = salesOrder.BaseCurrencyCode,
                ExchangeRate = salesOrder.ExchangeRate,
                OrderDate = new(2026, 6, 1),
                Subtotal = salesOrder.Subtotal,
                DiscountTotal = salesOrder.DiscountTotal,
                TaxTotal = salesOrder.TaxTotal,
                Total = salesOrder.Total,
                State = Erp.Modules.Sales.SalesOrderState.Confirmed,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            };
            var line = new Erp.Modules.Sales.SalesOrderLine
            {
                Id = salesOrder.Lines[0].Id,
                TenantId = tenantId.Value,
                CompanyId = companyId.Value,
                SalesOrderId = salesOrder.Id,
                Sequence = 1,
                ProductId = productId,
                ProductSku = "SKU-1",
                Description = "Service",
                UnitCode = "EA",
                Quantity = 1,
                UnitPrice = 100m,
                DiscountPercent = 0,
                TaxPercent = 10,
                Subtotal = 100m,
                DiscountAmount = 0,
                TaxAmount = 10m,
                Total = 110m
            };
            salesOrderEntity.Lines.Add(line);
            salesDb.SalesOrders.Add(salesOrderEntity);
            await salesDb.SaveChangesAsync();
        }

        // Seed purchase order in Purchasing database
        await using (var purchasingScope = _fixture.CreateIsolatedScope(session, tenantId, companyId))
        {
            var purchasingDb = purchasingScope.GetRequiredService<PurchasingDbContext>();
            var productId = Guid.NewGuid();
            var supplierId = purchaseOrder.SupplierId;
            var now = DateTimeOffset.UtcNow;
            var purchaseOrderEntity = new Erp.Modules.Purchasing.PurchaseOrder
            {
                Id = purchaseOrder.Id,
                TenantId = tenantId.Value,
                CompanyId = companyId.Value,
                Number = purchaseOrder.Number,
                SupplierId = supplierId,
                SupplierName = purchaseOrder.SupplierName,
                SupplierTaxNumber = purchaseOrder.SupplierTaxNumber,
                CurrencyCode = purchaseOrder.CurrencyCode,
                BaseCurrencyCode = purchaseOrder.BaseCurrencyCode,
                ExchangeRate = purchaseOrder.ExchangeRate,
                OrderDate = new(2026, 6, 2),
                Subtotal = purchaseOrder.Subtotal,
                DiscountTotal = purchaseOrder.DiscountTotal,
                TaxTotal = purchaseOrder.TaxTotal,
                Total = purchaseOrder.Total,
                State = Erp.Modules.Purchasing.PurchaseOrderState.Confirmed,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            };
            var line = new Erp.Modules.Purchasing.PurchaseOrderLine
            {
                Id = purchaseOrder.Lines[0].Id,
                TenantId = tenantId.Value,
                CompanyId = companyId.Value,
                PurchaseOrderId = purchaseOrder.Id,
                Sequence = 1,
                ProductId = productId,
                ProductSku = "SKU-2",
                Description = "Materials",
                UnitCode = "EA",
                Quantity = 1,
                UnitPrice = 50m,
                DiscountPercent = 0,
                TaxPercent = 10,
                Subtotal = 50m,
                DiscountAmount = 0,
                TaxAmount = 5m,
                Total = 55m
            };
            purchaseOrderEntity.Lines.Add(line);
            purchasingDb.PurchaseOrders.Add(purchaseOrderEntity);
            await purchasingDb.SaveChangesAsync();
        }

        // Seed accounting reference data in a separate scope that commits and disposes
        var periodId = Guid.NewGuid();
        var cashAccountId = Guid.NewGuid();
        var revenueAccountId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var entryId = Guid.NewGuid();

        await using (var seedScope = _fixture.CreateIsolatedScope(session, tenantId, companyId))
        {
            var seedDb = seedScope.GetRequiredService<AccountingDbContext>();
            seedDb.Accounts.Add(new Account { Id = cashAccountId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "1000", Name = "Cash", Type = AccountType.Asset, NormalBalance = NormalBalance.Debit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            seedDb.Accounts.Add(new Account { Id = revenueAccountId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "4000", Name = "Revenue", Type = AccountType.Revenue, NormalBalance = NormalBalance.Credit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            seedDb.Journals.Add(new Journal { Id = journalId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "GJ", Name = "General", IsActive = true, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            seedDb.FiscalPeriods.Add(new FiscalPeriod { Id = periodId, TenantId = tenantId.Value, CompanyId = companyId.Value, Name = "FY26", StartsOn = new(2026, 1, 1), EndsOn = new(2026, 12, 31), State = FiscalPeriodState.Open, CreatedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() });
            var entry = new JournalEntry { Id = entryId, TenantId = tenantId.Value, CompanyId = companyId.Value, Number = "JE-TEST-1", JournalId = journalId, BusinessDate = new(2026, 6, 1), Description = "Immutable posted entry", CurrencyCode = "USD", ExchangeRate = 1, State = JournalEntryState.Posted, CreatedAtUtc = DateTimeOffset.UtcNow, PostedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() };
            entry.Lines.Add(new JournalEntryLine { Id = Guid.NewGuid(), TenantId = tenantId.Value, CompanyId = companyId.Value, JournalEntryId = entryId, Sequence = 1, AccountId = cashAccountId, AccountCode = "1000", AccountName = "Cash", Description = "Cash", Debit = 25, Credit = 0, BaseDebit = 25, BaseCredit = 0 });
            entry.Lines.Add(new JournalEntryLine { Id = Guid.NewGuid(), TenantId = tenantId.Value, CompanyId = companyId.Value, JournalEntryId = entryId, Sequence = 2, AccountId = revenueAccountId, AccountCode = "4000", AccountName = "Revenue", Description = "Revenue", Debit = 0, Credit = 25, BaseDebit = 0, BaseCredit = 25 });
            seedDb.JournalEntries.Add(entry);
            await seedDb.SaveChangesAsync();
        }

        // Test company isolation - create a second company and verify isolation
        var companyB = CompanyId.New();
        await using (var setupScope = _fixture.CreateIsolatedScope(session, tenantId))
        {
            var platformDb = setupScope.GetRequiredService<PlatformDbContext>();
            platformDb.Companies.Add(new Company
            {
                Id = companyB.Value,
                TenantId = tenantId.Value,
                Name = "Test Company B",
                Code = "TESTB",
                BaseCurrencyCode = "USD",
                TimeZoneId = "UTC",
                IsActive = true
            });
            platformDb.CompanyCurrencies.Add(new CompanyCurrency
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId.Value,
                CompanyId = companyB.Value,
                Code = "USD",
                Name = "US Dollar",
                Symbol = "$",
                MinorUnits = 2,
                IsActive = true,
                ConcurrencyStamp = Guid.NewGuid().ToString("N")
            });
            await platformDb.SaveChangesAsync();
        }

        await using var visible = _fixture.CreateIsolatedScope(session, tenantId, companyId);
        await using var hidden = _fixture.CreateIsolatedScope(session, tenantId, companyB);
        Assert.Equal(2, await visible.GetRequiredService<AccountingDbContext>().Accounts.CountAsync());
        Assert.Empty(await hidden.GetRequiredService<AccountingDbContext>().Accounts.ToListAsync());

        // Test period status - use a new scope for the service
        await using (var periodScope = _fixture.CreateIsolatedScope(session, tenantId, companyId))
        {
            var periodStatus = periodScope.GetRequiredService<IAccountingPeriodStatus>();
            Assert.True(await periodStatus.IsOpenAsync(new(2026, 6, 1), default));
            Assert.False(await periodStatus.IsOpenAsync(new(2027, 1, 1), default));
        }

        // Test concurrency
        await using (var immutable = _fixture.CreateIsolatedScope(session, tenantId, companyId))
        {
            var posted = await immutable.GetRequiredService<AccountingDbContext>().JournalEntries.SingleAsync(x => x.Id == entryId);
            posted.Description = "Illegal mutation";
            await Assert.ThrowsAsync<InvalidOperationException>(() => immutable.GetRequiredService<AccountingDbContext>().SaveChangesAsync());
        }

        var stale = await visible.GetRequiredService<AccountingDbContext>().FiscalPeriods.SingleAsync();
        await using (var other = _fixture.CreateIsolatedScope(session, tenantId, companyId))
        {
            var current = await other.GetRequiredService<AccountingDbContext>().FiscalPeriods.SingleAsync();
            current.State = FiscalPeriodState.Closed;
            current.ConcurrencyStamp = Stamp();
            await other.GetRequiredService<AccountingDbContext>().SaveChangesAsync();
        }
        stale.Name = "Stale update";
        stale.ConcurrencyStamp = Stamp();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => visible.GetRequiredService<AccountingDbContext>().SaveChangesAsync());

        // Load test data
        await using (var volume = _fixture.CreateIsolatedScope(session, tenantId, companyId))
        {
            for (var index = 0; index < 2_000; index++)
            {
                var id = Guid.NewGuid();
                var amount = 10m + index % 7;
                var newEntry = new JournalEntry { Id = id, TenantId = tenantId.Value, CompanyId = companyId.Value, Number = $"JE-LOAD-{index:D5}", JournalId = journalId, BusinessDate = new(2026, 6, 2), Description = "Reporting load row", CurrencyCode = "USD", ExchangeRate = 1, State = JournalEntryState.Posted, CreatedAtUtc = DateTimeOffset.UtcNow, PostedAtUtc = DateTimeOffset.UtcNow, ConcurrencyStamp = Stamp() };
                newEntry.Lines.Add(new JournalEntryLine { Id = Guid.NewGuid(), TenantId = tenantId.Value, CompanyId = companyId.Value, JournalEntryId = id, Sequence = 1, AccountId = cashAccountId, AccountCode = "1000", AccountName = "Cash", Description = "Cash", Debit = amount, Credit = 0, BaseDebit = amount, BaseCredit = 0 });
                newEntry.Lines.Add(new JournalEntryLine { Id = Guid.NewGuid(), TenantId = tenantId.Value, CompanyId = companyId.Value, JournalEntryId = id, Sequence = 2, AccountId = revenueAccountId, AccountCode = "4000", AccountName = "Revenue", Description = "Revenue", Debit = 0, Credit = amount, BaseDebit = 0, BaseCredit = amount });
                volume.GetRequiredService<AccountingDbContext>().JournalEntries.Add(newEntry);
            }
            await volume.GetRequiredService<AccountingDbContext>().SaveChangesAsync();
        }

        await using var reportContext = _fixture.CreateIsolatedScope(session, tenantId, companyId);
        var reporting = new AccountingReportingData(reportContext.GetRequiredService<AccountingDbContext>());
        var stopwatch = Stopwatch.StartNew();
        var trialBalance = await reporting.TrialBalanceAsync(new(2026, 12, 31), CancellationToken.None);
        var ledger = await reporting.GeneralLedgerAsync(new(2026, 1, 1), new(2026, 12, 31), 1, 200, CancellationToken.None);
        stopwatch.Stop();
        Assert.Equal(trialBalance.Sum(row => row.Debit), trialBalance.Sum(row => row.Credit));
        Assert.Equal(4_002, ledger.Total);
        Assert.Equal(200, ledger.Items.Count);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"Reporting queries took {stopwatch.Elapsed}.");
    }

    private async Task SeedReferenceDataAsync(AccountingDbContext db, TenantId tenantId, CompanyId companyId, SalesOrderReference salesOrder, PurchaseOrderReference purchaseOrder)
    {
        var now = DateTimeOffset.UtcNow;
        var journalId = Guid.NewGuid();
        var bankId = Guid.NewGuid();
        var receivableId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var taxPayableId = Guid.NewGuid();
        var payableId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var taxRecoverableId = Guid.NewGuid();

        db.FiscalPeriods.Add(new FiscalPeriod { Id = Guid.NewGuid(), TenantId = tenantId.Value, CompanyId = companyId.Value, Name = "FY26", StartsOn = new(2026, 1, 1), EndsOn = new(2026, 12, 31), State = FiscalPeriodState.Open, CreatedAtUtc = now, ConcurrencyStamp = Stamp() });
        db.Journals.Add(new Journal { Id = journalId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "GJ", Name = "General", IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now, ConcurrencyStamp = Stamp() });
        db.Accounts.Add(new Account { Id = bankId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "1000", Name = "Bank", Type = AccountType.Asset, NormalBalance = NormalBalance.Debit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now, ConcurrencyStamp = Stamp() });
        db.Accounts.Add(new Account { Id = receivableId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "1100", Name = "Receivable", Type = AccountType.Asset, NormalBalance = NormalBalance.Debit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now, ConcurrencyStamp = Stamp() });
        db.Accounts.Add(new Account { Id = revenueId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "4000", Name = "Revenue", Type = AccountType.Revenue, NormalBalance = NormalBalance.Credit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now, ConcurrencyStamp = Stamp() });
        db.Accounts.Add(new Account { Id = taxPayableId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "2100", Name = "Tax payable", Type = AccountType.Liability, NormalBalance = NormalBalance.Credit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now, ConcurrencyStamp = Stamp() });
        db.Accounts.Add(new Account { Id = payableId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "2000", Name = "Payable", Type = AccountType.Liability, NormalBalance = NormalBalance.Credit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now, ConcurrencyStamp = Stamp() });
        db.Accounts.Add(new Account { Id = expenseId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "5000", Name = "Expense", Type = AccountType.Expense, NormalBalance = NormalBalance.Debit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now, ConcurrencyStamp = Stamp() });
        db.Accounts.Add(new Account { Id = taxRecoverableId, TenantId = tenantId.Value, CompanyId = companyId.Value, Code = "1200", Name = "Tax recoverable", Type = AccountType.Asset, NormalBalance = NormalBalance.Debit, AllowDirectPosting = true, IsActive = true, CreatedAtUtc = now, UpdatedAtUtc = now, ConcurrencyStamp = Stamp() });
        await db.SaveChangesAsync();
    }

    private static async Task SeedReferenceDataRawSqlAsync(DbConnection connection, TenantId tenantId, CompanyId companyId)
    {
        var now = DateTimeOffset.UtcNow;
        var periodId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var bankId = Guid.NewGuid();
        var receivableId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var taxPayableId = Guid.NewGuid();
        var payableId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var taxRecoverableId = Guid.NewGuid();
        var stamp = Guid.NewGuid().ToString("N");

        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync();

        using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted);
        try
        {
            // Fiscal Period
            await using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = @"INSERT INTO accounting.fiscal_periods (""Id"", ""TenantId"", ""CompanyId"", ""Name"", ""StartsOn"", ""EndsOn"", ""State"", ""CreatedAtUtc"", ""ConcurrencyStamp"")
                    VALUES (@id, @tenant, @company, @name, @starts, @ends, @state, @created, @stamp)";
                AddParam(cmd, "@id", periodId);
                AddParam(cmd, "@tenant", tenantId.Value);
                AddParam(cmd, "@company", companyId.Value);
                AddParam(cmd, "@name", "FY26");
                AddParam(cmd, "@starts", new DateOnly(2026, 1, 1));
                AddParam(cmd, "@ends", new DateOnly(2026, 12, 31));
                AddParam(cmd, "@state", "Open");
                AddParam(cmd, "@created", now);
                AddParam(cmd, "@stamp", stamp);
                await cmd.ExecuteNonQueryAsync();
            }

            // Journal
            await using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = @"INSERT INTO accounting.journals (""Id"", ""TenantId"", ""CompanyId"", ""Code"", ""Name"", ""IsActive"", ""CreatedAtUtc"", ""UpdatedAtUtc"", ""ConcurrencyStamp"")
                    VALUES (@id, @tenant, @company, @code, @name, @active, @created, @updated, @stamp)";
                AddParam(cmd, "@id", journalId);
                AddParam(cmd, "@tenant", tenantId.Value);
                AddParam(cmd, "@company", companyId.Value);
                AddParam(cmd, "@code", "GJ");
                AddParam(cmd, "@name", "General");
                AddParam(cmd, "@active", true);
                AddParam(cmd, "@created", now);
                AddParam(cmd, "@updated", now);
                AddParam(cmd, "@stamp", stamp);
                await cmd.ExecuteNonQueryAsync();
            }

            // Accounts
            var accounts = new (Guid Id, string Code, string Name, string Type, string NormalBalance, bool AllowDirectPosting)[]
            {
                (bankId, "1000", "Bank", "Asset", "Debit", true),
                (receivableId, "1100", "Receivable", "Asset", "Debit", true),
                (revenueId, "4000", "Revenue", "Revenue", "Credit", true),
                (taxPayableId, "2100", "Tax payable", "Liability", "Credit", true),
                (payableId, "2000", "Payable", "Liability", "Credit", true),
                (expenseId, "5000", "Expense", "Expense", "Debit", true),
                (taxRecoverableId, "1200", "Tax recoverable", "Asset", "Debit", true),
            };

            foreach (var acc in accounts)
            {
                await using (var cmd = connection.CreateCommand())
                {
                    cmd.Transaction = transaction;
                    cmd.CommandText = @"INSERT INTO accounting.accounts (""Id"", ""TenantId"", ""CompanyId"", ""Code"", ""Name"", ""Type"", ""NormalBalance"", ""AllowDirectPosting"", ""IsActive"", ""CreatedAtUtc"", ""UpdatedAtUtc"", ""ConcurrencyStamp"")
                        VALUES (@id, @tenant, @company, @code, @name, @type, @normal, @direct, @active, @created, @updated, @stamp)";
                    AddParam(cmd, "@id", acc.Id);
                    AddParam(cmd, "@tenant", tenantId.Value);
                    AddParam(cmd, "@company", companyId.Value);
                    AddParam(cmd, "@code", acc.Code);
                    AddParam(cmd, "@name", acc.Name);
                    AddParam(cmd, "@type", acc.Type);
                    AddParam(cmd, "@normal", acc.NormalBalance);
                    AddParam(cmd, "@direct", acc.AllowDirectPosting);
                    AddParam(cmd, "@active", true);
                    AddParam(cmd, "@created", now);
                    AddParam(cmd, "@updated", now);
                    AddParam(cmd, "@stamp", stamp);
                    await cmd.ExecuteNonQueryAsync();
                }
            }

            await transaction.CommitAsync();
        }
        catch
        {
            await transaction.RollbackAsync();
            throw;
        }
    }

    private static void AddParam(DbCommand cmd, string name, object value)
    {
        var param = cmd.CreateParameter();
        param.ParameterName = name;
        param.Value = value;
        cmd.Parameters.Add(param);
    }

    private static SalesOrderReference SalesOrder()
    {
        var productId = Guid.NewGuid();
        return new(Guid.NewGuid(), "SO-ACCEPT-1", Guid.NewGuid(), "Customer", "CUST-TAX", "USD", "USD", 1.25m, 100m, 0m, 10m, 110m, "Confirmed", [new(Guid.NewGuid(), productId, "SKU-1", "Service", "EA", 1, 100m, 0m, 10m, 100m, 0m, 10m, 110m)]);
    }
    private static PurchaseOrderReference PurchaseOrder()
    {
        var productId = Guid.NewGuid();
        return new(Guid.NewGuid(), "PO-ACCEPT-1", Guid.NewGuid(), "Supplier", "SUP-TAX", "USD", "USD", 1.25m, 50m, 0m, 5m, 55m, "Confirmed", [new(Guid.NewGuid(), productId, "SKU-2", "Materials", "EA", 1, 50m, 0m, 10m, 50m, 0m, 5m, 55m)]);
    }
    private static string Stamp() => Guid.NewGuid().ToString("N");

    private sealed class Audit : IAuditLogWriter
    {
        public System.Collections.Concurrent.ConcurrentBag<AuditWriteEntry> Entries { get; } = [];
        public void Append(AuditWriteEntry entry) => Entries.Add(entry);
        public Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
    private sealed class Outbox : IOutboxWriter
    {
        public System.Collections.Concurrent.ConcurrentBag<IIntegrationEvent> Events { get; } = [];
        public void Add<TEvent>(TEvent integrationEvent) where TEvent : IIntegrationEvent => Events.Add(integrationEvent);
    }
}
