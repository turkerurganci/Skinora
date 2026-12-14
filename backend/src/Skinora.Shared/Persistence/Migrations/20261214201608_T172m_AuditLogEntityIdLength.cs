using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skinora.Shared.Persistence.Migrations
{
    /// <summary>
    /// T172m (backlog <c>SettingAuditEntityIdTooShort</c>) — <c>AuditLogs.EntityId</c>
    /// nvarchar(50) → nvarchar(100), the length of <c>SystemSettings.Key</c>. A
    /// setting change is audited with its key as EntityId; the two 51-character
    /// keys (<c>blockchain.ethereum.fuel_wallet_eth_balance_minimum</c>,
    /// <c>blockchain.ethereum.deposit_refund_daily_limit_usdt</c>) could not be
    /// saved from the admin panel (500, "String or binary data would be
    /// truncated" — T172 rehearsal). Widening only: no row changes. EF's SQL
    /// drops <c>IX_AuditLogs_EntityType_EntityId</c>, alters the column and
    /// recreates the index, all inside the migration's transaction (the index
    /// rebuild is the only cost that grows with the table).
    /// </summary>
    /// <remarks>
    /// Down narrows the column back to 50 and fails if an audit row longer than
    /// 50 has been written since — audit rows are append-only and must not be
    /// truncated, so that failure is the intended outcome.
    /// </remarks>
    public partial class T172m_AuditLogEntityIdLength : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "EntityId",
                table: "AuditLogs",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(50)",
                oldMaxLength: 50);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "EntityId",
                table: "AuditLogs",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "nvarchar(100)",
                oldMaxLength: 100);
        }
    }
}
