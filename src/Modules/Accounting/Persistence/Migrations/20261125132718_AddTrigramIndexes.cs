using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Accounting.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTrigramIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Trigram indexes for ILike search with leading wildcards - JournalEntry
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_accounting_journal_entries_number_trgm
                ON accounting.journal_entries USING gin (""Number"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_accounting_journal_entries_description_trgm
                ON accounting.journal_entries USING gin (""Description"" gin_trgm_ops);
            ");

            // Trigram indexes for CustomerInvoice search
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_accounting_customer_invoices_number_trgm
                ON accounting.customer_invoices USING gin (""Number"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_accounting_customer_invoices_customer_name_trgm
                ON accounting.customer_invoices USING gin (""CustomerName"" gin_trgm_ops);
            ");

            // Trigram indexes for SupplierBill search
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_accounting_supplier_bills_number_trgm
                ON accounting.supplier_bills USING gin (""Number"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_accounting_supplier_bills_supplier_name_trgm
                ON accounting.supplier_bills USING gin (""SupplierName"" gin_trgm_ops);
            ");

            // Trigram indexes for Payment search
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_accounting_payments_number_trgm
                ON accounting.payments USING gin (""Number"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_accounting_payments_party_name_trgm
                ON accounting.payments USING gin (""PartyName"" gin_trgm_ops);
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_accounting_journal_entries_number_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_accounting_journal_entries_description_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_accounting_customer_invoices_number_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_accounting_customer_invoices_customer_name_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_accounting_supplier_bills_number_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_accounting_supplier_bills_supplier_name_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_accounting_payments_number_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS accounting.ix_accounting_payments_party_name_trgm;");
        }
    }
}