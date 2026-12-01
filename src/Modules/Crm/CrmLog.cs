using Microsoft.Extensions.Logging;

namespace Erp.Modules.Crm;

/// <summary>
/// Structured logging for CRM module using LoggerMessage pattern.
/// Event IDs: 4000-4099 reserved for CRM module.
/// </summary>
internal static partial class CrmLog
{
    // Leads
    [LoggerMessage(4000, LogLevel.Information, "Lead created: {LeadId}")]
    public static partial void LeadCreated(ILogger logger, Guid leadId);

    [LoggerMessage(4001, LogLevel.Information, "Lead updated: {LeadId} by {UserId}")]
    public static partial void LeadUpdated(ILogger logger, Guid leadId, Guid? userId);

    [LoggerMessage(4002, LogLevel.Information, "Lead qualified: {LeadId} by {UserId}")]
    public static partial void LeadQualified(ILogger logger, Guid leadId, Guid? userId);

    [LoggerMessage(4003, LogLevel.Information, "Lead lost: {LeadId} by {UserId}, reason: {Reason}")]
    public static partial void LeadLost(ILogger logger, Guid leadId, Guid? userId, string reason);

    [LoggerMessage(4004, LogLevel.Information, "Lead converted to opportunity: {LeadId} -> {OpportunityId} by {UserId}")]
    public static partial void LeadConverted(ILogger logger, Guid leadId, Guid opportunityId, Guid? userId);

    [LoggerMessage(4005, LogLevel.Information, "Lead assigned: {LeadId} to {AssignedUserId} by {UserId}")]
    public static partial void LeadAssigned(ILogger logger, Guid leadId, Guid? assignedUserId, Guid? userId);

    [LoggerMessage(4006, LogLevel.Information, "Lead archived: {LeadId} by {UserId}")]
    public static partial void LeadArchived(ILogger logger, Guid leadId, Guid? userId);

    [LoggerMessage(4007, LogLevel.Information, "Lead reactivated: {LeadId} by {UserId}")]
    public static partial void LeadReactivated(ILogger logger, Guid leadId, Guid? userId);

    // Opportunities
    [LoggerMessage(4010, LogLevel.Information, "Opportunity created: {OpportunityId}")]
    public static partial void OpportunityCreated(ILogger logger, Guid opportunityId);

    [LoggerMessage(4011, LogLevel.Information, "Opportunity updated: {OpportunityId} by {UserId}")]
    public static partial void OpportunityUpdated(ILogger logger, Guid opportunityId, Guid? userId);

    [LoggerMessage(4012, LogLevel.Information, "Opportunity moved to stage: {OpportunityId} -> {StageName} by {UserId}")]
    public static partial void OpportunityMoved(ILogger logger, Guid opportunityId, string stageName, Guid? userId);

    [LoggerMessage(4013, LogLevel.Information, "Opportunity won: {OpportunityId} by {UserId}")]
    public static partial void OpportunityWon(ILogger logger, Guid opportunityId, Guid? userId);

    [LoggerMessage(4014, LogLevel.Information, "Opportunity lost: {OpportunityId} by {UserId}, reason: {Reason}")]
    public static partial void OpportunityLost(ILogger logger, Guid opportunityId, Guid? userId, string reason);

    [LoggerMessage(4015, LogLevel.Information, "Opportunity assigned: {OpportunityId} to {AssignedUserId} by {UserId}")]
    public static partial void OpportunityAssigned(ILogger logger, Guid opportunityId, Guid? assignedUserId, Guid? userId);

    [LoggerMessage(4016, LogLevel.Information, "Opportunity archived: {OpportunityId} by {UserId}")]
    public static partial void OpportunityArchived(ILogger logger, Guid opportunityId, Guid? userId);

    [LoggerMessage(4017, LogLevel.Information, "Opportunity reactivated: {OpportunityId} by {UserId}")]
    public static partial void OpportunityReactivated(ILogger logger, Guid opportunityId, Guid? userId);

    // Pipeline Stages
    [LoggerMessage(4020, LogLevel.Information, "Pipeline stage created: {StageId}")]
    public static partial void StageCreated(ILogger logger, Guid stageId);

    [LoggerMessage(4021, LogLevel.Information, "Pipeline stage updated: {StageId} by {UserId}")]
    public static partial void StageUpdated(ILogger logger, Guid stageId, Guid? userId);

    // Activities
    [LoggerMessage(4030, LogLevel.Information, "Activity created: {ActivityId}")]
    public static partial void ActivityCreated(ILogger logger, Guid activityId);

    [LoggerMessage(4031, LogLevel.Information, "Activity completed: {ActivityId} by {UserId}")]
    public static partial void ActivityCompleted(ILogger logger, Guid activityId, Guid? userId);
}