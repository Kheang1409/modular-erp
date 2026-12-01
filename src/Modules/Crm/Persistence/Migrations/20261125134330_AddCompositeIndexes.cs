using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Crm.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCompositeIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Composite indexes for multi-column query patterns (MED-01)
            // Leads search filters: TenantId, CompanyId, IsArchived, State, AssignedUserId
            // Note: Index on (tenant_id, company_id, state, is_archived) already exists from InitialCrm migration (20260915004453)
            // Note: Index on (tenant_id, company_id, assigned_user_id) already exists from InitialCrm migration (20260915004453)
            // Note: Index on (tenant_id, company_id, contact_id) already exists from InitialCrm migration (20260915004453)
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_leads_tenant_company_archived
                ON crm.leads (""TenantId"", ""CompanyId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_leads_tenant_company_assigned_user_archived
                ON crm.leads (""TenantId"", ""CompanyId"", ""AssignedUserId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_leads_tenant_company_state_assigned_user_archived
                ON crm.leads (""TenantId"", ""CompanyId"", ""State"", ""AssignedUserId"", ""IsArchived"");
            ");

            // Opportunities search filters: TenantId, CompanyId, IsArchived, State, StageId, AssignedUserId
            // Note: Index on (tenant_id, company_id, state, is_archived) already exists from OpportunitiesAndPipelineStages migration (20260915020820)
            // Note: Unique index on (tenant_id, company_id, source_lead_id) already exists from OpportunitiesAndPipelineStages migration (20260915020820)
            // Note: Index on (tenant_id, company_id, contact_id) already exists from OpportunitiesAndPipelineStages migration (20260915020820)
            // Note: Index on (tenant_id, company_id, stage_id) already exists from OpportunitiesAndPipelineStages migration (20260915020820)
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_opportunities_tenant_company_archived
                ON crm.opportunities (""TenantId"", ""CompanyId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_opportunities_tenant_company_stage_archived
                ON crm.opportunities (""TenantId"", ""CompanyId"", ""StageId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_opportunities_tenant_company_assigned_user_archived
                ON crm.opportunities (""TenantId"", ""CompanyId"", ""AssignedUserId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_opportunities_tenant_company_state_stage_archived
                ON crm.opportunities (""TenantId"", ""CompanyId"", ""State"", ""StageId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_opportunities_tenant_company_state_assigned_user_archived
                ON crm.opportunities (""TenantId"", ""CompanyId"", ""State"", ""AssignedUserId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_opportunities_tenant_company_stage_assigned_user_archived
                ON crm.opportunities (""TenantId"", ""CompanyId"", ""StageId"", ""AssignedUserId"", ""IsArchived"");
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_opportunities_tenant_company_state_stage_assigned_user_archived
                ON crm.opportunities (""TenantId"", ""CompanyId"", ""State"", ""StageId"", ""AssignedUserId"", ""IsArchived"");
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_leads_tenant_company_archived;");
            // ix_leads_tenant_company_state_archived managed by InitialCrm migration (20260915004453)
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_leads_tenant_company_assigned_user_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_leads_tenant_company_state_assigned_user_archived;");

            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_opportunities_tenant_company_archived;");
            // ix_opportunities_tenant_company_state_archived managed by OpportunitiesAndPipelineStages migration (20260915020820)
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_opportunities_tenant_company_stage_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_opportunities_tenant_company_assigned_user_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_opportunities_tenant_company_state_stage_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_opportunities_tenant_company_state_assigned_user_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_opportunities_tenant_company_stage_assigned_user_archived;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS crm.ix_opportunities_tenant_company_state_stage_assigned_user_archived;");
        }
    }
}