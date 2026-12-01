using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Sales.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompositeIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Composite indexes for multi-column query patterns (MED-01)

            // Quotations search filters: TenantId, CompanyId, IsArchived, State
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_quotations_tenant_company_archived
                ON sales.quotations (""TenantId"", ""CompanyId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_quotations_tenant_company_state_archived
                ON sales.quotations (""TenantId"", ""CompanyId"", ""State"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_quotations_tenant_company_quotation_date
                ON sales.quotations (""TenantId"", ""CompanyId"", ""QuotationDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_quotations_tenant_company_valid_until
                ON sales.quotations (""TenantId"", ""CompanyId"", ""ValidUntil"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_quotations_tenant_company_customer_archived
                ON sales.quotations (""TenantId"", ""CompanyId"", ""CustomerId"", ""IsArchived"");
            ");

            // SalesOrders search filters: TenantId, CompanyId, State
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_sales_orders_tenant_company_state
                ON sales.sales_orders (""TenantId"", ""CompanyId"", ""State"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_sales_orders_tenant_company_order_date
                ON sales.sales_orders (""TenantId"", ""CompanyId"", ""OrderDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_sales_orders_tenant_company_state_order_date
                ON sales.sales_orders (""TenantId"", ""CompanyId"", ""State"", ""OrderDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_sales_orders_tenant_company_customer
                ON sales.sales_orders (""TenantId"", ""CompanyId"", ""CustomerId"");
            ");

            // Note: Unique index on (tenant_id, company_id, source_quotation_id) already exists from SalesOrders migration (20260915065641)
            // Note: Unique index on (tenant_id, company_id, number) already exists from SalesOrders migration (20260915065641)
            // Note: Index on (tenant_id, company_id, state, updated_at_utc) already exists from SalesOrders migration (20260915065641)
            // DbContext defines unique index on (TenantId, CompanyId, SourceQuotationId) for SalesOrder
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_quotations_tenant_company_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_quotations_tenant_company_state_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_quotations_tenant_company_quotation_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_quotations_tenant_company_valid_until;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_quotations_tenant_company_customer_archived;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_sales_orders_tenant_company_state;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_sales_orders_tenant_company_order_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_sales_orders_tenant_company_state_order_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_sales_orders_tenant_company_customer;");
            // ix_sales_orders_tenant_company_source_quotation (unique) managed by SalesOrders migration (20260915065641)
        }
    }
}