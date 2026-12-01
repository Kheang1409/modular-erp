using Microsoft.Extensions.Logging;

namespace Erp.Modules.Hcm;

/// <summary>
/// Structured logging for HCM module using LoggerMessage pattern.
/// Event IDs: 6000-6099 reserved for HCM module.
/// </summary>
internal static partial class HcmLog
{
    // Employees
    [LoggerMessage(6000, LogLevel.Information, "Employee created: {EmployeeId}")]
    public static partial void EmployeeCreated(ILogger logger, Guid employeeId);

    [LoggerMessage(6001, LogLevel.Information, "Employee updated: {EmployeeId} by {UserId}")]
    public static partial void EmployeeUpdated(ILogger logger, Guid employeeId, Guid? userId);

    // Leave Requests
    [LoggerMessage(6010, LogLevel.Information, "Leave request submitted: {LeaveRequestId} employee={EmployeeId}")]
    public static partial void LeaveRequestSubmitted(ILogger logger, Guid leaveRequestId, Guid employeeId);

    [LoggerMessage(6011, LogLevel.Information, "Leave request decided: {LeaveRequestId} status={Status} by {UserId}")]
    public static partial void LeaveRequestDecided(ILogger logger, Guid leaveRequestId, string status, Guid? userId);

    // Attendance
    [LoggerMessage(6020, LogLevel.Information, "Attendance checked in: {AttendanceId} employee={EmployeeId}")]
    public static partial void AttendanceCheckedIn(ILogger logger, Guid attendanceId, Guid employeeId);

    [LoggerMessage(6021, LogLevel.Information, "Attendance checked out: {AttendanceId} by {UserId}")]
    public static partial void AttendanceCheckedOut(ILogger logger, Guid attendanceId, Guid? userId);

    [LoggerMessage(6022, LogLevel.Information, "Attendance finalized: {AttendanceId} disposition={Disposition} by {UserId}")]
    public static partial void AttendanceFinalized(ILogger logger, Guid attendanceId, string disposition, Guid? userId);

    // Benefits
    [LoggerMessage(6030, LogLevel.Information, "Benefit created: {BenefitId} employee={EmployeeId}")]
    public static partial void BenefitCreated(ILogger logger, Guid benefitId, Guid employeeId);

    [LoggerMessage(6031, LogLevel.Information, "Benefit updated: {BenefitId} by {UserId}")]
    public static partial void BenefitUpdated(ILogger logger, Guid benefitId, Guid? userId);

    // Training
    [LoggerMessage(6040, LogLevel.Information, "Training record created: {TrainingId} employee={EmployeeId}")]
    public static partial void TrainingCreated(ILogger logger, Guid trainingId, Guid employeeId);

    [LoggerMessage(6041, LogLevel.Information, "Training record updated: {TrainingId} by {UserId}")]
    public static partial void TrainingUpdated(ILogger logger, Guid trainingId, Guid? userId);

    // Performance Reviews
    [LoggerMessage(6050, LogLevel.Information, "Performance review created: {ReviewId} employee={EmployeeId}")]
    public static partial void PerformanceReviewCreated(ILogger logger, Guid reviewId, Guid employeeId);

    [LoggerMessage(6051, LogLevel.Information, "Performance review updated: {ReviewId} by {UserId}")]
    public static partial void PerformanceReviewUpdated(ILogger logger, Guid reviewId, Guid? userId);

    // Payroll
    [LoggerMessage(6060, LogLevel.Information, "Payroll period created: {PeriodId}")]
    public static partial void PayrollPeriodCreated(ILogger logger, Guid periodId);

    [LoggerMessage(6061, LogLevel.Information, "Payroll period closed: {PeriodId} by {UserId}")]
    public static partial void PayrollPeriodClosed(ILogger logger, Guid periodId, Guid? userId);

    [LoggerMessage(6062, LogLevel.Information, "Payroll run calculated: {RunId} period={PeriodId} employees={EmployeeCount}")]
    public static partial void PayrollRunCalculated(ILogger logger, Guid runId, Guid periodId, int employeeCount);

    [LoggerMessage(6063, LogLevel.Information, "Payroll run status changed: {RunId} status={Status} by {UserId}")]
    public static partial void PayrollRunStatusChanged(ILogger logger, Guid runId, string status, Guid? userId);

    [LoggerMessage(6064, LogLevel.Information, "Payroll run posted: {RunId} journal={JournalId} by {UserId}")]
    public static partial void PayrollRunPosted(ILogger logger, Guid runId, Guid journalId, Guid? userId);

    [LoggerMessage(6065, LogLevel.Information, "Payroll run reversed: {RunId} reversalJournal={ReversalJournalId} by {UserId}")]
    public static partial void PayrollRunReversed(ILogger logger, Guid runId, Guid reversalJournalId, Guid? userId);
}