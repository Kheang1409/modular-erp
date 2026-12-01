using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Products.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTrigramIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Trigram indexes for ILike search with leading wildcards
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_products_name_trgm
                ON products.products USING gin (""Name"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_products_sku_trgm
                ON products.products USING gin (""Sku"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_products_barcode_trgm
                ON products.products USING gin (""Barcode"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_products_description_trgm
                ON products.products USING gin (""Description"" gin_trgm_ops);
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS products.ix_products_name_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS products.ix_products_sku_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS products.ix_products_barcode_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS products.ix_products_description_trgm;");
        }
    }
}