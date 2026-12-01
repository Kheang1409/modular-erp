using Erp.Abstractions.Events;

namespace Erp.Modules.Accounting;

public enum AccountType { Asset, Liability, Equity, Revenue, Expense }
public enum NormalBalance { Debit, Credit }
public enum FiscalPeriodState { Open, Closed }
public enum JournalEntryState { Draft, Posted }
public enum CustomerInvoiceState { Draft, Posted, PartiallyPaid, Paid, Cancelled }
public enum SupplierBillState { Draft, Posted, PartiallyPaid, Paid, Cancelled }
public enum PaymentDirection { CustomerReceipt, SupplierPayment }
public enum PaymentState { Draft, Posted, Reversed }
public enum BankReconciliationState { Draft, Reconciled }
public sealed class Account { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public required string Code { get; set; } public required string Name { get; set; } public AccountType Type { get; set; } public NormalBalance NormalBalance { get; set; } public bool AllowDirectPosting { get; set; } = true; public bool IsActive { get; set; } = true; public DateTimeOffset CreatedAtUtc { get; set; } public DateTimeOffset UpdatedAtUtc { get; set; } public required string ConcurrencyStamp { get; set; } }
public sealed class FiscalPeriod { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public required string Name { get; set; } public DateOnly StartsOn { get; set; } public DateOnly EndsOn { get; set; } public FiscalPeriodState State { get; set; } public DateTimeOffset CreatedAtUtc { get; set; } public DateTimeOffset? ClosedAtUtc { get; set; } public required string ConcurrencyStamp { get; set; } }
public sealed class Journal { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public required string Code { get; set; } public required string Name { get; set; } public bool IsActive { get; set; } = true; public DateTimeOffset CreatedAtUtc { get; set; } public DateTimeOffset UpdatedAtUtc { get; set; } public required string ConcurrencyStamp { get; set; } }
public sealed class JournalEntry { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public required string Number { get; set; } public Guid JournalId { get; set; } public DateOnly BusinessDate { get; set; } public required string Description { get; set; } public required string CurrencyCode { get; set; } public decimal ExchangeRate { get; set; } public JournalEntryState State { get; set; } public string? IdempotencyKey { get; set; } public string? PostingKey { get; set; } public Guid? ReversesEntryId { get; set; } public Guid? ReversedByEntryId { get; set; } public DateTimeOffset CreatedAtUtc { get; set; } public DateTimeOffset? PostedAtUtc { get; set; } public required string ConcurrencyStamp { get; set; } public List<JournalEntryLine> Lines { get; } = []; }
public sealed class JournalEntryLine { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public Guid JournalEntryId { get; set; } public int Sequence { get; set; } public Guid AccountId { get; set; } public required string AccountCode { get; set; } public required string AccountName { get; set; } public required string Description { get; set; } public decimal Debit { get; set; } public decimal Credit { get; set; } public decimal BaseDebit { get; set; } public decimal BaseCredit { get; set; } }
public sealed class CustomerInvoice { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public required string Number { get; set; } public Guid SalesOrderId { get; set; } public required string SalesOrderNumber { get; set; } public Guid CustomerId { get; set; } public required string CustomerName { get; set; } public string? CustomerTaxNumber { get; set; } public DateOnly InvoiceDate { get; set; } public DateOnly DueDate { get; set; } public required string CurrencyCode { get; set; } public required string BaseCurrencyCode { get; set; } public decimal ExchangeRate { get; set; } public decimal Subtotal { get; set; } public decimal DiscountTotal { get; set; } public decimal TaxTotal { get; set; } public decimal Total { get; set; } public decimal AmountPaid { get; set; } public CustomerInvoiceState State { get; set; } public Guid? JournalEntryId { get; set; } public string? IdempotencyKey { get; set; } public DateTimeOffset CreatedAtUtc { get; set; } public DateTimeOffset UpdatedAtUtc { get; set; } public required string ConcurrencyStamp { get; set; } public List<CustomerInvoiceLine> Lines { get; } = []; }
public sealed class CustomerInvoiceLine { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public Guid CustomerInvoiceId { get; set; } public int Sequence { get; set; } public Guid ProductId { get; set; } public required string ProductSku { get; set; } public required string Description { get; set; } public required string UnitCode { get; set; } public decimal Quantity { get; set; } public decimal UnitPrice { get; set; } public decimal DiscountPercent { get; set; } public decimal TaxPercent { get; set; } public decimal Subtotal { get; set; } public decimal DiscountAmount { get; set; } public decimal TaxAmount { get; set; } public decimal Total { get; set; } }
public sealed class SupplierBill { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public required string Number { get; set; } public required string SupplierReference { get; set; } public Guid PurchaseOrderId { get; set; } public required string PurchaseOrderNumber { get; set; } public Guid SupplierId { get; set; } public required string SupplierName { get; set; } public string? SupplierTaxNumber { get; set; } public DateOnly BillDate { get; set; } public DateOnly DueDate { get; set; } public required string CurrencyCode { get; set; } public required string BaseCurrencyCode { get; set; } public decimal ExchangeRate { get; set; } public decimal Subtotal { get; set; } public decimal DiscountTotal { get; set; } public decimal TaxTotal { get; set; } public decimal Total { get; set; } public decimal AmountPaid { get; set; } public SupplierBillState State { get; set; } public Guid? JournalEntryId { get; set; } public string? IdempotencyKey { get; set; } public DateTimeOffset CreatedAtUtc { get; set; } public DateTimeOffset UpdatedAtUtc { get; set; } public required string ConcurrencyStamp { get; set; } public List<SupplierBillLine> Lines { get; } = []; }
public sealed class SupplierBillLine { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public Guid SupplierBillId { get; set; } public int Sequence { get; set; } public Guid ProductId { get; set; } public required string ProductSku { get; set; } public required string Description { get; set; } public required string UnitCode { get; set; } public decimal Quantity { get; set; } public decimal UnitPrice { get; set; } public decimal DiscountPercent { get; set; } public decimal TaxPercent { get; set; } public decimal Subtotal { get; set; } public decimal DiscountAmount { get; set; } public decimal TaxAmount { get; set; } public decimal Total { get; set; } }
public sealed class Payment { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public required string Number { get; set; } public PaymentDirection Direction { get; set; } public Guid PartyId { get; set; } public required string PartyName { get; set; } public DateOnly PaymentDate { get; set; } public required string CurrencyCode { get; set; } public decimal ExchangeRate { get; set; } public decimal Amount { get; set; } public required string Reference { get; set; } public PaymentState State { get; set; } public Guid? JournalEntryId { get; set; } public Guid? ReversalJournalEntryId { get; set; } public string? IdempotencyKey { get; set; } public string? PostingKey { get; set; } public string? ReversalKey { get; set; } public DateTimeOffset CreatedAtUtc { get; set; } public DateTimeOffset UpdatedAtUtc { get; set; } public required string ConcurrencyStamp { get; set; } public List<PaymentAllocation> Allocations { get; } = []; }
public sealed class PaymentAllocation { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public Guid PaymentId { get; set; } public Guid? CustomerInvoiceId { get; set; } public Guid? SupplierBillId { get; set; } public required string DocumentNumber { get; set; } public decimal Amount { get; set; } }
public sealed class TaxCode { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public required string Code { get; set; } public required string Name { get; set; } public decimal Rate { get; set; } public Guid? OutputAccountId { get; set; } public Guid? InputAccountId { get; set; } public bool IsActive { get; set; } = true; public DateTimeOffset CreatedAtUtc { get; set; } public DateTimeOffset UpdatedAtUtc { get; set; } public required string ConcurrencyStamp { get; set; } }
public sealed class CurrencyRate { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public required string BaseCurrencyCode { get; set; } public required string QuoteCurrencyCode { get; set; } public DateOnly EffectiveDate { get; set; } public decimal Rate { get; set; } public DateTimeOffset CreatedAtUtc { get; set; } public required string ConcurrencyStamp { get; set; } }
public sealed class BankReconciliation { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public required string Number { get; set; } public Guid BankAccountId { get; set; } public DateOnly StatementDate { get; set; } public decimal OpeningBalance { get; set; } public decimal ClosingBalance { get; set; } public BankReconciliationState State { get; set; } public DateTimeOffset CreatedAtUtc { get; set; } public DateTimeOffset? ReconciledAtUtc { get; set; } public required string ConcurrencyStamp { get; set; } public List<BankReconciliationLine> Lines { get; } = []; }
public sealed class BankReconciliationLine { public Guid Id { get; set; } public Guid TenantId { get; set; } public Guid CompanyId { get; set; } public Guid BankReconciliationId { get; set; } public Guid JournalEntryId { get; set; } public required string JournalEntryNumber { get; set; } public DateOnly BusinessDate { get; set; } public decimal Amount { get; set; } }
public sealed record AccountRequest(string? Code, string? Name, AccountType Type, NormalBalance NormalBalance, bool AllowDirectPosting = true, bool IsActive = true, string? ConcurrencyStamp = null);
public sealed record AccountDto(Guid Id, string Code, string Name, AccountType Type, NormalBalance NormalBalance, bool AllowDirectPosting, bool IsActive, string ConcurrencyStamp);
public sealed record FiscalPeriodRequest(string? Name, DateOnly StartsOn, DateOnly EndsOn, string? ConcurrencyStamp = null);
public sealed record FiscalPeriodDto(Guid Id, string Name, DateOnly StartsOn, DateOnly EndsOn, FiscalPeriodState State, DateTimeOffset? ClosedAtUtc, string ConcurrencyStamp);
public sealed record JournalRequest(string? Code, string? Name, bool IsActive = true, string? ConcurrencyStamp = null);
public sealed record JournalDto(Guid Id, string Code, string Name, bool IsActive, string ConcurrencyStamp);
public sealed record AccountingActionRequest(string ConcurrencyStamp);
public sealed record JournalEntryLineRequest(Guid AccountId, string? Description, decimal Debit, decimal Credit);
public sealed record JournalEntryRequest(Guid JournalId, DateOnly BusinessDate, string? Description, string? CurrencyCode, decimal ExchangeRate, IReadOnlyList<JournalEntryLineRequest>? Lines, string? IdempotencyKey = null);
public sealed record PostJournalEntryRequest(string ConcurrencyStamp, string IdempotencyKey);
public sealed record ReverseJournalEntryRequest(DateOnly BusinessDate, string? Description, string IdempotencyKey);
public sealed record JournalEntryLineDto(Guid Id, int Sequence, Guid AccountId, string AccountCode, string AccountName, string Description, decimal Debit, decimal Credit, decimal BaseDebit, decimal BaseCredit);
public sealed record JournalEntryDto(Guid Id, string Number, Guid JournalId, DateOnly BusinessDate, string Description, string CurrencyCode, decimal ExchangeRate, JournalEntryState State, Guid? ReversesEntryId, Guid? ReversedByEntryId, DateTimeOffset CreatedAtUtc, DateTimeOffset? PostedAtUtc, string ConcurrencyStamp, IReadOnlyList<JournalEntryLineDto> Lines);
public sealed record CreateCustomerInvoiceRequest(Guid SalesOrderId, DateOnly InvoiceDate, DateOnly DueDate, string IdempotencyKey);
public sealed record PostCustomerInvoiceRequest(Guid JournalId, Guid ReceivableAccountId, Guid RevenueAccountId, Guid? TaxPayableAccountId, string ConcurrencyStamp, string IdempotencyKey);
public sealed record CustomerInvoiceLineDto(Guid Id, int Sequence, Guid ProductId, string ProductSku, string Description, string UnitCode, decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal TaxPercent, decimal Subtotal, decimal DiscountAmount, decimal TaxAmount, decimal Total);
public sealed record CustomerInvoiceDto(Guid Id, string Number, Guid SalesOrderId, string SalesOrderNumber, Guid CustomerId, string CustomerName, string? CustomerTaxNumber, DateOnly InvoiceDate, DateOnly DueDate, string CurrencyCode, string BaseCurrencyCode, decimal ExchangeRate, decimal Subtotal, decimal DiscountTotal, decimal TaxTotal, decimal Total, decimal AmountPaid, decimal AmountDue, CustomerInvoiceState State, Guid? JournalEntryId, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, string ConcurrencyStamp, IReadOnlyList<CustomerInvoiceLineDto> Lines);
public sealed record CreateSupplierBillRequest(Guid PurchaseOrderId, string? SupplierReference, DateOnly BillDate, DateOnly DueDate, string IdempotencyKey);
public sealed record PostSupplierBillRequest(Guid JournalId, Guid PayableAccountId, Guid ExpenseAccountId, Guid? TaxRecoverableAccountId, string ConcurrencyStamp, string IdempotencyKey);
public sealed record SupplierBillLineDto(Guid Id, int Sequence, Guid ProductId, string ProductSku, string Description, string UnitCode, decimal Quantity, decimal UnitPrice, decimal DiscountPercent, decimal TaxPercent, decimal Subtotal, decimal DiscountAmount, decimal TaxAmount, decimal Total);
public sealed record SupplierBillDto(Guid Id, string Number, string SupplierReference, Guid PurchaseOrderId, string PurchaseOrderNumber, Guid SupplierId, string SupplierName, string? SupplierTaxNumber, DateOnly BillDate, DateOnly DueDate, string CurrencyCode, string BaseCurrencyCode, decimal ExchangeRate, decimal Subtotal, decimal DiscountTotal, decimal TaxTotal, decimal Total, decimal AmountPaid, decimal AmountDue, SupplierBillState State, Guid? JournalEntryId, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, string ConcurrencyStamp, IReadOnlyList<SupplierBillLineDto> Lines);
public sealed record PaymentAllocationRequest(Guid DocumentId, decimal Amount);
public sealed record CreatePaymentRequest(PaymentDirection Direction, Guid PartyId, string? PartyName, DateOnly PaymentDate, string? CurrencyCode, decimal ExchangeRate, decimal Amount, string? Reference, IReadOnlyList<PaymentAllocationRequest>? Allocations, string IdempotencyKey);
public sealed record PostPaymentRequest(Guid JournalId, Guid BankAccountId, Guid ControlAccountId, string ConcurrencyStamp, string IdempotencyKey);
public sealed record ReversePaymentRequest(DateOnly BusinessDate, string IdempotencyKey);
public sealed record PaymentAllocationDto(Guid Id, Guid DocumentId, string DocumentNumber, decimal Amount);
public sealed record PaymentDto(Guid Id, string Number, PaymentDirection Direction, Guid PartyId, string PartyName, DateOnly PaymentDate, string CurrencyCode, decimal ExchangeRate, decimal Amount, decimal AllocatedAmount, decimal UnallocatedAmount, string Reference, PaymentState State, Guid? JournalEntryId, Guid? ReversalJournalEntryId, DateTimeOffset CreatedAtUtc, DateTimeOffset UpdatedAtUtc, string ConcurrencyStamp, IReadOnlyList<PaymentAllocationDto> Allocations);
public sealed record TaxCodeRequest(string? Code, string? Name, decimal Rate, Guid? OutputAccountId, Guid? InputAccountId, bool IsActive = true, string? ConcurrencyStamp = null);
public sealed record TaxCodeDto(Guid Id, string Code, string Name, decimal Rate, Guid? OutputAccountId, Guid? InputAccountId, bool IsActive, string ConcurrencyStamp);
public sealed record CurrencyRateRequest(string? BaseCurrencyCode, string? QuoteCurrencyCode, DateOnly EffectiveDate, decimal Rate, string? ConcurrencyStamp = null);
public sealed record CurrencyRateDto(Guid Id, string BaseCurrencyCode, string QuoteCurrencyCode, DateOnly EffectiveDate, decimal Rate, string ConcurrencyStamp);
public sealed record CreateBankReconciliationRequest(Guid BankAccountId, DateOnly StatementDate, decimal OpeningBalance, decimal ClosingBalance, IReadOnlyList<Guid>? JournalEntryIds);
public sealed record BankReconciliationLineDto(Guid Id, Guid JournalEntryId, string JournalEntryNumber, DateOnly BusinessDate, decimal Amount);
public sealed record BankReconciliationDto(Guid Id, string Number, Guid BankAccountId, DateOnly StatementDate, decimal OpeningBalance, decimal ClosingBalance, decimal ClearedChange, decimal Difference, BankReconciliationState State, DateTimeOffset CreatedAtUtc, DateTimeOffset? ReconciledAtUtc, string ConcurrencyStamp, IReadOnlyList<BankReconciliationLineDto> Lines);
public sealed record JournalEntryPostedEvent(Guid EventId, DateTimeOffset OccurredAtUtc, Guid JournalEntryId, string Number, DateOnly BusinessDate, string CurrencyCode) : IIntegrationEvent;
public sealed record CustomerInvoicePostedEvent(Guid EventId, DateTimeOffset OccurredAtUtc, Guid InvoiceId, string Number, Guid CustomerId, string CurrencyCode, decimal Total) : IIntegrationEvent;
public sealed record SupplierBillPostedEvent(Guid EventId, DateTimeOffset OccurredAtUtc, Guid BillId, string Number, Guid SupplierId, string CurrencyCode, decimal Total) : IIntegrationEvent;
public sealed record PaymentPostedEvent(Guid EventId, DateTimeOffset OccurredAtUtc, Guid PaymentId, string Number, PaymentDirection Direction, Guid PartyId, string CurrencyCode, decimal Amount) : IIntegrationEvent;
public sealed record PaymentReversedEvent(Guid EventId, DateTimeOffset OccurredAtUtc, Guid PaymentId, string Number) : IIntegrationEvent;
public sealed record FiscalPeriodClosedEvent(Guid EventId, DateTimeOffset OccurredAtUtc, Guid PeriodId, string Name, DateOnly StartsOn, DateOnly EndsOn) : IIntegrationEvent;
// Query and Page types for pagination
public sealed record JournalEntryQuery(
    string? Search = null,
    JournalEntryState? State = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    string? Sort = "businessDate",
    bool Descending = true,
    int Page = 1,
    int PageSize = 25);

