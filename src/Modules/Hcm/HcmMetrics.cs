using System.Diagnostics.Metrics;
using Erp.Abstractions.Observability;

namespace Erp.Modules.Hcm;

/// <summary>
/// Metrics for HCM module.
/// All metrics use low-cardinality dimensions only.
/// </summary>
public static class HcmMetrics
{
    // Employees
    public static readonly Counter<long> EmployeesCreated = Meters.Hcm.CreateCounter<long>("hcm.employees.created", description: "Number of employees created");
    public static readonly Counter<long> EmployeesUpdated = Meters.Hcm.CreateCounter<long>("hcm.employees.updated", description: "Number of employees updated");

    // Leave Requests
    public static readonly Counter<long> LeaveRequestsSubmitted = Meters.Hcm.CreateCounter<long>("hcm.leave_requests.submitted", description: "Number of leave requests submitted");
    public static readonly Counter<long> LeaveRequestsDecided = Meters.Hcm.CreateCounter<long>("hcm.leave_requests.decided", description: "Number of leave requests decided (approved/rejected)");

    // Attendance
    public static readonly Counter<long> AttendanceCheckedIn = Meters.Hcm.CreateCounter<long>("hcm.attendance.checked_in", description: "Number of attendance check-ins");
    public static readonly Counter<long> AttendanceCheckedOut = Meters.Hcm.CreateCounter<long>("hcm.attendance.checked_out", description: "Number of attendance check-outs");
    public static readonly Counter<long> AttendanceFinalized = Meters.Hcm.CreateCounter<long>("hcm.attendance.finalized", description: "Number of attendance records finalized");

    // Benefits
    public static readonly Counter<long> BenefitsCreated = Meters.Hcm.CreateCounter<long>("hcm.benefits.created", description: "Number of benefits created");
    public static readonly Counter<long> BenefitsUpdated = Meters.Hcm.CreateCounter<long>("hcm.benefits.updated", description: "Number of benefits updated");

    // Training
    public static readonly Counter<long> TrainingCreated = Meters.Hcm.CreateCounter<long>("hcm.training.created", description: "Number of training records created");
    public static readonly Counter<long> TrainingUpdated = Meters.Hcm.CreateCounter<long>("hcm.training.updated", description: "Number of training records updated");

    // Performance Reviews
    public static readonly Counter<long> PerformanceReviewsCreated = Meters.Hcm.CreateCounter<long>("hcm.performance_reviews.created", description: "Number of performance reviews created");
    public static readonly Counter<long> PerformanceReviewsUpdated = Meters.Hcm.CreateCounter<long>("hcm.performance_reviews.updated", description: "Number of performance reviews updated");

    // Payroll
    public static readonly Counter<long> PayrollPeriodsCreated = Meters.Hcm.CreateCounter<long>("hcm.payroll_periods.created", description: "Number of payroll periods created");
    public static readonly Counter<long> PayrollPeriodsClosed = Meters.Hcm.CreateCounter<long>("hcm.payroll_periods.closed", description: "Number of payroll periods closed");
    public static readonly Counter<long> PayrollRunsCalculated = Meters.Hcm.CreateCounter<long>("hcm.payroll_runs.calculated", description: "Number of payroll runs calculated");
    public static readonly Counter<long> PayrollRunsStatusChanged = Meters.Hcm.CreateCounter<long>("hcm.payroll_runs.status_changed", description: "Number of payroll run status changes");
    public static readonly Counter<long> PayrollRunsPosted = Meters.Hcm.CreateCounter<long>("hcm.payroll_runs.posted", description: "Number of payroll runs posted to accounting");
    public static readonly Counter<long> PayrollRunsReversed = Meters.Hcm.CreateCounter<long>("hcm.payroll_runs.reversed", description: "Number of payroll runs reversed");
    public static readonly Histogram<double> PayrollEmployeesCount = Meters.Hcm.CreateHistogram<double>("hcm.payroll.employees", unit: "employees", description: "Number of employees in payroll run");
    public static readonly Histogram<double> PayrollGrossAmount = Meters.Hcm.CreateHistogram<double>("hcm.payroll.gross_amount", unit: "currency", description: "Gross payroll amount per run");
}