using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Sales.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTrigramIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Trigram indexes for ILike search with leading wildcards - Quotations
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_sales_quotations_number_trgm
                ON sales.quotations USING gin (""Number"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_sales_quotations_customer_name_trgm
                ON sales.quotations USING gin (""CustomerName"" gin_trgm_ops);
            ");

            // Trigram indexes for ILike search with leading wildcards - SalesOrders
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_sales_sales_orders_number_trgm
                ON sales.sales_orders USING gin (""Number"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_sales_sales_orders_customer_name_trgm
                ON sales.sales_orders USING gin (""CustomerName"" gin_trgm_ops);
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_sales_quotations_number_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_sales_quotations_customer_name_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_sales_sales_orders_number_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS sales.ix_sales_sales_orders_customer_name_trgm;");
        }
    }
}