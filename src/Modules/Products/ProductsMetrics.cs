using System.Diagnostics.Metrics;
using Erp.Abstractions.Observability;

namespace Erp.Modules.Products;

/// <summary>
/// Metrics for Products module.
/// All metrics use low-cardinality dimensions only.
/// </summary>
public static class ProductsMetrics
{
    // Products
    public static readonly Counter<long> ProductsCreated = Meters.Products.CreateCounter<long>("products.created", description: "Number of products created");
    public static readonly Counter<long> ProductsUpdated = Meters.Products.CreateCounter<long>("products.updated", description: "Number of products updated");
    public static readonly Counter<long> ProductsArchived = Meters.Products.CreateCounter<long>("products.archived", description: "Number of products archived");
    public static readonly Counter<long> ProductsReactivated = Meters.Products.CreateCounter<long>("products.reactivated", description: "Number of products reactivated");

    // CSV Import/Export
    public static readonly Counter<long> CsvImportsCompleted = Meters.Products.CreateCounter<long>("products.csv.import_completed", description: "Number of CSV imports completed");
    public static readonly Histogram<double> CsvImportedCount = Meters.Products.CreateHistogram<double>("products.csv.imported", unit: "products", description: "Number of products imported per CSV");
    public static readonly Histogram<double> CsvImportErrors = Meters.Products.CreateHistogram<double>("products.csv.import_errors", unit: "errors", description: "Number of errors per CSV import");
    public static readonly Counter<long> CsvExportsCompleted = Meters.Products.CreateCounter<long>("products.csv.export_completed", description: "Number of CSV exports completed");

    // Search
    public static readonly Counter<long> SearchesExecuted = Meters.Products.CreateCounter<long>("products.search.executed", description: "Number of product searches executed");
    public static readonly Histogram<double> SearchResultCount = Meters.Products.CreateHistogram<double>("products.search.results", unit: "products", description: "Number of products returned in search");
}