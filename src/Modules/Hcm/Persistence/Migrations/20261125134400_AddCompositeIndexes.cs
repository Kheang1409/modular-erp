using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Hcm.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompositeIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Composite indexes for multi-column query patterns (MED-01)

            // Employees search filters: TenantId, CompanyId, Status
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_employees_tenant_company_status
                ON hcm.employees (""TenantId"", ""CompanyId"", ""Status"");
            ");

            // LeaveRequests search filters: TenantId, CompanyId, EmployeeId, Status
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_leave_requests_tenant_company_employee_status
                ON hcm.leave_requests (""TenantId"", ""CompanyId"", ""EmployeeId"", ""Status"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_leave_requests_tenant_company_status
                ON hcm.leave_requests (""TenantId"", ""CompanyId"", ""Status"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_leave_requests_tenant_company_employee
                ON hcm.leave_requests (""TenantId"", ""CompanyId"", ""EmployeeId"");
            ");

            // Attendance search filters: TenantId, CompanyId, EmployeeId, WorkDate, ApprovalStatus
            // Note: Unique index on (tenant_id, company_id, employee_id, work_date) already exists from InitialHcm migration (20261108135519)
            // Note: Index on (tenant_id, company_id, work_date) already exists from InitialHcm migration (20261108135519)
            // DbContext defines unique index on (TenantId, CompanyId, EmployeeId, WorkDate) for AttendanceRecord
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_attendance_tenant_company_employee_workdate_status
                ON hcm.attendance_records (""TenantId"", ""CompanyId"", ""EmployeeId"", ""WorkDate"", ""ApprovalStatus"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_attendance_tenant_company_workdate_status
                ON hcm.attendance_records (""TenantId"", ""CompanyId"", ""WorkDate"", ""ApprovalStatus"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_attendance_tenant_company_employee_status
                ON hcm.attendance_records (""TenantId"", ""CompanyId"", ""EmployeeId"", ""ApprovalStatus"");
            ");

            // Benefits search filters: TenantId, CompanyId, EmployeeId, Status
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_employee_benefits_tenant_company_employee_status
                ON hcm.employee_benefits (""TenantId"", ""CompanyId"", ""EmployeeId"", ""Status"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_employee_benefits_tenant_company_status
                ON hcm.employee_benefits (""TenantId"", ""CompanyId"", ""Status"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_employee_benefits_tenant_company_employee
                ON hcm.employee_benefits (""TenantId"", ""CompanyId"", ""EmployeeId"");
            ");

            // Training search filters: TenantId, CompanyId, EmployeeId
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_training_records_tenant_company_employee
                ON hcm.training_records (""TenantId"", ""CompanyId"", ""EmployeeId"");
            ");

            // PerformanceReviews search filters: TenantId, CompanyId, EmployeeId
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_performance_reviews_tenant_company_employee
                ON hcm.performance_reviews (""TenantId"", ""CompanyId"", ""EmployeeId"");
            ");

            // PayrollRuns search filters: TenantId, CompanyId, Status
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payroll_runs_tenant_company_status
                ON hcm.payroll_runs (""TenantId"", ""CompanyId"", ""Status"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payroll_runs_tenant_company_period_start
                ON hcm.payroll_runs (""TenantId"", ""CompanyId"", ""PeriodStart"");
            ");

            // PayrollPeriods search filters: TenantId, CompanyId, Status
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payroll_periods_tenant_company_status
                ON hcm.payroll_periods (""TenantId"", ""CompanyId"", ""Status"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payroll_periods_tenant_company_start_date
                ON hcm.payroll_periods (""TenantId"", ""CompanyId"", ""StartDate"");
            ");

            // PayrollRules search filters: TenantId, CompanyId, IsSupported
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payroll_rules_tenant_company_supported
                ON hcm.payroll_rule_configurations (""TenantId"", ""CompanyId"", ""IsSupported"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payroll_rules_tenant_company_jurisdiction_version
                ON hcm.payroll_rule_configurations (""TenantId"", ""CompanyId"", ""JurisdictionCode"", ""Version"");
            ");

            // Compensation search filters: TenantId, CompanyId, EmployeeId
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_compensation_tenant_company_employee
                ON hcm.employee_compensations (""TenantId"", ""CompanyId"", ""EmployeeId"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_compensation_tenant_company_employee_effective
                ON hcm.employee_compensations (""TenantId"", ""CompanyId"", ""EmployeeId"", ""EffectiveFrom"");
            ");

            // PayrollAdjustments search filters: TenantId, CompanyId, PayrollRunId, EmployeeId, Status
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payroll_adjustments_tenant_company_run_employee_status
                ON hcm.payroll_adjustments (""TenantId"", ""CompanyId"", ""PayrollRunId"", ""EmployeeId"", ""Status"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payroll_adjustments_tenant_company_run_status
                ON hcm.payroll_adjustments (""TenantId"", ""CompanyId"", ""PayrollRunId"", ""Status"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payroll_adjustments_tenant_company_employee_status
                ON hcm.payroll_adjustments (""TenantId"", ""CompanyId"", ""EmployeeId"", ""Status"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payroll_adjustments_tenant_company_status
                ON hcm.payroll_adjustments (""TenantId"", ""CompanyId"", ""Status"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payroll_adjustments_tenant_company_effective_date
                ON hcm.payroll_adjustments (""TenantId"", ""CompanyId"", ""EffectiveDate"");
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_employees_tenant_company_status;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_leave_requests_tenant_company_employee_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_leave_requests_tenant_company_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_leave_requests_tenant_company_employee;");

            // ix_attendance_tenant_company_employee_workdate (unique) managed by InitialHcm migration (20261108135519)
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_attendance_tenant_company_employee_workdate_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_attendance_tenant_company_workdate_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_attendance_tenant_company_employee_status;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_employee_benefits_tenant_company_employee_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_employee_benefits_tenant_company_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_employee_benefits_tenant_company_employee;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_training_records_tenant_company_employee;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_performance_reviews_tenant_company_employee;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_payroll_runs_tenant_company_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_payroll_runs_tenant_company_period_start;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_payroll_periods_tenant_company_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_payroll_periods_tenant_company_start_date;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_payroll_rules_tenant_company_supported;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_payroll_rules_tenant_company_jurisdiction_version;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_compensation_tenant_company_employee;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_compensation_tenant_company_employee_effective;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_payroll_adjustments_tenant_company_run_employee_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_payroll_adjustments_tenant_company_run_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_payroll_adjustments_tenant_company_employee_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_payroll_adjustments_tenant_company_status;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_payroll_adjustments_tenant_company_effective_date;");
        }
    }
}