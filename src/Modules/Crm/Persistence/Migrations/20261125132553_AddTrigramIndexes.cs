using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Crm.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTrigramIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Trigram indexes for ILike search with leading wildcards - Leads
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_crm_leads_title_trgm
                ON crm.leads USING gin (""Title"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_crm_leads_email_trgm
                ON crm.leads USING gin (""Email"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_crm_leads_source_trgm
                ON crm.leads USING gin (""Source"" gin_trgm_ops);
            ");

            // Trigram indexes for ILike search with leading wildcards - Opportunities
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_crm_opportunities_title_trgm
                ON crm.opportunities USING gin (""Title"" gin_trgm_ops);
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_crm_leads_title_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_crm_leads_email_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_crm_leads_source_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_crm_opportunities_title_trgm;");
        }
    }
}