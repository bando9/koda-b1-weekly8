using Ewallet.Domain.Entities;

namespace Ewallet.UnitTests.Domain;

public sealed class TransactionTests
{
    private static readonly DateTime FixedNow = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void CreateTopUp_WithValidData_ShouldInitializePendingTransaction()
    {
        
        var tx = Transaction.CreateTopUp("TRX-TOPUP-001", 5, 200_000m, "Top up BCA", FixedNow);

       
        Assert.Equal("TRX-TOPUP-001", tx.ReferenceNo);
        Assert.Equal(TransactionTypeEnum.TOPUP, tx.Type);
        Assert.Null(tx.SenderWalletId);
        Assert.Equal(5, tx.ReceiverWalletId);
        Assert.Equal(200_000m, tx.Amount);
        Assert.Equal(TransactionStatusEnum.PENDING, tx.Status);
        Assert.Equal(FixedNow, tx.CreatedAtUtc);
        Assert.Null(tx.CompletedAtUtc);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1000)]
    public void CreateTopUp_WithInvalidAmount_ShouldThrowArgumentException(decimal invalidAmount)
    {
        
        var act = () => Transaction.CreateTopUp("TRX-TOPUP-001", 5, invalidAmount, "Top up", FixedNow);

       
        Assert.Throws<ArgumentException>(act);
    }

    [Fact]
    public void CreateTransfer_WithValidData_ShouldInitializeSuccessTransaction()
    {
        
        var tx = Transaction.CreateTransfer("TRF-001", 1, 2, 150_000m, "Bayar makan", FixedNow);

       
        Assert.Equal(TransactionTypeEnum.TRANSFER, tx.Type);
        Assert.Equal(1, tx.SenderWalletId);
        Assert.Equal(2, tx.ReceiverWalletId);
        Assert.Equal(150_000m, tx.Amount);
        Assert.Equal(TransactionStatusEnum.SUCCESS, tx.Status);
        Assert.Equal(FixedNow, tx.CompletedAtUtc);
    }

    [Fact]
    public void CreateTransfer_WhenSenderEqualsReceiver_ShouldThrowArgumentException()
    {
        
        var act = () => Transaction.CreateTransfer("TRF-001", 1, 1, 50_000m, "Self transfer", FixedNow);

       
        var ex = Assert.Throws<ArgumentException>(act);
        Assert.Equal("Wallet pengirim dan penerima tidak boleh sama.", ex.Message);
    }

    [Fact]
    public void MarkSuccess_WhenPending_ShouldTransitionToSuccessAndSetCompletedAt()
    {
       
        var tx = Transaction.CreateTopUp("TRX-TOPUP-001", 5, 100_000m, "Top up", FixedNow);
        var completedTime = FixedNow.AddMinutes(5);

       
        tx.MarkSuccess(completedTime);

       
        Assert.Equal(TransactionStatusEnum.SUCCESS, tx.Status);
        Assert.Equal(completedTime, tx.CompletedAtUtc);
    }

    [Fact]
    public void MarkSuccess_WhenAlreadyProcessed_ShouldThrowArgumentException()
    {
       
        var tx = Transaction.CreateTopUp("TRX-TOPUP-001", 5, 100_000m, "Top up", FixedNow);
        tx.MarkSuccess(FixedNow.AddMinutes(1));

       
        var act = () => tx.MarkSuccess(FixedNow.AddMinutes(2));

       
        var ex = Assert.Throws<ArgumentException>(act);
        Assert.Equal("Transaksi sudah diproses sebelumnya.", ex.Message);
    }

    [Fact]
    public void MarkFailed_WhenPending_ShouldTransitionToFailedAndSetCompletedAt()
    {
       
        var tx = Transaction.CreateTopUp("TRX-TOPUP-001", 5, 100_000m, "Top up", FixedNow);
        var failedTime = FixedNow.AddMinutes(5);

       
        tx.MarkFailed(failedTime);

       
        Assert.Equal(TransactionStatusEnum.FAILED, tx.Status);
        Assert.Equal(failedTime, tx.CompletedAtUtc);
    }
}