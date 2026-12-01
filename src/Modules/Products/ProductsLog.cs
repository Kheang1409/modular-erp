using Microsoft.Extensions.Logging;

namespace Erp.Modules.Products;

/// <summary>
/// Structured logging for Products module using LoggerMessage pattern.
/// Event IDs: 7400-7499 reserved for Products module.
/// </summary>
internal static partial class ProductsLog
{
    // Products
    [LoggerMessage(7400, LogLevel.Information, "Product created: {ProductId} sku={Sku} name={Name} type={Type}")]
    public static partial void ProductCreated(ILogger logger, Guid productId, string sku, string name, string type);

    [LoggerMessage(7401, LogLevel.Information, "Product updated: {ProductId} sku={Sku} by {UserId}")]
    public static partial void ProductUpdated(ILogger logger, Guid productId, string sku, Guid? userId);

    [LoggerMessage(7402, LogLevel.Information, "Product archived: {ProductId} by {UserId}")]
    public static partial void ProductArchived(ILogger logger, Guid productId, Guid? userId);

    [LoggerMessage(7403, LogLevel.Information, "Product reactivated: {ProductId} by {UserId}")]
    public static partial void ProductReactivated(ILogger logger, Guid productId, Guid? userId);

    // CSV Import/Export
    [LoggerMessage(7410, LogLevel.Information, "Products CSV import completed: imported={Imported} errors={ErrorCount}")]
    public static partial void CsvImportCompleted(ILogger logger, int imported, int errorCount);

    [LoggerMessage(7411, LogLevel.Information, "Products CSV export completed: exported={Count}")]
    public static partial void CsvExportCompleted(ILogger logger, int count);

    // Search
    [LoggerMessage(7420, LogLevel.Information, "Products search executed: page={Page} pageSize={PageSize} total={Total}")]
    public static partial void SearchExecuted(ILogger logger, int page, int pageSize, int total);

    // Validation and Errors
    [LoggerMessage(7490, LogLevel.Error, "Products operation failed: {Operation} - {Error}")]
    public static partial void OperationFailed(ILogger logger, string operation, string error);

    [LoggerMessage(7491, LogLevel.Error, "Concurrency conflict in Product {ProductId}")]
    public static partial void ConcurrencyConflict(ILogger logger, Guid productId);

    [LoggerMessage(7492, LogLevel.Error, "Validation failed for {Operation}: {Errors}")]
    public static partial void ValidationFailed(ILogger logger, string operation, string errors);

    [LoggerMessage(7493, LogLevel.Error, "Conflict in Product: {Conflict}")]
    public static partial void Conflict(ILogger logger, string conflict);
}