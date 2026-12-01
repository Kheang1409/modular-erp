using Microsoft.Extensions.Logging;

namespace Erp.Modules.Contacts;

/// <summary>
/// Structured logging for Contacts module using LoggerMessage pattern.
/// Event IDs: 7300-7399 reserved for Contacts module.
/// </summary>
internal static partial class ContactsLog
{
    // Contacts
    [LoggerMessage(7300, LogLevel.Information, "Contact created: {ContactId} kind={Kind} displayName={DisplayName} isCustomer={IsCustomer} isSupplier={IsSupplier}")]
    public static partial void ContactCreated(ILogger logger, Guid contactId, string kind, string displayName, bool isCustomer, bool isSupplier);

    [LoggerMessage(7301, LogLevel.Information, "Contact updated: {ContactId} displayName={DisplayName} by {UserId}")]
    public static partial void ContactUpdated(ILogger logger, Guid contactId, string displayName, Guid? userId);

    [LoggerMessage(7302, LogLevel.Information, "Contact archived: {ContactId} by {UserId}")]
    public static partial void ContactArchived(ILogger logger, Guid contactId, Guid? userId);

    [LoggerMessage(7303, LogLevel.Information, "Contact reactivated: {ContactId} by {UserId}")]
    public static partial void ContactReactivated(ILogger logger, Guid contactId, Guid? userId);

    // CSV Import/Export
    [LoggerMessage(7310, LogLevel.Information, "Contacts CSV import completed: imported={Imported} errors={ErrorCount}")]
    public static partial void CsvImportCompleted(ILogger logger, int imported, int errorCount);

    [LoggerMessage(7311, LogLevel.Information, "Contacts CSV export completed: exported={Count}")]
    public static partial void CsvExportCompleted(ILogger logger, int count);

    // Search
    [LoggerMessage(7320, LogLevel.Information, "Contacts search executed: page={Page} pageSize={PageSize} total={Total}")]
    public static partial void SearchExecuted(ILogger logger, int page, int pageSize, int total);

    // Validation and Errors
    [LoggerMessage(7390, LogLevel.Error, "Contacts operation failed: {Operation} - {Error}")]
    public static partial void OperationFailed(ILogger logger, string operation, string error);

    [LoggerMessage(7391, LogLevel.Error, "Concurrency conflict in Contact {ContactId}")]
    public static partial void ConcurrencyConflict(ILogger logger, Guid contactId);

    [LoggerMessage(7392, LogLevel.Error, "Validation failed for {Operation}: {Errors}")]
    public static partial void ValidationFailed(ILogger logger, string operation, string errors);
}