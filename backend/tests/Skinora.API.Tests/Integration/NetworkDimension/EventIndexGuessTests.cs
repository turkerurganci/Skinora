using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Skinora.Shared.Enums;
using Skinora.Transactions.Application.Webhooks;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.API.Tests.Integration.NetworkDimension;

/// <summary>
/// T220 (⚠ PARA, 08 §3.4) — TRON servisinin index tahmini bellekle birlikte
/// kaybolunca da bir transfer tek satırdır, aynı işlemdeki iki gerçek transfer
/// iki satırdır. Bildirimler <c>sidecar-blockchain/contracts/webhook-sequences</c>
/// altındadır: servis testi onları gerçek izleyicilerle üretir, bu sınıf aynı
/// dosyaları migration uygulanmış SQL Server'da işler.
/// </summary>
public class EventIndexGuessTests : PaymentOutcomeScenario
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    // ---------------- yeniden üretim ----------------

    [Theory]
    [InlineData("service-restart")]
    [InlineData("cancel-handover")]
    [InlineData("lost-answer")]
    [InlineData("two-equal-transfers")]
    [InlineData("two-equal-transfers-guessed")]
    public async Task The_Services_Reports_Leave_One_Row_Per_Transfer(string name)
    {
        var deposit = await SeedAwaitingPaymentAsync();
        var sequence = Load(name);

        foreach (var report in sequence["reports"]!.AsArray())
            await ReplayAsync(deposit, report!);

        Assert.Equal((int)sequence["expectedRows"]!, (await RowsAsync(deposit)).Count);
    }

    // ---------------- yardımcılar ----------------

    private static JsonNode Load(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docker-compose.yml"))) dir = dir.Parent;
        return JsonNode.Parse(File.ReadAllText(Path.Combine(
            dir!.FullName, "sidecar-blockchain", "contracts", "webhook-sequences", $"{name}.json")))!;
    }

    /// <summary>Dosyadaki bildirimi bu testin adresine çevirip denetleyicinin bağladığı gibi bağlar.</summary>
    private async Task<BlockchainWebhookResult> ReplayAsync(PaymentAddress deposit, JsonNode report)
    {
        var data = report["data"]!.DeepClone().AsObject();
        data["paymentAddressId"] = deposit.Id;
        data["transactionId"] = deposit.TransactionId;
        data["toAddress"] = deposit.Address;
        return await SendAsync(deposit, (string)report["path"]!, data);
    }

    private async Task<BlockchainWebhookResult> SendAsync(PaymentAddress deposit, string path, JsonObject data)
    {
        await using var ctx = CreateContext();
        var handler = Webhooks(ctx);
        var result = path switch
        {
            "payment-detected" => await handler.HandlePaymentDetectedAsync(
                Envelope(deposit, Bind<PaymentDetectedData>(data)), "t220", CancellationToken.None),
            "late-payment-detected" => await handler.HandleLatePaymentDetectedAsync(
                Envelope(deposit, Bind<LatePaymentDetectedData>(data)), "t220", CancellationToken.None),
            _ => throw new ArgumentOutOfRangeException(nameof(path), path, null),
        };
        Clock.Advance(TimeSpan.FromSeconds(1));
        return result;
    }

    private static T Bind<T>(JsonObject data) => data.Deserialize<T>(WebJson)!;

    private async Task<IReadOnlyList<BlockchainTransaction>> RowsAsync(PaymentAddress deposit)
    {
        await using var ctx = CreateContext();
        return await ctx.Set<BlockchainTransaction>().AsNoTracking()
            .Where(b => b.PaymentAddressId == deposit.Id)
            .OrderBy(b => b.CreatedAt)
            .ToListAsync();
    }
}
