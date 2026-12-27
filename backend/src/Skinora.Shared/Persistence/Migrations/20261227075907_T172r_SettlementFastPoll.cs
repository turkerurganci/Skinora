using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skinora.Shared.Persistence.Migrations
{
    /// <summary>
    /// T172r (⚠ PARA) — fast settlement reads around the end of Trade Protection
    /// (02 §4.5.1): the column that keeps a pair of sightings completed before
    /// <c>PayoutEligibleAt</c>, and the second-sighting gap 60 → 10 minutes
    /// (owner decision, 2026-12-27).
    /// </summary>
    /// <remarks>
    /// The gap is an admin-tunable setting, so only a row still at the old seed
    /// moves; a value an operator chose stays (same rule as T169a, T172g).
    /// </remarks>
    public partial class T172r_SettlementFastPoll : Migration
    {
        private const string SecondSightingKey = "settlement.unprotected_second_sighting_minutes";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "SettlementSightingsCompletedAt",
                table: "Transactions",
                type: "datetime2",
                nullable: true);

            migrationBuilder.UpdateData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000054"),
                column: "Description",
                value: "Mutabakatta eşyanın izi alıcının korumasız bağlamında (2) iki AYRI okumada görülmeli; iki görüş arasındaki en kısa süre (dakika, T172g; T172r: 60 → 10). Tek bayat/aykırı okumaya ve sınırdan hemen önce başlatılmış bir geri almanın görünüme gecikmeli yansımasına karşı. Anormal bir okumanın admin'e gitmesi için de aynı süre geçmiş olmalı. 0 ya da geçersiz değer varsayılana (10) düşer — asla 'tek görüş yeter'e değil.");

            SetIfStillDefault(migrationBuilder, SecondSightingKey, "10", oldValue: "60");

            migrationBuilder.UpdateData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000055"),
                column: "Description",
                value: "Mutabakat penceresindeki bir işlemin alıcının teklif listesinin kaç dakikada bir yeniden okunacağı (T172g). Yalnız sık okuma penceresi (PayoutEligibleAt − 10 dk ile + 2 sa arası, 20 sn'de bir; T172r) dışında geçerlidir. Her okuma platform hesabının hız sınırlı kuyruğundan (08 §2.6) iki istek harcar.");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "SettlementSightingsCompletedAt",
                table: "Transactions");

            migrationBuilder.UpdateData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000054"),
                column: "Description",
                value: "Mutabakatta eşyanın izi alıcının korumasız bağlamında (2) iki AYRI okumada görülmeli; iki görüş arasındaki en kısa süre (dakika, T172g). Tek bayat/aykırı okumaya ve sınırdan hemen önce başlatılmış bir geri almanın görünüme gecikmeli yansımasına karşı. Büyütülebilir; 0 ya da geçersiz değer varsayılana (60) düşer — asla 'tek görüş yeter'e değil.");

            SetIfStillDefault(migrationBuilder, SecondSightingKey, "60", oldValue: "10");

            migrationBuilder.UpdateData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000055"),
                column: "Description",
                value: "Mutabakat penceresindeki bir işlemin alıcının teklif listesinin kaç dakikada bir yeniden okunacağı (T172g). Her okuma platform hesabının hız sınırlı kuyruğundan (08 §2.6) iki istek harcar.");
        }

        private static void SetIfStillDefault(
            MigrationBuilder migrationBuilder, string key, string newValue, string oldValue) =>
            migrationBuilder.Sql(
                $"UPDATE [SystemSettings] SET [Value] = N'{newValue}', [UpdatedAt] = SYSUTCDATETIME() " +
                $"WHERE [Key] = N'{key}' AND [IsConfigured] = 1 AND [Value] = N'{oldValue}';");
    }
}