public sealed record JournalEntryPage(
    IReadOnlyList<JournalEntryDto> Items,
    long Total,
    int Page,
    int PageSize);

public sealed record CustomerInvoiceQuery(
    string? Search = null,
    CustomerInvoiceState? State = null,
    Guid? CustomerId = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    string? Sort = "invoiceDate",
    bool Descending = true,
    int Page = 1,
    int PageSize = 25);

public sealed record CustomerInvoicePage(
    IReadOnlyList<CustomerInvoiceDto> Items,
    long Total,
    int Page,
    int PageSize);

public sealed record SupplierBillQuery(
    string? Search = null,
    SupplierBillState? State = null,
    Guid? SupplierId = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    string? Sort = "billDate",
    bool Descending = true,
    int Page = 1,
    int PageSize = 25);

public sealed record SupplierBillPage(
    IReadOnlyList<SupplierBillDto> Items,
    long Total,
    int Page,
    int PageSize);

public sealed record PaymentQuery(
    string? Search = null,
    PaymentState? State = null,
    PaymentDirection? Direction = null,
    Guid? PartyId = null,
    DateOnly? FromDate = null,
    DateOnly? ToDate = null,
    string? Sort = "paymentDate",
    bool Descending = true,
    int Page = 1,
    int PageSize = 25);

public sealed record PaymentPage(
    IReadOnlyList<PaymentDto> Items,
    long Total,
    int Page,
    int PageSize);

public sealed record BudgetPlanQuery(
    string? Search = null,
    BudgetPlanState? State = null,
    Guid? FiscalPeriodId = null,
    string? Sort = "updatedAt",
    bool Descending = true,
    int Page = 1,
    int PageSize = 25);

public sealed record BudgetPlanPage(
    IReadOnlyList<BudgetPlanDto> Items,
    long Total,
    int Page,
    int PageSize);

public sealed class AccountingValidationException(IReadOnlyDictionary<string, string[]> errors) : Exception("Accounting validation failed.") { public IReadOnlyDictionary<string, string[]> Errors { get; } = errors; }
public sealed class AccountingConcurrencyException() : Exception("Accounting configuration changed concurrently.");
