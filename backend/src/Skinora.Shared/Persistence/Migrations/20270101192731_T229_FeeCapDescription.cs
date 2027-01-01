using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Skinora.Shared.Persistence.Migrations
{
    /// <summary>
    /// T229 — the admin panel text of the Ethereum fee cap said that refunds do not
    /// wait; they do (08 §3.7.7, T152). Text only: the value is not touched.
    /// </summary>
    public partial class T229_FeeCapDescription : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000047"),
                column: "Description",
                value: "Ethereum'da platformun üstlendiği ağ ücreti tavanı (USD, gönderim başına): sweep işlemi (yakıt + sweep) ve payout için ayrı ayrı; satış başı en çok 1,00 $. Tavanın üstünde sweep, payout, iade ve soğuk aktarım gönderilmez, bekler; ücret tavanın altına inince kendiliğinden gönderilir (08 §3.7.7; T142 ölçümü — 30 günün p99'u satış başı 1,73 $, tavanın üstünde geçen süre %3,1).");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateData(
                table: "SystemSettings",
                keyColumn: "Id",
                keyValue: new Guid("0aa51010-0000-0000-0000-000000000047"),
                column: "Description",
                value: "Ethereum'da platformun üstlendiği ağ ücreti tavanı (USD, gönderim başına): sweep işlemi (yakıt + sweep) ve payout için ayrı ayrı; satış başı en çok 1,00 $. Tavanın üstünde sweep/payout bekler, iade beklemez (08 §3.7.7; T142 ölçümü — 30 günün p99'u satış başı 1,73 $, tavanın üstünde geçen süre %3,1).");
        }
    }
}
