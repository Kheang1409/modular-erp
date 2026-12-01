using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Contacts.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTrigramIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Trigram indexes for ILike search with leading wildcards
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_display_name_trgm
                ON contacts.contacts USING gin (""DisplayName"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_email_trgm
                ON contacts.contacts USING gin (""Email"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_phone_trgm
                ON contacts.contacts USING gin (""Phone"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contacts_tax_number_trgm
                ON contacts.contacts USING gin (""TaxNumber"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contact_emails_address_trgm
                ON contacts.contact_emails USING gin (""Address"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_contact_phones_number_trgm
                ON contacts.contact_phones USING gin (""Number"" gin_trgm_ops);
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_display_name_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_email_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_phone_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contacts_tax_number_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contact_emails_address_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS contacts.ix_contact_phones_number_trgm;");
        }
    }
}