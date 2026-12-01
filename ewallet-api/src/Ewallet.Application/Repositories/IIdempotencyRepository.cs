
using Ewallet.Domain.Entities;

public interface IIdempotencyRepository
{
    Task<IdempotencyRequest?> FindAsync(long userId, string scope, Guid key, CancellationToken ct);
    Task AddAsync(IdempotencyRequest request, CancellationToken ct);
}
