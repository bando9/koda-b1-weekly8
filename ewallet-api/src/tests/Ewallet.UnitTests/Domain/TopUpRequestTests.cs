using Ewallet.Domain.Entities;

namespace Ewallet.UnitTests.Domain;

public sealed class TopUpRequestTests
{
    private static readonly DateTime FixedNow = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Create_WithValidData_ShouldInitializePendingTopUpRequest()
    {
        
        var tx = Transaction.CreateTopUp("TRX-001", 5, 100_000m, "TopUp", FixedNow);
        var expiresAt = FixedNow.AddHours(24);

        
        var topUp = TopUpRequest.Create(tx, 5, 1, 100_000m, "PROV-001", FixedNow, expiresAt);

        
        Assert.Equal(TopUpRequestStatusEnum.PENDING, topUp.Status);
        Assert.Equal(100_000m, topUp.Amount);
        Assert.Equal("PROV-001", topUp.ProviderReference);
        Assert.Equal(expiresAt, topUp.ExpiresAtUtc);
        Assert.Null(topUp.PaidAtUtc);
    }

    [Fact]
    public void MarkPaid_WhenPending_ShouldTransitionToPaidAndSetPaidAt()
    {
        
        var tx = Transaction.CreateTopUp("TRX-001", 5, 100_000m, "TopUp", FixedNow);
        var topUp = TopUpRequest.Create(tx, 5, 1, 100_000m, "PROV-001", FixedNow, FixedNow.AddHours(24));
        var paidTime = FixedNow.AddMinutes(10);

        
        topUp.MarkPaid(paidTime);

        
        Assert.Equal(TopUpRequestStatusEnum.PAID, topUp.Status);
        Assert.Equal(paidTime, topUp.PaidAtUtc);
    }

    [Fact]
    public void MarkPaid_WhenAlreadyPaid_ShouldThrowArgumentException()
    {
        
        var tx = Transaction.CreateTopUp("TRX-001", 5, 100_000m, "TopUp", FixedNow);
        var topUp = TopUpRequest.Create(tx, 5, 1, 100_000m, "PROV-001", FixedNow, FixedNow.AddHours(24));
        topUp.MarkPaid(FixedNow.AddMinutes(5));

        
        var act = () => topUp.MarkPaid(FixedNow.AddMinutes(6));

        
        Assert.Throws<ArgumentException>(act);
    }

    [Fact]
    public void MarkExpired_WhenPending_ShouldTransitionToExpired()
    {
        
        var tx = Transaction.CreateTopUp("TRX-001", 5, 100_000m, "TopUp", FixedNow);
        var topUp = TopUpRequest.Create(tx, 5, 1, 100_000m, "PROV-001", FixedNow, FixedNow.AddHours(24));

        
        topUp.MarkExpired();

        
        Assert.Equal(TopUpRequestStatusEnum.EXPIRED, topUp.Status);
    }
}