
using Ewallet.Domain.Entities;

namespace Ewallet.UnitTests.Domain;

public sealed class WalletTests
{
    private static readonly DateTime FixedNow = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Constructor_WithNegativeBalance_ShouldThrowArgumentException()
    {
        var act = () => new Wallet(1, "WLT-001", 10, WalletStatusEnum.ACTIVE, -1m);

        var ex = Assert.Throws<ArgumentException>(act);
        Assert.Equal("Saldo gaboleh kurang dari 0", ex.Message);
    }

    [Fact]
    public void Credit_WhenWalletIsActiveAndAmountPositive_ShouldIncreaseBalanceAndSetUpdatedAt()
    {
        var wallet = new Wallet(1, "WLT-001", 10, WalletStatusEnum.ACTIVE, 100_000m);

       
        wallet.Credit(50_000m, FixedNow);

       
        Assert.Equal(150_000m, wallet.Balance);
        Assert.Equal(FixedNow, wallet.UpdatedAtUtc);
    }

    [Theory]
    [InlineData(WalletStatusEnum.FROZEN)]
    [InlineData(WalletStatusEnum.CLOSED)]
    public void Credit_WhenWalletNotActive_ShouldThrowInvalidOperationException(WalletStatusEnum status)
    {
        var wallet = new Wallet(1, "WLT-001", 10, status, 100_000m);

       
        var act = () => wallet.Credit(50_000m, FixedNow);

       
        var ex = Assert.Throws<InvalidOperationException>(act);
        Assert.Equal("Wallet tidak aktif", ex.Message);
        Assert.Equal(100_000m, wallet.Balance);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10000)]
    public void Credit_WhenAmountIsZeroOrNegative_ShouldThrowInvalidOperationException(decimal invalidAmount)
    {
        var wallet = new Wallet(1, "WLT-001", 10, WalletStatusEnum.ACTIVE, 100_000m);

       
        var act = () => wallet.Credit(invalidAmount, FixedNow);

       
        var ex = Assert.Throws<InvalidOperationException>(act);
        Assert.Equal("nominal harus lebih dari 0.", ex.Message);
    }

    [Fact]
    public void Debit_WhenBalanceIsSufficient_ShouldDecreaseBalanceAndSetUpdatedAt()
    {
        var wallet = new Wallet(1, "WLT-001", 10, WalletStatusEnum.ACTIVE, 100_000m);

       
        wallet.Debit(40_000m, FixedNow);

       
        Assert.Equal(60_000m, wallet.Balance);
        Assert.Equal(FixedNow, wallet.UpdatedAtUtc);
    }

    [Fact]
    public void Debit_ExactFullBalance_ShouldLeaveZeroBalance()
    {
        var wallet = new Wallet(1, "WLT-001", 10, WalletStatusEnum.ACTIVE, 75_000m);

       
        wallet.Debit(75_000m, FixedNow);

       
        Assert.Equal(0m, wallet.Balance);
        Assert.Equal(FixedNow, wallet.UpdatedAtUtc);
    }

    [Fact]
    public void Debit_WhenBalanceInsufficient_ShouldThrowInvalidOperationException()
    {
        var wallet = new Wallet(1, "WLT-001", 10, WalletStatusEnum.ACTIVE, 50_000m);

       
        var act = () => wallet.Debit(50_001m, FixedNow);

       
        var ex = Assert.Throws<InvalidOperationException>(act);
        Assert.Equal("saldo tidak cukup untuk transaksi", ex.Message);
        Assert.Equal(50_000m, wallet.Balance);
    }

    [Theory]
    [InlineData(WalletStatusEnum.FROZEN)]
    [InlineData(WalletStatusEnum.CLOSED)]
    public void Debit_WhenWalletNotActive_ShouldThrowInvalidOperationException(WalletStatusEnum status)
    {
        var wallet = new Wallet(1, "WLT-001", 10, status, 100_000m);

       
        var act = () => wallet.Debit(10_000m, FixedNow);

       
        var ex = Assert.Throws<InvalidOperationException>(act);
        Assert.Equal("Wallet tidak aktif", ex.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5000)]
    public void Debit_WhenAmountIsZeroOrNegative_ShouldThrowInvalidOperationException(decimal invalidAmount)
    {
        var wallet = new Wallet(1, "WLT-001", 10, WalletStatusEnum.ACTIVE, 100_000m);

       
        var act = () => wallet.Debit(invalidAmount, FixedNow);

       
        var ex = Assert.Throws<InvalidOperationException>(act);
        Assert.Equal("nominal harus lebih dari 0.", ex.Message);
    }
}