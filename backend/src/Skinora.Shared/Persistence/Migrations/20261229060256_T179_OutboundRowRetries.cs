using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skinora.Shared.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class T179_OutboundRowRetries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "OutboundRowRetries",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BlockchainTransactionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Network = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    PreviousTxHash = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    RowFingerprint = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    ProposalEvidence = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: false),
                    DecisionEvidence = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    ProposedByAdminId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DecidedByAdminId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DecidedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DecisionNote = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboundRowRetries", x => x.Id);
                    table.CheckConstraint("CK_OutboundRowRetries_Approved_DifferentAdmin", "([Status] <> 'APPROVED') OR ([DecidedByAdminId] IS NOT NULL AND [DecidedByAdminId] <> [ProposedByAdminId])");
                    table.CheckConstraint("CK_OutboundRowRetries_Approved_Evidence", "([Status] <> 'APPROVED') OR ([DecisionEvidence] IS NOT NULL)");
                    table.CheckConstraint("CK_OutboundRowRetries_Decision_Fields", "([Status] = 'PROPOSED' AND [DecidedByAdminId] IS NULL AND [DecidedAt] IS NULL) OR ([Status] <> 'PROPOSED' AND [DecidedByAdminId] IS NOT NULL AND [DecidedAt] IS NOT NULL)");
                    table.CheckConstraint("CK_OutboundRowRetries_Network_Known", "[Network] IN ('TRON', 'ETHEREUM')");
                    table.ForeignKey(
                        name: "FK_OutboundRowRetries_BlockchainTransactions_BlockchainTransactionId",
                        column: x => x.BlockchainTransactionId,
                        principalTable: "BlockchainTransactions",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_OutboundRowRetries_Users_DecidedByAdminId",
                        column: x => x.DecidedByAdminId,
                        principalTable: "Users",
                        principalColumn: "Id");
                    table.ForeignKey(
                        name: "FK_OutboundRowRetries_Users_ProposedByAdminId",
                        column: x => x.ProposedByAdminId,
                        principalTable: "Users",
                        principalColumn: "Id");
                });

            migrationBuilder.CreateIndex(
                name: "IX_OutboundRowRetries_BlockchainTransactionId_DecidedAt",
                table: "OutboundRowRetries",
                columns: new[] { "BlockchainTransactionId", "DecidedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_OutboundRowRetries_DecidedByAdminId",
                table: "OutboundRowRetries",
                column: "DecidedByAdminId");

            migrationBuilder.CreateIndex(
                name: "IX_OutboundRowRetries_ProposedByAdminId",
                table: "OutboundRowRetries",
                column: "ProposedByAdminId");

            migrationBuilder.CreateIndex(
                name: "IX_OutboundRowRetries_Status",
                table: "OutboundRowRetries",
                column: "Status");

            migrationBuilder.CreateIndex(
                name: "UQ_OutboundRowRetries_Row_Open",
                table: "OutboundRowRetries",
                column: "BlockchainTransactionId",
                unique: true,
                filter: "[Status] = 'PROPOSED'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The record of a two-person money decision — and the only place that
            // still knows a reopened row's reverted hash: without it the Ethereum
            // service answers the row with its old transaction and sends nothing.
            migrationBuilder.Sql(@"
IF EXISTS (SELECT 1 FROM OutboundRowRetries)
    THROW 50179, 'T179 Down refused: OutboundRowRetries holds retry records. Export them (and keep the AuditLog) before rolling back.', 1;");

            migrationBuilder.DropTable(
                name: "OutboundRowRetries");
        }
    }
}
