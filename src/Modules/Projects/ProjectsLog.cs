using Microsoft.Extensions.Logging;

namespace Erp.Modules.Projects;

/// <summary>
/// Structured logging for Projects module using LoggerMessage pattern.
/// Event IDs: 7100-7199 reserved for Projects module.
/// </summary>
internal static partial class ProjectsLog
{
    // Projects
    [LoggerMessage(7100, LogLevel.Information, "Project created: {ProjectId} name={Name} status={Status}")]
    public static partial void ProjectCreated(ILogger logger, Guid projectId, string name, string status);

    [LoggerMessage(7101, LogLevel.Information, "Project updated: {ProjectId} name={Name} status={Status} by {UserId}")]
    public static partial void ProjectUpdated(ILogger logger, Guid projectId, string name, string status, Guid? userId);

    [LoggerMessage(7102, LogLevel.Information, "Project status changed: {ProjectId} {FromStatus} -> {ToStatus} by {UserId}")]
    public static partial void ProjectStatusChanged(ILogger logger, Guid projectId, string fromStatus, string toStatus, Guid? userId);

    // Milestones
    [LoggerMessage(7110, LogLevel.Information, "Milestone created: {MilestoneId} project={ProjectId} name={Name} status={Status}")]
    public static partial void MilestoneCreated(ILogger logger, Guid milestoneId, Guid projectId, string name, string status);

    [LoggerMessage(7111, LogLevel.Information, "Milestone updated: {MilestoneId} project={ProjectId} by {UserId}")]
    public static partial void MilestoneUpdated(ILogger logger, Guid milestoneId, Guid projectId, Guid? userId);

    [LoggerMessage(7112, LogLevel.Information, "Milestone status changed: {MilestoneId} {FromStatus} -> {ToStatus} by {UserId}")]
    public static partial void MilestoneStatusChanged(ILogger logger, Guid milestoneId, string fromStatus, string toStatus, Guid? userId);

    // Tasks
    [LoggerMessage(7120, LogLevel.Information, "Task created: {TaskId} project={ProjectId} title={Title} status={Status}")]
    public static partial void TaskCreated(ILogger logger, Guid taskId, Guid projectId, string title, string status);

    [LoggerMessage(7121, LogLevel.Information, "Task updated: {TaskId} project={ProjectId} by {UserId}")]
    public static partial void TaskUpdated(ILogger logger, Guid taskId, Guid projectId, Guid? userId);

    [LoggerMessage(7122, LogLevel.Information, "Task status changed: {TaskId} {FromStatus} -> {ToStatus} by {UserId}")]
    public static partial void TaskStatusChanged(ILogger logger, Guid taskId, string fromStatus, string toStatus, Guid? userId);

    [LoggerMessage(7123, LogLevel.Information, "Task assigned: {TaskId} assignee={AssignedUserId}")]
    public static partial void TaskAssigned(ILogger logger, Guid taskId, Guid? assignedUserId);

    // Time Entries
    [LoggerMessage(7130, LogLevel.Information, "Time entry created: {TimeEntryId} project={ProjectId} user={UserId} hours={Hours}")]
    public static partial void TimeEntryCreated(ILogger logger, Guid timeEntryId, Guid projectId, Guid userId, decimal hours);

    [LoggerMessage(7131, LogLevel.Information, "Time entry updated: {TimeEntryId} project={ProjectId} hours={Hours} by {UserId}")]
    public static partial void TimeEntryUpdated(ILogger logger, Guid timeEntryId, Guid projectId, decimal hours, Guid? userId);

    // Validation and Errors
    [LoggerMessage(7190, LogLevel.Error, "Projects operation failed: {Operation} - {Error}")]
    public static partial void OperationFailed(ILogger logger, string operation, string error);

    [LoggerMessage(7191, LogLevel.Error, "Concurrency conflict in {EntityType} {EntityId}")]
    public static partial void ConcurrencyConflict(ILogger logger, string entityType, Guid entityId);

    [LoggerMessage(7192, LogLevel.Error, "Validation failed for {Operation}: {Errors}")]
    public static partial void ValidationFailed(ILogger logger, string operation, string errors);
}