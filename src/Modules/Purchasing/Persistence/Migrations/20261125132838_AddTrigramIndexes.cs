using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Purchasing.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTrigramIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Trigram indexes for ILike search with leading wildcards - PurchaseOrders
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_purchasing_purchase_orders_number_trgm
                ON purchasing.purchase_orders USING gin (""Number"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_purchasing_purchase_orders_supplier_name_trgm
                ON purchasing.purchase_orders USING gin (""SupplierName"" gin_trgm_ops);
            ");

            // Trigram indexes for SupplierContract search
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_purchasing_supplier_contracts_contract_number_trgm
                ON purchasing.supplier_contracts USING gin (""ContractNumber"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_purchasing_supplier_contracts_title_trgm
                ON purchasing.supplier_contracts USING gin (""Title"" gin_trgm_ops);
            ");

            // Trigram indexes for SupplierEvaluation search
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_purchasing_supplier_evaluations_supplier_name_trgm
                ON purchasing.supplier_evaluations USING gin (""SupplierName"" gin_trgm_ops);
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_purchasing_purchase_orders_number_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_purchasing_purchase_orders_supplier_name_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_purchasing_supplier_contracts_contract_number_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_purchasing_supplier_contracts_title_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS purchasing.ix_purchasing_supplier_evaluations_supplier_name_trgm;");
        }
    }
}