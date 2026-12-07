using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HookRelay.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddClaimIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Events_Claimable_NextAttemptAt",
                schema: "relay",
                table: "Events",
                column: "NextAttemptAt",
                filter: "[Status] IN (N'Pending', N'Retrying')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Events_Claimable_NextAttemptAt",
                schema: "relay",
                table: "Events");
        }
    }
}
