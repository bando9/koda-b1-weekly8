using System.Reflection;
using Ewallet.Application.DTOs;
using Ewallet.Application.Repositories;
using Ewallet.Application.Services; 
using Ewallet.Domain.Entities;
using Ewallet.UnitTests.Helpers;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace Ewallet.UnitTests.Application.Services;

public sealed class TopUpServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 1, 14, 0, 0, TimeSpan.Zero);

    private readonly Mock<IWalletRepository> _walletRepoMock = new();
    private readonly Mock<IPaymentMethodRepository> _paymentMethodRepoMock = new();
    private readonly Mock<ITopUpRepository> _topUpRepoMock = new();
    private readonly Mock<IWalletMutationRepository> _mutationRepoMock = new();
    private readonly Mock<IAuditLogRepository> _auditLogRepoMock = new();

    private TopUpService CreateSut(Mock<IAppDbContext> dbMock)
    {
        var timeProvider = TestDbContextHelper.CreateFixedTimeProvider(FixedNow);
        return new TopUpService(
            dbMock.Object,
            _walletRepoMock.Object,
            _paymentMethodRepoMock.Object,
            _topUpRepoMock.Object,
            _mutationRepoMock.Object,
            _auditLogRepoMock.Object,
            timeProvider);
    }

    [Fact]
    public async Task CreateAsync_ValidRequest_ShouldCreatePendingTopUpWithoutCreditingBalance()
    {
        
        var (dbMock, txMock) = TestDbContextHelper.CreateMockDbContext();
        var sut = CreateSut(dbMock);

        const long userId = 10;
        var wallet = new Wallet(1, "WLT-100", userId, WalletStatusEnum.ACTIVE, 50_000m);
        var paymentMethod = new PaymentMethod(2, "VA_BCA", "BCA Virtual Account", "Bank BCA", true, FixedNow.UtcDateTime);
        var request = new CreateTopUpRequest (2, 200_000m );

        _walletRepoMock
            .Setup(r => r.GetTrackedByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(wallet);

        _paymentMethodRepoMock
            .Setup(r => r.GetByIdAsync(2, It.IsAny<CancellationToken>()))
            .ReturnsAsync(paymentMethod);

        
        var result = await sut.CreateAsync(userId, request, CancellationToken.None);

        
        Assert.Equal("PENDING", result.Status);
        Assert.Equal("PENDING", result.TransactionStatus);
        Assert.Equal(200_000m, result.Amount);
        Assert.Equal("VA_BCA", result.PaymentMethodCode);
        Assert.Equal(50_000m, wallet.Balance); 

        _topUpRepoMock.Verify(r => r.AddAsync(It.IsAny<TopUpRequest>(), It.IsAny<CancellationToken>()), Times.Once);
        _auditLogRepoMock.Verify(r => r.AddAsync(
            It.Is<AuditLog>(a => a.Action == "TOPUP_REQUESTED"),
            It.IsAny<CancellationToken>()), Times.Once);
        txMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_WhenPaymentMethodInactive_ShouldThrowInvalidOperationException()
    {
        var (dbMock, _) = TestDbContextHelper.CreateMockDbContext();
        var sut = CreateSut(dbMock);

        const long userId = 10;
        var wallet = new Wallet(1, "WLT-100", userId, WalletStatusEnum.ACTIVE, 50_000m);
        var inactiveMethod = new PaymentMethod(2, "QRIS", "QRIS", "Midtrans", false, FixedNow.UtcDateTime);
        var request = new CreateTopUpRequest (2,100_000m );

        _walletRepoMock.Setup(r => r.GetTrackedByUserIdAsync(userId, It.IsAny<CancellationToken>())).ReturnsAsync(wallet);
        _paymentMethodRepoMock.Setup(r => r.GetByIdAsync(2, It.IsAny<CancellationToken>())).ReturnsAsync(inactiveMethod);

        
        var act = () => sut.CreateAsync(userId, request, CancellationToken.None);

        
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(act);
        Assert.Equal("metode pembayaran tidak aktif", ex.Message);
    }

    [Fact]
    public async Task ConfirmAsync_ValidPendingTopUp_ShouldCreditWalletMarkPaidAndCommit()
    {
        var (dbMock, txMock) = TestDbContextHelper.CreateMockDbContext();
        var sut = CreateSut(dbMock);

        const long userId = 10;
        const long topUpId = 55;
        var topUp = BuildTopUpAggregate(
            topUpId: topUpId,
            userId: userId,
            initialBalance: 50_000m,
            topUpAmount: 150_000m,
            topUpStatus: TopUpRequestStatusEnum.PENDING,
            txStatus: TransactionStatusEnum.PENDING);

        _topUpRepoMock
            .Setup(r => r.GetByIdAsync(topUpId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(topUp);

        
        var result = await sut.ConfirmAsync(userId, isAdmin: false, topUpId, CancellationToken.None);

        
        Assert.Equal("PAID", result.Status);
        Assert.Equal("SUCCESS", result.TransactionStatus);
        Assert.Equal(200_000m, topUp.Wallet.Balance);
        Assert.Equal(FixedNow.UtcDateTime, result.PaidAtUtc);

        _mutationRepoMock.Verify(r => r.AddAsync(
            It.Is<WalletMutation>(m => m.Amount == 150_000m),
            It.IsAny<CancellationToken>()), Times.Once);
        _auditLogRepoMock.Verify(r => r.AddAsync(
            It.Is<AuditLog>(a => a.Action == "TOPUP_PAID" && a.Outcome == OutcomeEnum.SUCCESS),
            It.IsAny<CancellationToken>()), Times.Once);
        txMock.Verify(t => t.CommitAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConfirmAsync_WhenNonAdminConfirmsAnotherUsersTopUp_ShouldThrowUnauthorizedAccessException()
    {
        var (dbMock, _) = TestDbContextHelper.CreateMockDbContext();
        var sut = CreateSut(dbMock);

        var topUp = BuildTopUpAggregate(
            topUpId: 55,
            userId: 99, 
            initialBalance: 50_000m,
            topUpAmount: 100_000m,
            topUpStatus: TopUpRequestStatusEnum.PENDING,
            txStatus: TransactionStatusEnum.PENDING);

        _topUpRepoMock
            .Setup(r => r.GetByIdAsync(55, It.IsAny<CancellationToken>()))
            .ReturnsAsync(topUp);

        var act = () => sut.ConfirmAsync(currentUserId: 10, isAdmin: false, topUpRequestId: 55, CancellationToken.None);

        
        await Assert.ThrowsAsync<UnauthorizedAccessException>(act);
        Assert.Equal(50_000m, topUp.Wallet.Balance);
    }

    [Fact]
    public async Task ConfirmAsync_WhenTopUpAlreadyPaid_ShouldThrowInvalidOperationExceptionAndNotDoubleCredit()
    {
        
        var (dbMock, _) = TestDbContextHelper.CreateMockDbContext();
        var sut = CreateSut(dbMock);

        const long userId = 10;
        var topUp = BuildTopUpAggregate(
            topUpId: 55,
            userId: userId,
            initialBalance: 200_000m,
            topUpAmount: 100_000m,
            topUpStatus: TopUpRequestStatusEnum.PAID,
            txStatus: TransactionStatusEnum.SUCCESS);

        _topUpRepoMock
            .Setup(r => r.GetByIdAsync(55, It.IsAny<CancellationToken>()))
            .ReturnsAsync(topUp);

        
        var act = () => sut.ConfirmAsync(userId, isAdmin: false, 55, CancellationToken.None);

        
        await Assert.ThrowsAsync<InvalidOperationException>(act);
        Assert.Equal(200_000m, topUp.Wallet.Balance);
        _mutationRepoMock.Verify(r => r.AddAsync(It.IsAny<WalletMutation>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConfirmAsync_WhenConcurrencyExceptionOccurs_ShouldThrowUserFriendlyInvalidOperationException()
    {
        var (dbMock, _) = TestDbContextHelper.CreateMockDbContext();
        dbMock.Setup(d => d.SaveChangesAsync(It.IsAny<CancellationToken>()))
              .ThrowsAsync(new DbUpdateConcurrencyException("Concurrency conflict"));

        var sut = CreateSut(dbMock);
        const long userId = 10;
        var topUp = BuildTopUpAggregate(55, userId, 50_000m, 100_000m, TopUpRequestStatusEnum.PENDING, TransactionStatusEnum.PENDING);

        _topUpRepoMock.Setup(r => r.GetByIdAsync(55, It.IsAny<CancellationToken>())).ReturnsAsync(topUp);

        
        var act = () => sut.ConfirmAsync(userId, isAdmin: false, 55, CancellationToken.None);

        
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(act);
        Assert.Contains("konflik concurrency", ex.Message);
    }

    private static TopUpRequest BuildTopUpAggregate(
        long topUpId,
        long userId,
        decimal initialBalance,
        decimal topUpAmount,
        TopUpRequestStatusEnum topUpStatus,
        TransactionStatusEnum txStatus)
    {
        var wallet = new Wallet(1, "WLT-100", userId, WalletStatusEnum.ACTIVE, initialBalance);
        var method = new PaymentMethod(2, "VA_BCA", "BCA VA", "BCA", true, FixedNow.UtcDateTime);
        var tx = new Transaction(
            id: 77,
            referenceNo: "TRX-TOPUP-001",
            type: TransactionTypeEnum.TOPUP,
            amount: topUpAmount,
            status: txStatus,
            description: "Top up BCA",
            createdAtUtc: FixedNow.UtcDateTime,
            completedAtUtc: txStatus == TransactionStatusEnum.SUCCESS ? FixedNow.UtcDateTime : null,
            senderWalletId: null,
            receiverWalletId: wallet.Id);

        var topUp = new TopUpRequest(
            id: topUpId,
            transactionId: tx.Id,
            walletId: wallet.Id,
            paymentMethodId: method.Id,
            amount: topUpAmount,
            status: topUpStatus,
            providerReference: "SIM-VA_BCA-123",
            createdAtUtc: FixedNow.UtcDateTime,
            expiresAtUtc: FixedNow.UtcDateTime.AddHours(24),
            paidAtUtc: topUpStatus == TopUpRequestStatusEnum.PAID ? FixedNow.UtcDateTime : null);

        SetProperty(topUp, nameof(TopUpRequest.Wallet), wallet);
        SetProperty(topUp, nameof(TopUpRequest.Transaction), tx);
        SetProperty(topUp, nameof(TopUpRequest.PaymentMethod), method);

        return topUp;
    }

    private static void SetProperty<T>(object target, string propertyName, T value)
    {
        var prop = target.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        prop?.SetValue(target, value);
    }
}