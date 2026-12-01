using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Accounting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompositeIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Composite indexes for multi-column query patterns (MED-01)

            // JournalEntries search filters: TenantId, CompanyId, State, BusinessDate
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_journal_entries_tenant_company_state
                ON accounting.journal_entries (""TenantId"", ""CompanyId"", ""State"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_journal_entries_tenant_company_business_date
                ON accounting.journal_entries (""TenantId"", ""CompanyId"", ""BusinessDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_journal_entries_tenant_company_state_business_date
                ON accounting.journal_entries (""TenantId"", ""CompanyId"", ""State"", ""BusinessDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_journal_entries_tenant_company_created_at
                ON accounting.journal_entries (""TenantId"", ""CompanyId"", ""CreatedAtUtc"");
            ");

            // CustomerInvoices search filters: TenantId, CompanyId, State, CustomerId, InvoiceDate, DueDate
            // Note: Accounting uses State enum instead of IsArchived boolean
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_customer_invoices_tenant_company_state
                ON accounting.customer_invoices (""TenantId"", ""CompanyId"", ""State"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_customer_invoices_tenant_company_customer_state
                ON accounting.customer_invoices (""TenantId"", ""CompanyId"", ""CustomerId"", ""State"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_customer_invoices_tenant_company_invoice_date
                ON accounting.customer_invoices (""TenantId"", ""CompanyId"", ""InvoiceDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_customer_invoices_tenant_company_due_date
                ON accounting.customer_invoices (""TenantId"", ""CompanyId"", ""DueDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_customer_invoices_tenant_company_state_invoice_date
                ON accounting.customer_invoices (""TenantId"", ""CompanyId"", ""State"", ""InvoiceDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_customer_invoices_tenant_company_customer_invoice_date
                ON accounting.customer_invoices (""TenantId"", ""CompanyId"", ""CustomerId"", ""InvoiceDate"");
            ");

            // SupplierBills search filters: TenantId, CompanyId, State, SupplierId, BillDate, DueDate
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_bills_tenant_company_state
                ON accounting.supplier_bills (""TenantId"", ""CompanyId"", ""State"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_bills_tenant_company_supplier_state
                ON accounting.supplier_bills (""TenantId"", ""CompanyId"", ""SupplierId"", ""State"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_bills_tenant_company_bill_date
                ON accounting.supplier_bills (""TenantId"", ""CompanyId"", ""BillDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_bills_tenant_company_due_date
                ON accounting.supplier_bills (""TenantId"", ""CompanyId"", ""DueDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_bills_tenant_company_state_bill_date
                ON accounting.supplier_bills (""TenantId"", ""CompanyId"", ""State"", ""BillDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_bills_tenant_company_supplier_bill_date
                ON accounting.supplier_bills (""TenantId"", ""CompanyId"", ""SupplierId"", ""BillDate"");
            ");

            // Payments search filters: TenantId, CompanyId, State, PaymentDate, PartyId, Direction
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payments_tenant_company_state
                ON accounting.payments (""TenantId"", ""CompanyId"", ""State"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payments_tenant_company_payment_date
                ON accounting.payments (""TenantId"", ""CompanyId"", ""PaymentDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payments_tenant_company_state_payment_date
                ON accounting.payments (""TenantId"", ""CompanyId"", ""State"", ""PaymentDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payments_tenant_company_party
                ON accounting.payments (""TenantId"", ""CompanyId"", ""PartyId"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payments_tenant_company_direction
                ON accounting.payments (""TenantId"", ""CompanyId"", ""Direction"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payments_tenant_company_state_party
                ON accounting.payments (""TenantId"", ""CompanyId"", ""State"", ""PartyId"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_payments_tenant_company_direction_party
                ON accounting.payments (""TenantId"", ""CompanyId"", ""Direction"", ""PartyId"");
            ");

            // BudgetPlanLines search filters: TenantId, CompanyId, BudgetId (BudgetPlanId), AccountId
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_budget_plan_lines_tenant_company_budget_account
                ON accounting.budget_plan_lines (""TenantId"", ""CompanyId"", ""BudgetPlanId"", ""AccountId"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_budget_plan_lines_tenant_company_budget
                ON accounting.budget_plan_lines (""TenantId"", ""CompanyId"", ""BudgetPlanId"");
            ");

            // BudgetPlans search filters: TenantId, CompanyId, FiscalPeriodId, State
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_budget_plans_tenant_company_fiscal_period_state
                ON accounting.budget_plans (""TenantId"", ""CompanyId"", ""FiscalPeriodId"", ""State"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_budget_plans_tenant_company_state
                ON accounting.budget_plans (""TenantId"", ""CompanyId"", ""State"");
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_journal_entries_tenant_company_state;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_journal_entries_tenant_company_business_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_journal_entries_tenant_company_state_business_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_journal_entries_tenant_company_created_at;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_customer_invoices_tenant_company_state;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_customer_invoices_tenant_company_customer_state;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_customer_invoices_tenant_company_invoice_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_customer_invoices_tenant_company_due_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_customer_invoices_tenant_company_state_invoice_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_customer_invoices_tenant_company_customer_invoice_date;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_supplier_bills_tenant_company_state;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_supplier_bills_tenant_company_supplier_state;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_supplier_bills_tenant_company_bill_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_supplier_bills_tenant_company_due_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_supplier_bills_tenant_company_state_bill_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_supplier_bills_tenant_company_supplier_bill_date;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_payments_tenant_company_state;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_payments_tenant_company_payment_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_payments_tenant_company_state_payment_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_payments_tenant_company_party;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_payments_tenant_company_direction;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_payments_tenant_company_state_party;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_payments_tenant_company_direction_party;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_budget_plan_lines_tenant_company_budget_account;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_budget_plan_lines_tenant_company_budget;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_budget_plans_tenant_company_fiscal_period_state;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_budget_plans_tenant_company_state;");
        }
    }
}