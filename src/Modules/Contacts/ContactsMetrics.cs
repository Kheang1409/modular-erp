using System.Diagnostics.Metrics;
using Erp.Abstractions.Observability;

namespace Erp.Modules.Contacts;

/// <summary>
/// Metrics for Contacts module.
/// All metrics use low-cardinality dimensions only.
/// </summary>
public static class ContactsMetrics
{
    // Contacts
    public static readonly Counter<long> ContactsCreated = Meters.Contacts.CreateCounter<long>("contacts.created", description: "Number of contacts created");
    public static readonly Counter<long> ContactsUpdated = Meters.Contacts.CreateCounter<long>("contacts.updated", description: "Number of contacts updated");
    public static readonly Counter<long> ContactsArchived = Meters.Contacts.CreateCounter<long>("contacts.archived", description: "Number of contacts archived");
    public static readonly Counter<long> ContactsReactivated = Meters.Contacts.CreateCounter<long>("contacts.reactivated", description: "Number of contacts reactivated");

    // CSV Import/Export
    public static readonly Counter<long> CsvImportsCompleted = Meters.Contacts.CreateCounter<long>("contacts.csv.import_completed", description: "Number of CSV imports completed");
    public static readonly Histogram<double> CsvImportedCount = Meters.Contacts.CreateHistogram<double>("contacts.csv.imported", unit: "contacts", description: "Number of contacts imported per CSV");
    public static readonly Histogram<double> CsvImportErrors = Meters.Contacts.CreateHistogram<double>("contacts.csv.import_errors", unit: "errors", description: "Number of errors per CSV import");
    public static readonly Counter<long> CsvExportsCompleted = Meters.Contacts.CreateCounter<long>("contacts.csv.export_completed", description: "Number of CSV exports completed");

    // Search
    public static readonly Counter<long> SearchesExecuted = Meters.Contacts.CreateCounter<long>("contacts.search.executed", description: "Number of contact searches executed");
    public static readonly Histogram<double> SearchResultCount = Meters.Contacts.CreateHistogram<double>("contacts.search.results", unit: "contacts", description: "Number of contacts returned in search");
}