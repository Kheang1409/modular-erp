using Microsoft.Extensions.Logging;

namespace Erp.Modules.Accounting;

internal static partial class AccountingLog
{
    // Configuration operations (3000-3009)
    [LoggerMessage(3000, LogLevel.Information, "Account {AccountId} ({Code}) created: {Name}")]
    public static partial void AccountCreated(ILogger logger, Guid accountId, string code, string name);

    [LoggerMessage(3001, LogLevel.Information, "Account {AccountId} ({Code}) updated by user {UserId}")]
    public static partial void AccountUpdated(ILogger logger, Guid accountId, string code, Guid userId);

    [LoggerMessage(3002, LogLevel.Information, "Fiscal period {PeriodId} ({Name}) created: {StartDate} to {EndDate}")]
    public static partial void FiscalPeriodCreated(ILogger logger, Guid periodId, string name, DateOnly startDate, DateOnly endDate);

    [LoggerMessage(3003, LogLevel.Information, "Fiscal period {PeriodId} ({Name}) state changed to {State} by user {UserId}")]
    public static partial void FiscalPeriodStateChanged(ILogger logger, Guid periodId, string name, string state, Guid userId);

    [LoggerMessage(3004, LogLevel.Information, "Journal {JournalId} ({Code}) created: {Name}")]
    public static partial void JournalCreated(ILogger logger, Guid journalId, string code, string name);

    [LoggerMessage(3005, LogLevel.Information, "Journal {JournalId} ({Code}) updated by user {UserId}")]
    public static partial void JournalUpdated(ILogger logger, Guid journalId, string code, Guid userId);

    // Invoice operations (3010-3029)
    [LoggerMessage(3010, LogLevel.Information, "Customer invoice {InvoiceId} created for customer {CustomerId} ({CustomerName}) with amount {Amount} {Currency}")]
    public static partial void InvoiceCreated(ILogger logger, Guid invoiceId, Guid customerId, string customerName, decimal amount, string currency);

    [LoggerMessage(3011, LogLevel.Information, "Customer invoice {InvoiceId} posted by user {UserId}")]
    public static partial void InvoicePosted(ILogger logger, Guid invoiceId, Guid userId);

    [LoggerMessage(3012, LogLevel.Information, "Customer invoice {InvoiceId} paid via {PaymentMethod} with amount {Amount} {Currency}")]
    public static partial void InvoicePaid(ILogger logger, Guid invoiceId, string paymentMethod, decimal amount, string currency);

    [LoggerMessage(3013, LogLevel.Warning, "Customer invoice {InvoiceId} payment failed: {Reason}")]
    public static partial void InvoicePaymentFailed(ILogger logger, Guid invoiceId, string reason);

    [LoggerMessage(3014, LogLevel.Information, "Customer invoice {InvoiceId} voided by user {UserId}: {Reason}")]
    public static partial void InvoiceVoided(ILogger logger, Guid invoiceId, Guid userId, string reason);

    [LoggerMessage(3015, LogLevel.Error, "Failed to create customer invoice for customer {CustomerId}: {Error}")]
    public static partial void InvoiceCreateFailed(ILogger logger, Guid customerId, string error);

    [LoggerMessage(3016, LogLevel.Error, "Failed to post customer invoice {InvoiceId}: {Error}")]
    public static partial void InvoicePostFailed(ILogger logger, Guid invoiceId, string error);

    // Payment operations (3020-3039)
    [LoggerMessage(3020, LogLevel.Information, "Payment {PaymentId} created: {Direction} {Amount} {Currency} for {PartyName} ({PartyId})")]
    public static partial void PaymentCreated(ILogger logger, Guid paymentId, string direction, decimal amount, string currency, string partyName, Guid partyId);

    [LoggerMessage(3021, LogLevel.Information, "Payment {PaymentId} posted by user {UserId}")]
    public static partial void PaymentPosted(ILogger logger, Guid paymentId, Guid userId);

    [LoggerMessage(3022, LogLevel.Information, "Payment {PaymentId} allocated to {AllocationCount} invoices")]
    public static partial void PaymentAllocated(ILogger logger, Guid paymentId, int allocationCount);

