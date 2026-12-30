using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Skinora.Shared.Persistence;
using Skinora.Transactions.Domain.Entities;

namespace Skinora.Transactions.Tests.Unit.Webhooks;

/// <summary>
/// ⚠ PARA (08 §3.4) — <c>IncomingTransferLimits</c> sınırları EF modelinden okur.
/// Hassasiyet modelden kalkarsa her gelen ödeme hata alır; uzunluk kalkarsa denetim sessizce kapanır.
/// </summary>
[Trait("Category", "Unit")]
public sealed class IncomingTransferColumnsTests
{
    [Fact]
    public void The_Amount_Column_Has_A_Precision_And_A_Scale()
    {
        var amount = Column(nameof(BlockchainTransaction.Amount));

        Assert.NotNull(amount.GetPrecision());
        Assert.NotNull(amount.GetScale());
    }

    [Theory]
    [InlineData(nameof(BlockchainTransaction.TxHash))]
    [InlineData(nameof(BlockchainTransaction.FromAddress))]
    [InlineData(nameof(BlockchainTransaction.ToAddress))]
    [InlineData(nameof(BlockchainTransaction.ActualTokenAddress))]
    public void A_Text_Column_Has_A_Largest_Length(string column) =>
        Assert.NotNull(Column(column).GetMaxLength());

    private static IProperty Column(string name)
    {
        // Yalnız model kurulur, bağlantı açılmaz.
        using var context = new AppDbContext(
            new DbContextOptionsBuilder<AppDbContext>().UseSqlite("DataSource=:memory:").Options);
        return context.Model.FindEntityType(typeof(BlockchainTransaction))!.FindProperty(name)!;
    }
}
