using Microsoft.EntityFrameworkCore;
using Skinora.API.Services.WalletClosures;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Transfers;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T220 (⚠ PARA) — yeniden gönderme aracı (T179) sıcak cüzdandan çıkan TRON
/// alıcı iadesini doğru gönderende arar: sıcak cüzdandan ya da depozitten
/// gitmiş bir iade görülür, ikinci kez gönderilmez.
/// </summary>
public sealed class TronHotWalletRefundRetryTests : OutboundRowRetryScenario
{
    private const BlockchainNetwork Tron = BlockchainNetwork.TRON;

    /// <summary>
    /// İade gitmiş, satır "gitmedi" diyor. Satırda hangi gönderen yazılı olursa
    /// olsun (depozit, sıcak cüzdan, hiçbiri) gerçek gönderende bulunur.
    /// </summary>
    [Theory]
    [InlineData("hot", "hot")]
    [InlineData("hot", "deposit")]
    [InlineData("hot", "none")]
    [InlineData("deposit", "hot")]
    [InlineData("deposit", "deposit")]
    [InlineData("deposit", "none")]
    public async Task A_Refund_That_Left_Is_Found_Whichever_Account_It_Left(string leftFrom, string recorded)
    {
        var (tx, refund) = await SeedFailedRefundAsync();
        var deposit = await DepositAsync(tx);
        await SetSenderAsync(refund, recorded switch { "hot" => TronHot, "deposit" => deposit, _ => string.Empty });
        refund = await ReloadRowAsync(refund.Id);
        var left = Chain.Put(Tron, leftFrom == "hot" ? TronHot : deposit, refund.ToAddress, refund.Amount,
            at: refund.CreatedAt.AddMinutes(5));

        await AssertRefusedAsync(RetryError.UnmatchedTransferFound, refund, () => ProposeAsync(refund.Id));

        Assert.Contains(left.Hash, (await AuditValuesAsync(AuditAction.OUTBOUND_ROW_RETRY_REFUSED))[^1].GetRawText());
        Assert.Empty(Chain.Requests);
    }

    /// <summary>Zincirde iz yoksa satır yeniden açılır ve sıcak cüzdandan tek kez gider.</summary>
    [Fact]
    public async Task A_Refund_That_Never_Left_Is_Reopened_And_Leaves_The_Hot_Wallet_Once()
    {
        var (_, refund) = await SeedFailedRefundAsync();

        await ReopenAsync(refund.Id);
        await DispatchAsync();
        await ConfirmAsync();
        await DispatchAsync();

        var paid = Assert.Single(Chain.Succeeded);
        Assert.Equal((TronHot, refund.ToAddress, refund.Amount), (paid.From, paid.To, paid.Amount));
        var row = await ReloadRowAsync(refund.Id);
        Assert.Equal((BlockchainTransactionStatus.CONFIRMED, paid.Hash, TronHot), (row.Status, row.TxHash, row.FromAddress));
        Assert.Contains(Chain.Searches, s => s.From == TronHot);
    }

    /// <summary>
    /// Gerçek gönderim, zincirde geri dönüş: kanıt geri dönen işlemdir, iade
    /// yeniden ve yine sıcak cüzdandan gider.
    /// </summary>
    [Fact]
    public async Task A_Refund_The_Chain_Reverted_Is_Sent_Again_From_The_Hot_Wallet()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(Tron, TransactionStatus.CANCELLED_ADMIN);
        var refund = await SeedRefundAsync(tx);
        await SendAndRevertAsync();
        Assert.Equal(BlockchainTransactionStatus.FAILED, (await ReloadRowAsync(refund.Id)).Status);
        Clock.Advance(TimeSpan.FromMinutes(20));

        await ReopenAsync(refund.Id);
        await DispatchAsync();

        Assert.Equal(TronHot, Assert.Single(Chain.Succeeded).From);
        Assert.Equal(2, Chain.Requests.Count);
        Assert.All(Chain.Requests, r => Assert.True(r.FromHotWallet));
    }

    /// <summary>
    /// Süpürme "başarısız" yazılıydı ama gitmişti; iade depozitten denenip durdu.
    /// Süpürmenin işlem numarası yazılınca (DEPLOY_RUNBOOK §S) yeniden açılan iade
    /// sıcak cüzdandan gider.
    /// </summary>
    [Fact]
    public async Task Once_The_Sweep_Is_Recorded_The_Reopened_Refund_Leaves_The_Hot_Wallet()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var (tx, refund) = await SeedFailedRefundAsync();
        await SetSenderAsync(refund, await DepositAsync(tx));

        await ReopenAsync(refund.Id);
        await DispatchAsync();

        Assert.Equal(TronHot, Assert.Single(Chain.Succeeded).From);
    }

    /// <summary>Servisin sıcak cüzdanı backend'inkinden farklıysa hiçbir şey imzalanmaz, iade bekler.</summary>
    [Fact]
    public async Task Another_Hot_Wallet_In_The_Service_Signs_Nothing()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var refund = await SeedRefundAsync(await SeedDeliveredAsync(Tron, TransactionStatus.CANCELLED_ADMIN));
        Chain.ServiceWallets[Tron] = "TXYZopYRdj2D9XRtbG411XZZ3kM5VkAeBf";

        await DispatchAsync();

        Assert.Empty(Chain.Transfers);
        var row = await ReloadRowAsync(refund.Id);
        Assert.Equal((BlockchainTransactionStatus.PENDING, 0), (row.Status, row.RetryCount));
        Assert.Null(row.DispatchStartedAt);
    }

    /// <summary>A refund refused before it was signed: FAILED, no hash, no stamp. The sweep is final.</summary>
    private async Task<(Transaction Tx, BlockchainTransaction Refund)> SeedFailedRefundAsync()
    {
        await SetSettingAsync(OutboundApprovalGate.AutoSendKey, "true");
        var tx = await SeedDeliveredAsync(Tron, TransactionStatus.CANCELLED_ADMIN);
        var refund = await SeedRefundAsync(tx, r =>
        {
            r.Status = BlockchainTransactionStatus.FAILED;
            r.ErrorMessage = "INVALID_REQUEST: refused";
        });
        await ReadAsync(c => c.Set<BlockchainTransaction>().Where(b => b.Id == refund.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(b => b.CreatedAt, Clock.GetUtcNow().UtcDateTime.AddHours(-2))));
        return (tx, await ReloadRowAsync(refund.Id));
    }

    private Task<int> SetSenderAsync(BlockchainTransaction row, string sender) => ReadAsync(c => c.Set<BlockchainTransaction>()
        .Where(b => b.Id == row.Id).ExecuteUpdateAsync(u => u.SetProperty(b => b.FromAddress, sender)));

    private Task<string> DepositAsync(Transaction tx) => ReadAsync(c => c.Set<PaymentAddress>()
        .Where(p => p.TransactionId == tx.Id).Select(p => p.Address).SingleAsync());
}