    [LoggerMessage(3023, LogLevel.Warning, "Payment {PaymentId} allocation failed: {Reason}")]
    public static partial void PaymentAllocationFailed(ILogger logger, Guid paymentId, string reason);

    [LoggerMessage(3024, LogLevel.Error, "Failed to create payment for {PartyName} ({PartyId}): {Error}")]
    public static partial void PaymentCreateFailed(ILogger logger, string partyName, Guid partyId, string error);

    // Journal Entry operations (3030-3049)
    [LoggerMessage(3030, LogLevel.Information, "Journal entry {EntryId} ({EntryNumber}) created with {LineCount} lines")]
    public static partial void JournalEntryCreated(ILogger logger, Guid entryId, string entryNumber, int lineCount);

    [LoggerMessage(3031, LogLevel.Information, "Journal entry {EntryId} ({EntryNumber}) posted by user {UserId}")]
    public static partial void JournalEntryPosted(ILogger logger, Guid entryId, string entryNumber, Guid userId);

    [LoggerMessage(3032, LogLevel.Information, "Journal entry {EntryId} ({EntryNumber}) reversed by user {UserId} with reversal {ReversalId}")]
    public static partial void JournalEntryReversed(ILogger logger, Guid entryId, string entryNumber, Guid userId, Guid reversalId);

    [LoggerMessage(3033, LogLevel.Warning, "Journal entry {EntryId} reversal attempted but failed: {Reason}")]
    public static partial void JournalEntryReversalFailed(ILogger logger, Guid entryId, string reason);

    [LoggerMessage(3034, LogLevel.Error, "Failed to post journal entry {EntryId}: {Error}")]
    public static partial void JournalEntryPostFailed(ILogger logger, Guid entryId, string error);

    // Budget operations (3050-3059)
    [LoggerMessage(3050, LogLevel.Information, "Budget {BudgetId} created for fiscal year {FiscalYear}")]
    public static partial void BudgetCreated(ILogger logger, Guid budgetId, int fiscalYear);

    [LoggerMessage(3051, LogLevel.Information, "Budget {BudgetId} updated by user {UserId}")]
    public static partial void BudgetUpdated(ILogger logger, Guid budgetId, Guid userId);

    [LoggerMessage(3052, LogLevel.Warning, "Budget {BudgetId} exceeded for account {AccountId}: {Percentage}% utilized")]
    public static partial void BudgetExceeded(ILogger logger, Guid budgetId, Guid accountId, decimal percentage);

    // Supplier Bill operations (3060-3069)
    [LoggerMessage(3060, LogLevel.Information, "Supplier bill {BillId} created for supplier {SupplierId} ({SupplierName}) with amount {Amount} {Currency}")]
    public static partial void SupplierBillCreated(ILogger logger, Guid billId, Guid supplierId, string supplierName, decimal amount, string currency);

    [LoggerMessage(3061, LogLevel.Information, "Supplier bill {BillId} posted by user {UserId}")]
    public static partial void SupplierBillPosted(ILogger logger, Guid billId, Guid userId);

    [LoggerMessage(3062, LogLevel.Information, "Supplier bill {BillId} paid via {PaymentMethod} with amount {Amount} {Currency}")]
    public static partial void SupplierBillPaid(ILogger logger, Guid billId, string paymentMethod, decimal amount, string currency);

    // General errors (3090-3099)
    [LoggerMessage(3090, LogLevel.Error, "Accounting operation failed: {Operation} - {Error}")]
    public static partial void OperationFailed(ILogger logger, string operation, string error);

    [LoggerMessage(3091, LogLevel.Error, "Concurrency conflict in {EntityType} {EntityId}")]
    public static partial void ConcurrencyConflict(ILogger logger, string entityType, Guid entityId);

    [LoggerMessage(3092, LogLevel.Error, "Validation failed for {Operation}: {Errors}")]
    public static partial void ValidationFailed(ILogger logger, string operation, string errors);
}