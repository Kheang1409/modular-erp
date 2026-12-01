using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Contacts.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompositeIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Composite indexes for multi-column query patterns (MED-01)
            // Contacts search filters: TenantId, CompanyId, IsArchived, Kind, IsCustomer, IsSupplier
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_tenant_company_archived
                ON contacts.contacts (""TenantId"", ""CompanyId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_tenant_company_kind_archived
                ON contacts.contacts (""TenantId"", ""CompanyId"", ""Kind"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_tenant_company_is_customer_archived
                ON contacts.contacts (""TenantId"", ""CompanyId"", ""IsCustomer"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_tenant_company_is_supplier_archived
                ON contacts.contacts (""TenantId"", ""CompanyId"", ""IsSupplier"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_tenant_company_kind_is_customer_archived
                ON contacts.contacts (""TenantId"", ""CompanyId"", ""Kind"", ""IsCustomer"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_tenant_company_kind_is_supplier_archived
                ON contacts.contacts (""TenantId"", ""CompanyId"", ""Kind"", ""IsSupplier"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_tenant_company_is_customer_is_supplier_archived
                ON contacts.contacts (""TenantId"", ""CompanyId"", ""IsCustomer"", ""IsSupplier"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_tenant_company_kind_is_customer_is_supplier_archived
                ON contacts.contacts (""TenantId"", ""CompanyId"", ""Kind"", ""IsCustomer"", ""IsSupplier"", ""IsArchived"");
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_tenant_company_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_tenant_company_kind_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_tenant_company_is_customer_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_tenant_company_is_supplier_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_tenant_company_kind_is_customer_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_tenant_company_kind_is_supplier_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_tenant_company_is_customer_is_supplier_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_tenant_company_kind_is_customer_is_supplier_archived;");
        }
    }
}