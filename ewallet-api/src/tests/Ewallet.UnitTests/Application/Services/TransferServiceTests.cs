using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ewallet.Application.Abstractions.Observability;
using Ewallet.Application.Abstractions.Persistence;
using Ewallet.Application.DTOs;
using Ewallet.Application.Exceptions;
using Ewallet.Application.Repositories;
using Ewallet.Application.Services;
using Ewallet.Domain.Entities;
using Ewallet.UnitTests.Helpers;
using Microsoft.Extensions.Logging;
using Moq;

namespace Ewallet.UnitTests.Application.Services;

public sealed class TransferServiceTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private readonly Mock<IWalletRepository> _walletRepoMock = new();
    private readonly Mock<ITransactionRepository> _transactionRepoMock = new();
    private readonly Mock<IWalletMutationRepository> _mutationRepoMock = new();
    private readonly Mock<IAuditLogRepository> _auditLogRepoMock = new();
    private readonly Mock<IIdempotencyRepository> _idempotencyRepoMock = new();
    private readonly Mock<IUnitOfWork> _unitOfWorkMock = new();
    private readonly Mock<ICorrelationIdAccessor> _correlationAccessorMock = new();
    private readonly Mock<ILogger<TransferService>> _loggerMock = new();

    private TransferService CreateSut()
    {
        var timeProvider = TestDbContextHelper.CreateFixedTimeProvider(FixedNow);

        _correlationAccessorMock
            .Setup(c => c.CorrelationId)
            .Returns("corr-test-001");

        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task<TransferResponse>>>(),
                It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task<TransferResponse>> operation, CancellationToken ct) =>
                operation(ct));

        _unitOfWorkMock
            .Setup(u => u.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns((Func<CancellationToken, Task> operation, CancellationToken ct) =>
                operation(ct));

        return new TransferService(
            _walletRepoMock.Object,
            _transactionRepoMock.Object,
            _mutationRepoMock.Object,
            _auditLogRepoMock.Object,
            _idempotencyRepoMock.Object,
            _unitOfWorkMock.Object,
            _correlationAccessorMock.Object,
            timeProvider,
            _loggerMock.Object);
    }

    [Fact]
    public async Task CreateAsync_ValidRequest_ShouldDebitSenderCreditReceiverAndCommitTransaction()
    {
        var sut = CreateSut();

        const long senderUserId = 10;
        var key = Guid.NewGuid();
        var request = new CreateTransferRequest
        {
            ReceiverWalletNumber = "WLT-200",
            Amount = 100_000m,
            Description = "Bayar kopi"
        };

        var senderWallet = new Wallet(1, "WLT-100", senderUserId, WalletStatusEnum.ACTIVE, 250_000m);
        var receiverWallet = new Wallet(2, "WLT-200", 20, WalletStatusEnum.ACTIVE, 50_000m);

        _idempotencyRepoMock
            .Setup(r => r.FindAsync(senderUserId, "TRANSFER", key, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdempotencyRequest?)null);

        _walletRepoMock
            .Setup(r => r.GetTrackedByUserIdAsync(senderUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(senderWallet);

        _walletRepoMock
            .Setup(r => r.GetByWalletNumberAsync("WLT-200", It.IsAny<CancellationToken>()))
            .ReturnsAsync(receiverWallet);

        var result = await sut.CreateAsync(senderUserId, key, request, CancellationToken.None);

        Assert.Equal(150_000m, senderWallet.Balance);
        Assert.Equal(150_000m, receiverWallet.Balance);
        Assert.Equal(150_000m, result.SenderBalanceAfter);
        Assert.Equal(100_000m, result.Amount);
        Assert.StartsWith("TRF-", result.ReferenceNo);

        _transactionRepoMock.Verify(r => r.AddAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Once);
        _mutationRepoMock.Verify(r => r.AddAsync(It.IsAny<WalletMutation>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
        _auditLogRepoMock.Verify(r => r.AddAsync(
            It.Is<AuditLog>(a => a.Action == "TRANSFER_CREATED" && a.Outcome == OutcomeEnum.SUCCESS),
            It.IsAny<CancellationToken>()), Times.Once);

        _unitOfWorkMock.Verify(u => u.ExecuteInTransactionAsync(
            It.IsAny<Func<CancellationToken, Task<TransferResponse>>>(),
            It.IsAny<CancellationToken>()), Times.Once);
        _unitOfWorkMock.Verify(u => u.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [Fact]
    public async Task CreateAsync_DuplicateCompletedIdempotencyKeyWithSamePayload_ShouldReplayResponseWithoutDebitingAgain()
    {
        var sut = CreateSut();

        const long userId = 10;
        var key = Guid.NewGuid();
        var request = new CreateTransferRequest
        {
            ReceiverWalletNumber = "WLT-200",
            Amount = 75_000m,
            Description = "Patungan"
        };

        var expectedHash = ComputeExpectedHash(request);
        var savedResponse = new TransferResponse
        {
            TransactionId = 88,
            ReferenceNo = "TRF-9999999999",
            SenderWalletId = 1,
            ReceiverWalletId = 2,
            ReceiverWalletNumber = "WLT-200",
            Amount = 75_000m,
            Status = "SUCCESS",
            Description = "Patungan",
            SenderBalanceAfter = 125_000m,
            CompletedAtUtc = FixedNow.UtcDateTime
        };

        var existingRecord = new IdempotencyRequest(userId, "TRANSFER", key, expectedHash, FixedNow);
        existingRecord.Complete(JsonSerializer.Serialize(savedResponse), FixedNow);

        _idempotencyRepoMock
            .Setup(r => r.FindAsync(userId, "TRANSFER", key, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingRecord);

        var result = await sut.CreateAsync(userId, key, request, CancellationToken.None);

        Assert.Equal("TRF-9999999999", result.ReferenceNo);
        Assert.Equal(88, result.TransactionId);
        _walletRepoMock.Verify(r => r.GetTrackedByUserIdAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
        _transactionRepoMock.Verify(r => r.AddAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_DuplicateIdempotencyKeyWithDifferentPayload_ShouldThrowIdempotencyConflictException()
    {
        var sut = CreateSut();

        const long userId = 10;
        var key = Guid.NewGuid();
        var existingRecord = new IdempotencyRequest(userId, "TRANSFER", key, "DIFFERENT_HASH", FixedNow);

        _idempotencyRepoMock
            .Setup(r => r.FindAsync(userId, "TRANSFER", key, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingRecord);

        var request = new CreateTransferRequest { ReceiverWalletNumber = "WLT-200", Amount = 50_000m };

        var act = () => sut.CreateAsync(userId, key, request, CancellationToken.None);

        await Assert.ThrowsAsync<IdempotencyConflictException>(act);
    }

    [Fact]
    public async Task CreateAsync_DuplicateIdempotencyKeyStillProcessing_ShouldThrowIdempotencyConflictException()
    {
        var sut = CreateSut();

        const long userId = 10;
        var key = Guid.NewGuid();
        var request = new CreateTransferRequest { ReceiverWalletNumber = "WLT-200", Amount = 50_000m };
        var hash = ComputeExpectedHash(request);

        var processingRecord = new IdempotencyRequest(userId, "TRANSFER", key, hash, FixedNow);

        _idempotencyRepoMock
            .Setup(r => r.FindAsync(userId, "TRANSFER", key, It.IsAny<CancellationToken>()))
            .ReturnsAsync(processingRecord);

        var act = () => sut.CreateAsync(userId, key, request, CancellationToken.None);

        await Assert.ThrowsAsync<IdempotencyConflictException>(act);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5000)]
    public async Task CreateAsync_InvalidAmount_ShouldThrowInvalidOperationExceptionBeforeTouchingDb(decimal invalidAmount)
    {
        var sut = CreateSut();
        var request = new CreateTransferRequest { ReceiverWalletNumber = "WLT-200", Amount = invalidAmount };

        var act = () => sut.CreateAsync(10, Guid.NewGuid(), request, CancellationToken.None);

        await Assert.ThrowsAsync<InvalidOperationException>(act);
        _idempotencyRepoMock.Verify(r => r.FindAsync(It.IsAny<long>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateAsync_InsufficientBalance_ShouldThrowAndRecordRejectedAuditLog()
    {
        var sut = CreateSut();

        const long userId = 10;
        var key = Guid.NewGuid();
        var request = new CreateTransferRequest { ReceiverWalletNumber = "WLT-200", Amount = 500_000m };

        var senderWallet = new Wallet(1, "WLT-100", userId, WalletStatusEnum.ACTIVE, 100_000m);
        var receiverWallet = new Wallet(2, "WLT-200", 20, WalletStatusEnum.ACTIVE, 50_000m);

        _idempotencyRepoMock
            .Setup(r => r.FindAsync(userId, "TRANSFER", key, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdempotencyRequest?)null);
        _walletRepoMock
            .Setup(r => r.GetTrackedByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(senderWallet);
        _walletRepoMock
            .Setup(r => r.GetByWalletNumberAsync("WLT-200", It.IsAny<CancellationToken>()))
            .ReturnsAsync(receiverWallet);

        var act = () => sut.CreateAsync(userId, key, request, CancellationToken.None);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(act);
        Assert.Equal("Saldo tidak mencukupi.", ex.Message);
        Assert.Equal(100_000m, senderWallet.Balance);

        _transactionRepoMock.Verify(r => r.AddAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Never);
        _auditLogRepoMock.Verify(r => r.AddAsync(
            It.Is<AuditLog>(a => a.Action == "TRANSFER_REJECTED" && a.Outcome == OutcomeEnum.REJECTED),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_TransferToOwnWallet_ShouldThrowInvalidOperationException()
    {
        var sut = CreateSut();

        const long userId = 10;
        var key = Guid.NewGuid();
        var request = new CreateTransferRequest { ReceiverWalletNumber = "WLT-100", Amount = 10_000m };
        var sameWallet = new Wallet(1, "WLT-100", userId, WalletStatusEnum.ACTIVE, 100_000m);

        _idempotencyRepoMock
            .Setup(r => r.FindAsync(userId, "TRANSFER", key, It.IsAny<CancellationToken>()))
            .ReturnsAsync((IdempotencyRequest?)null);
        _walletRepoMock
            .Setup(r => r.GetTrackedByUserIdAsync(userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(sameWallet);
        _walletRepoMock
            .Setup(r => r.GetByWalletNumberAsync("WLT-100", It.IsAny<CancellationToken>()))
            .ReturnsAsync(sameWallet);

        var act = () => sut.CreateAsync(userId, key, request, CancellationToken.None);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(act);
        Assert.Equal("Tidak dapat melakukan transfer ke wallet sendiri.", ex.Message);
        _transactionRepoMock.Verify(r => r.AddAsync(It.IsAny<Transaction>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static string ComputeExpectedHash(CreateTransferRequest request)
    {
        var canonical = $"{request.ReceiverWalletNumber.Trim().ToUpperInvariant()}|{request.Amount:0.00}|{request.Description?.Trim() ?? string.Empty}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(bytes);
    }
}