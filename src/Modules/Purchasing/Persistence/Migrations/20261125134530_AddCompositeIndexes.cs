using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Purchasing.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompositeIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Composite indexes for multi-column query patterns (MED-01)

            // PurchaseOrders search filters: TenantId, CompanyId, IsArchived, State
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_purchase_orders_tenant_company_archived
                ON purchasing.purchase_orders (""TenantId"", ""CompanyId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_purchase_orders_tenant_company_state_archived
                ON purchasing.purchase_orders (""TenantId"", ""CompanyId"", ""State"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_purchase_orders_tenant_company_order_date
                ON purchasing.purchase_orders (""TenantId"", ""CompanyId"", ""OrderDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_purchase_orders_tenant_company_expected_delivery
                ON purchasing.purchase_orders (""TenantId"", ""CompanyId"", ""ExpectedDeliveryDate"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_purchase_orders_tenant_company_supplier_archived
                ON purchasing.purchase_orders (""TenantId"", ""CompanyId"", ""SupplierId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_purchase_orders_tenant_company_state_supplier_archived
                ON purchasing.purchase_orders (""TenantId"", ""CompanyId"", ""State"", ""SupplierId"", ""IsArchived"");
            ");

            // SupplierContracts search filters: TenantId, CompanyId, State, SupplierId
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_contracts_tenant_company_state
                ON purchasing.supplier_contracts (""TenantId"", ""CompanyId"", ""State"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_contracts_tenant_company_supplier_state
                ON purchasing.supplier_contracts (""TenantId"", ""CompanyId"", ""SupplierId"", ""State"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_contracts_tenant_company_start_end
                ON purchasing.supplier_contracts (""TenantId"", ""CompanyId"", ""StartsOn"", ""EndsOn"");
            ");

            // SupplierEvaluations search filters: TenantId, CompanyId, SupplierId, AssessedOn
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_evaluations_tenant_company_supplier_assessed
                ON purchasing.supplier_evaluations (""TenantId"", ""CompanyId"", ""SupplierId"", ""AssessedOn"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_evaluations_tenant_company_supplier
                ON purchasing.supplier_evaluations (""TenantId"", ""CompanyId"", ""SupplierId"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_supplier_evaluations_tenant_company_assessed
                ON purchasing.supplier_evaluations (""TenantId"", ""CompanyId"", ""AssessedOn"");
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_purchase_orders_tenant_company_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_purchase_orders_tenant_company_state_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_purchase_orders_tenant_company_order_date;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_purchase_orders_tenant_company_expected_delivery;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_purchase_orders_tenant_company_supplier_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_purchase_orders_tenant_company_state_supplier_archived;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_supplier_contracts_tenant_company_state;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_supplier_contracts_tenant_company_supplier_state;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_supplier_contracts_tenant_company_start_end;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_supplier_evaluations_tenant_company_supplier_assessed;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_supplier_evaluations_tenant_company_supplier;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_supplier_evaluations_tenant_company_assessed;");
        }
    }
}