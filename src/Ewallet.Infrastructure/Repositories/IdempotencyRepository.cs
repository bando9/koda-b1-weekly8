using Ewallet.Domain.Entities;
using Ewallet.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Ewallet.Infrastructure.Repositories;

public sealed class IdempotencyRepository(AppDbContext db) : IIdempotencyRepository
{
    private readonly AppDbContext _db = db;

    public Task<IdempotencyRequest?> FindAsync(long userId, string scope, Guid key, CancellationToken ct)
        => _db.IdempotencyRequest
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.UserId == userId && x.Scope == scope && x.Key == key, ct);

    public async Task AddAsync(IdempotencyRequest request, CancellationToken ct)
        => await _db.IdempotencyRequest.AddAsync(request, ct);
}