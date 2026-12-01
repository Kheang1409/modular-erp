using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Products.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompositeIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Composite indexes for multi-column query patterns (MED-01)
            // Products search filters: TenantId, CompanyId, IsArchived, Type, TracksInventory
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_products_tenant_company_archived
                ON products.products (""TenantId"", ""CompanyId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_products_tenant_company_type_archived
                ON products.products (""TenantId"", ""CompanyId"", ""Type"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_products_tenant_company_tracks_inventory_archived
                ON products.products (""TenantId"", ""CompanyId"", ""TracksInventory"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_products_tenant_company_type_tracks_inventory_archived
                ON products.products (""TenantId"", ""CompanyId"", ""Type"", ""TracksInventory"", ""IsArchived"");
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS products.ix_products_tenant_company_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS products.ix_products_tenant_company_type_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS products.ix_products_tenant_company_tracks_inventory_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS products.ix_products_tenant_company_type_tracks_inventory_archived;");
        }
    }
}