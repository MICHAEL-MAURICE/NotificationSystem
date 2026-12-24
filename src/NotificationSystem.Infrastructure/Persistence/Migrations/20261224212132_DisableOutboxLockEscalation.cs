using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace NotificationSystem.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DisableOutboxLockEscalation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Without this, a statement holding about 5,000 row locks escalates to a table lock, which would block the
            // API's inserts and every other publisher.
            migrationBuilder.Sql("ALTER TABLE dbo.OutboxMessages SET (LOCK_ESCALATION = DISABLE);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE dbo.OutboxMessages SET (LOCK_ESCALATION = TABLE);");
        }
    }
}
