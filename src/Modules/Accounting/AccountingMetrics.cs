using System.Diagnostics.Metrics;
using Erp.Abstractions.Observability;

namespace Erp.Modules.Accounting;

/// <summary>
/// Accounting-specific metrics.
/// Uses low-cardinality dimensions to avoid cardinality explosion.
/// </summary>
public static class AccountingMetrics
{
    private static readonly Meter Meter = Meters.Accounting;

    // Counters
    public static readonly Counter<long> InvoicesProcessed = Meter.CreateCounter<long>(
        "erp.accounting.invoice.processed",
        description: "Number of customer invoices processed by state");

    public static readonly Counter<long> PaymentsVerified = Meter.CreateCounter<long>(
        "erp.accounting.payment.verified",
        description: "Number of payment verifications by method and result");

    public static readonly Counter<long> JournalEntriesPosted = Meter.CreateCounter<long>(
        "erp.accounting.journal_entry.posted",
        description: "Number of journal entries posted");

    public static readonly Counter<long> JournalEntriesReversed = Meter.CreateCounter<long>(
        "erp.accounting.journal_entry.reversed",
        description: "Number of journal entries reversed");

    public static readonly Counter<long> SupplierBillsProcessed = Meter.CreateCounter<long>(
        "erp.accounting.supplier_bill.processed",
        description: "Number of supplier bills processed by state");

    // Histograms
    public static readonly Histogram<double> InvoiceProcessingDuration = Meter.CreateHistogram<double>(
        "erp.accounting.invoice.processing_duration",
        unit: "s",
        description: "Duration of invoice processing operations");

    public static readonly Histogram<double> PaymentVerificationDuration = Meter.CreateHistogram<double>(
        "erp.accounting.payment.verification_duration",
        unit: "s",
        description: "Duration of payment verification operations");

    public static readonly Histogram<double> JournalEntryPostDuration = Meter.CreateHistogram<double>(
        "erp.accounting.journal_entry.post_duration",
        unit: "s",
        description: "Duration of journal entry posting");
}