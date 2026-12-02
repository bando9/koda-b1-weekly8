using System.Diagnostics;
using System.Security.Cryptography;
using Ewallet.Application.DTOs;
using Ewallet.Domain.Entities;
using Ewallet.Application.Repositories;
using Microsoft.EntityFrameworkCore;
using Ewallet.Application.Exceptions;
using Microsoft.Extensions.Logging;
using System.Text.Json;
using System.Text;
using Ewallet.Application.Abstractions.Persistence;
using Ewallet.Application.Abstractions.Observability;

namespace Ewallet.Application.Services;

public interface ITransferService
{
    Task<TransferResponse> CreateAsync(long currentUserId,Guid idempotencyKey,CreateTransferRequest request, CancellationToken ct);
}


public sealed class TransferService(
    IWalletRepository walletRepo,
    ITransactionRepository transactionRepo,
    IWalletMutationRepository walletMutationRepo,
    IAuditLogRepository auditLogRepo,
    IIdempotencyRepository idempotencyRepo,
    IUnitOfWork unitOfWork,
    ICorrelationIdAccessor correlationAccessor,
    TimeProvider time,
    ILogger<TransferService> logger
) : ITransferService
{
    private readonly ILogger<TransferService> _logger=logger;
    private const string IdempotencyScope = "TRANSFER";
    private const int MaxConcurrencyRetries = 3;
    
    private sealed class Attempt
    {
        public long? ActoreUserId {get; set;}
    }
    public async Task<TransferResponse> CreateAsync(long currentUserId, Guid idempotencyKey,CreateTransferRequest request, CancellationToken ct)
    {
        if (request.Amount <= 0)
            throw new InvalidOperationException("Nominal transfer harus lebih dari 0.");

        if (string.IsNullOrWhiteSpace(request.ReceiverWalletNumber))
            throw new InvalidOperationException("Nomor wallet penerima wajib diisi.");

        var requestHash = ComputeRequestHash(request);

        var existing = await idempotencyRepo.FindAsync(currentUserId, IdempotencyScope, idempotencyKey, ct);
        if (existing is not null)
        {
            return ReplayResponse(existing, requestHash);
        }

        var nowOffset = time.GetUtcNow();
        var now = nowOffset.UtcDateTime;
        // var correlationId = Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("N");
        var correlationId = correlationAccessor.CorrelationId;
        long? senderWalletIdForAudit = null;

        for (int attempt = 1; attempt <= MaxConcurrencyRetries; attempt++)
        {
            try
            {
                return await unitOfWork.ExecuteInTransactionAsync(async token =>
                {
                    var idempotencyRequest = new IdempotencyRequest(
                        currentUserId, IdempotencyScope, idempotencyKey, requestHash, nowOffset);

                    await idempotencyRepo.AddAsync(idempotencyRequest, token);
                    await unitOfWork.SaveChangesAsync(token);

                    var (response, senderWalletId) = await CreateTransferCoreAsync(
                        currentUserId, request, correlationId, now, token);

                    senderWalletIdForAudit = senderWalletId;

                    idempotencyRequest.Complete(JsonSerializer.Serialize(response), time.GetUtcNow());
                    await unitOfWork.SaveChangesAsync(token);

                    _logger.LogInformation(
                        "Transfer {ReferenceNo} committed successfully for User {UserId} (Attempt {Attempt})",
                        response.ReferenceNo, currentUserId, attempt);

                    return response;
                }, ct);
            }
            catch (DuplicateKeyException)
            {
                unitOfWork.ClearTracker();

                var savedRequest = await idempotencyRepo.FindAsync(currentUserId, IdempotencyScope, idempotencyKey, ct);
                if (savedRequest is not null)
                {
                    return ReplayResponse(savedRequest, requestHash);
                }

                throw new IdempotencyConflictException("Terjadi konflik duplikasi request transfer.");
            }
            catch (Exception ex) when (ex is DbUpdateConcurrencyException or DeadlockException)
            {
                unitOfWork.ClearTracker();

                if (attempt == MaxConcurrencyRetries)
                {
                    const string reason = "Transfer dibatalkan karena konflik transaksi bersamaan setelah beberapa kali percobaan.";
                    await WriteRejectedAuditLogAsync(
                        senderWalletIdForAudit, OutcomeEnum.FAILED, reason, currentUserId, correlationId, now);

                    throw new IdempotencyConflictException(reason);
                }

                _logger.LogWarning(
                    ex,
                    "Concurrency conflict pada transfer User {UserId}, mencoba ulang ({Attempt}/{MaxRetries})...",
                    currentUserId, attempt, MaxConcurrencyRetries);

                await Task.Delay(Random.Shared.Next(15, 60) * attempt, ct);
            }
            catch (InvalidOperationException ex)
            {
                await WriteRejectedAuditLogAsync(
                    senderWalletIdForAudit, OutcomeEnum.REJECTED, ex.Message, currentUserId, correlationId, now);

                throw;
            }
        }

        throw new InvalidOperationException("Gagal memproses transfer.");

    }

    private async Task<(TransferResponse Response, long SenderWalletId)> CreateTransferCoreAsync(
        long currentUserId,
        CreateTransferRequest request,
        string correlationId,
        DateTime now,
        CancellationToken ct)
    {
        var sender = await walletRepo.GetTrackedByUserIdAsync(currentUserId, ct)
            ?? throw new InvalidOperationException("Wallet pengirim tidak ditemukan.");

        var receiver = await walletRepo.GetByWalletNumberAsync(request.ReceiverWalletNumber.Trim(), ct)
            ?? throw new InvalidOperationException("Wallet penerima tidak ditemukan.");

        if (sender.Id == receiver.Id)
            throw new InvalidOperationException("Tidak dapat melakukan transfer ke wallet sendiri.");

        if (sender.Balance < request.Amount)
            throw new InvalidOperationException("Saldo tidak mencukupi.");

        var senderBefore = sender.Balance;
        var receiverBefore = receiver.Balance;
        var amount = request.Amount;

        sender.Debit(amount, now);
        receiver.Credit(amount, now);

        var transaction = Transaction.CreateTransfer(
            referenceNo: $"TRF-{GenerateNumber()}",
            senderWalletId: sender.Id,
            receiverWalletId: receiver.Id,
            amount: amount,
            description: string.IsNullOrWhiteSpace(request.Description)
                ? $"Transfer ke {receiver.WalletNumber}"
                : request.Description.Trim(),
            nowUtc: now);

        await transactionRepo.AddAsync(transaction, ct);

        await walletMutationRepo.AddAsync(WalletMutation.CreateOut(
            transaction: transaction, walletId: sender.Id, amount: amount,
            balanceBefore: senderBefore, balanceAfter: sender.Balance, nowUtc: now), ct);

        await walletMutationRepo.AddAsync(WalletMutation.CreateIn(
            transaction: transaction, walletId: receiver.Id, amount: amount,
            balanceBefore: receiverBefore, balanceAfter: receiver.Balance, nowUtc: now), ct);

        await unitOfWork.SaveChangesAsync(ct);

        await auditLogRepo.AddAsync(AuditLog.Create(
            action: "TRANSFER_CREATED",
            entityType: "Transaction",
            entityId: transaction.Id.ToString(),
            outcome: OutcomeEnum.SUCCESS,
            description: "Transfer berhasil.",
            actorUserId: sender.UserId,
            transactionId: transaction.Id,
            correlationId: correlationId,
            nowUtc: now), ct);

        var response = new TransferResponse
        {
            TransactionId = transaction.Id,
            ReferenceNo = transaction.ReferenceNo,
            SenderWalletId = sender.Id,
            ReceiverWalletId = receiver.Id,
            ReceiverWalletNumber = receiver.WalletNumber,
            Amount = amount,
            Status = transaction.Status.ToString(),
            Description = transaction.Description,
            SenderBalanceAfter = sender.Balance,
            CompletedAtUtc = transaction.CompletedAtUtc!.Value
        };

        return (response, sender.Id);
    }

    private static TransferResponse ReplayResponse(IdempotencyRequest existing, string requestHash)
    {
        if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
        {
            throw new IdempotencyConflictException(
                "Idempotency-Key sudah digunakan dengan payload request yang berbeda.");
        }

        if (existing.Status == "Completed" && !string.IsNullOrWhiteSpace(existing.ResponseJson))
        {
            return JsonSerializer.Deserialize<TransferResponse>(existing.ResponseJson)
                   ?? throw new InvalidOperationException("Gagal membaca response idempotency tersimpan.");
        }

        throw new IdempotencyConflictException(
            "Permintaan transfer dengan Idempotency-Key ini sedang diproses.");
    }

    private async Task WriteRejectedAuditLogAsync(
        long? senderWalletId,
        OutcomeEnum outcome,
        string reason,
        long currentUserId,
        string correlationId,
        DateTime now)
    {
        await auditLogRepo.AddAsync(AuditLog.Create(
            action: "TRANSFER_REJECTED",
            entityType: "Wallet",
            entityId: (senderWalletId ?? 0).ToString(),
            outcome: outcome,
            description: reason,
            actorUserId: currentUserId,
            transactionId: null,
            correlationId: correlationId,
            nowUtc: now), CancellationToken.None);

        await unitOfWork.SaveChangesAsync(CancellationToken.None);
    }

    private static string ComputeRequestHash(CreateTransferRequest request)
    {
        var canonical = $"{request.ReceiverWalletNumber.Trim().ToUpperInvariant()}|{request.Amount:0.00}|{request.Description?.Trim() ?? string.Empty}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(canonical));
        return Convert.ToHexString(bytes);
    }

    private static string GenerateNumber()
    {
        return string.Concat(Enumerable.Range(0, 10)
            .Select(_ => RandomNumberGenerator.GetInt32(0, 10)));
    }
}
