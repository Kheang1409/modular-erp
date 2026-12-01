using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Erp.Modules.Hcm.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTrigramIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Trigram indexes for ILike search with leading wildcards - Employees
            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_hcm_employees_full_name_trgm
                ON hcm.employees USING gin (""FullName"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_hcm_employees_employee_number_trgm
                ON hcm.employees USING gin (""EmployeeNumber"" gin_trgm_ops);
            ");

            migrationBuilder.Sql(@"
                CREATE INDEX IF NOT EXISTS ix_hcm_employees_email_trgm
                ON hcm.employees USING gin (""Email"" gin_trgm_ops);
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_hcm_employees_full_name_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_hcm_employees_employee_number_trgm;");
            migrationBuilder.Sql("DROP INDEX IF EXISTS hcm.ix_hcm_employees_email_trgm;");
        }
    }
}