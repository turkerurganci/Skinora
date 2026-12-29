using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Skinora.Shared.Enums;
using Skinora.Shared.Tests.Integration;
using Skinora.Transactions.Domain.Entities;
using Skinora.Users.Domain.Entities;
using static Skinora.API.Tests.Integration.NetworkDimension.NetworkDimensionTestSupport;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T179 — migration rehearsal for <c>T179_OutboundRowRetries</c> on real SQL
/// Server (06 §3.8c): the table with its CHECKs and its one-open-request index;
/// rolling forward touches no existing row; Down drops an empty table and is
/// refused while a record exists (it holds the reverted hash the Ethereum
/// service must be told).
/// </summary>
public class OutboundRowRetryMigrationRehearsalTests : IntegrationTestBase
{
    private const string Suffix = "_T179_OutboundRowRetries";
    private const string TableQuery = "SELECT name AS Value FROM sys.tables WHERE name = 'OutboundRowRetries'";

    protected override bool UseMigrations => true;

    static OutboundRowRetryMigrationRehearsalTests() => RegisterAllModules();

    private User _admin = null!;
    private BlockchainTransaction _row = null!;

    private string MigrationBefore()
    {
        var all = Context.Database.GetMigrations().ToList();
        var index = all.FindIndex(m => m.EndsWith(Suffix, StringComparison.Ordinal));
        Assert.True(index > 0, "T179 migration not found in the assembly.");
        return all[index - 1];
    }

    private async Task MigrateToAsync(string? target)
    {
        await using var ctx = CreateContext();
        await ctx.GetService<IMigrator>().MigrateAsync(target);
    }

    private async Task<List<string?>> QueryAsync(string sql)
    {
        await using var ctx = CreateContext();
        return await ctx.Database.SqlQueryRaw<string?>(sql).ToListAsync();
    }

    private async Task SeedFailedRowAsync()
    {
        await using var ctx = CreateContext();
        _admin = new User { Id = Guid.NewGuid(), SteamId = "76561198000001795", SteamDisplayName = "T179 rehearsal" };
        var tx = NewTransaction(_admin.Id, network: BlockchainNetwork.ETHEREUM);
        ctx.Set<User>().Add(_admin);
        ctx.Set<Transaction>().Add(tx);
        await ctx.SaveChangesAsync();
        _row = new BlockchainTransaction
        {
            Id = Guid.NewGuid(),
            TransactionId = tx.Id,
            Network = BlockchainNetwork.ETHEREUM,
            Type = BlockchainTransactionType.SELLER_PAYOUT,
            TxHash = "0x" + new string('a', 64),
            FromAddress = EvmChecksummed2,
            ToAddress = EvmChecksummed,
            Amount = 50m,
            Token = StablecoinType.USDT,
            Status = BlockchainTransactionStatus.FAILED,
            CreatedAt = DateTime.UtcNow,
        };
        ctx.Set<BlockchainTransaction>().Add(_row);
        await ctx.SaveChangesAsync();
    }

    private async Task<int?> InsertErrorAsync(
        string status = "PROPOSED", string decidedBy = "NULL", string decidedAt = "NULL", string evidence = "NULL",
        string network = "ETHEREUM")
    {
        await using var ctx = CreateContext();
        var error = await Record.ExceptionAsync(() => ctx.Database.ExecuteSqlRawAsync($@"
            INSERT INTO OutboundRowRetries
                (Id, BlockchainTransactionId, Network, RowFingerprint, Reason, ProposalEvidence, DecisionEvidence, Status,
                 ProposedByAdminId, DecidedByAdminId, DecidedAt, CreatedAt, UpdatedAt)
            VALUES (NEWID(), '{_row.Id}', '{network}', 'f', 'rehearsal', 'x', {evidence}, '{status}',
                    '{_admin.Id}', {decidedBy}, {decidedAt}, SYSUTCDATETIME(), SYSUTCDATETIME())"));
        return error is null ? null : Assert.IsType<SqlException>(error).Number;
    }

    [Fact]
    public async Task TheTable_RefusesARecordThatBreaksTheTwoPersonRule()
    {
        await SeedFailedRowAsync();
        const int check = 547, unique = 2601;
        Assert.Equal(check, await InsertErrorAsync("APPROVED", $"'{_admin.Id}'", "SYSUTCDATETIME()", "'x'")); // same admin
        Assert.Equal(check, await InsertErrorAsync("APPROVED"));
        Assert.Equal(check, await InsertErrorAsync("REJECTED"));
        Assert.Equal(check, await InsertErrorAsync("PROPOSED", $"'{_admin.Id}'", "SYSUTCDATETIME()"));
        Assert.Equal(check, await InsertErrorAsync(network: "SOLANA"));

        await using (var ctx = CreateContext())
        {
            var other = new User { Id = Guid.NewGuid(), SteamId = "76561198000001796", SteamDisplayName = "T179 other" };
            ctx.Set<User>().Add(other);
            await ctx.SaveChangesAsync();
            Assert.Equal(check, await InsertErrorAsync("APPROVED", $"'{other.Id}'", "SYSUTCDATETIME()")); // no evidence
            Assert.Null(await InsertErrorAsync("APPROVED", $"'{other.Id}'", "SYSUTCDATETIME()", "'x'"));
        }
        Assert.Null(await InsertErrorAsync());
        Assert.Equal(unique, await InsertErrorAsync());                                 // one open request per row
        Assert.Null(await InsertErrorAsync("REJECTED", $"'{_admin.Id}'", "SYSUTCDATETIME()")); // withdrawn by its author
    }

    [Fact]
    public async Task Down_AndForwardAgain_LeaveTheRowsAlone_AndADownWithARecordIsRefused()
    {
        await SeedFailedRowAsync();
        var rowQuery = $"SELECT CONCAT(Status, '|', TxHash) AS Value FROM BlockchainTransactions WHERE Id = '{_row.Id}'";
        await MigrateToAsync(MigrationBefore());
        Assert.Empty(await QueryAsync(TableQuery));

        await MigrateToAsync(null);
        Assert.Single(await QueryAsync(TableQuery));
        Assert.Equal("FAILED|" + _row.TxHash, Assert.Single(await QueryAsync(rowQuery)));

        Assert.Null(await InsertErrorAsync());
        var ex = await Assert.ThrowsAsync<SqlException>(() => MigrateToAsync(MigrationBefore()));
        Assert.Equal(50179, ex.Number);
        Assert.Contains(await Context.Database.GetAppliedMigrationsAsync(), m => m.EndsWith(Suffix, StringComparison.Ordinal));
        Assert.Equal("1", Assert.Single(await QueryAsync(
            "SELECT CAST(COUNT(*) AS nvarchar(10)) AS Value FROM OutboundRowRetries")));
    }
}
