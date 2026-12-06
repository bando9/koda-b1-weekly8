using Ewallet.Application.Abstractions.Caching;
using Ewallet.Application.DTOs;
using Ewallet.Application.Repositories;

namespace Ewallet.Application.Services;

public interface IPaymentMethodService
{
    Task<IReadOnlyList<PaymentMethodResponse>> GetActiveAsync(CancellationToken ct);
}

public sealed class PaymentMethodService(IPaymentMethodRepository repository,ICacheService cacheService) : IPaymentMethodService
{
    public static readonly TimeSpan CacheTtl = TimeSpan.FromHours(1);
    public async Task<IReadOnlyList<PaymentMethodResponse>> GetActiveAsync(CancellationToken ct)
    {
        var result = await cacheService.GetOrCreateAsync<IReadOnlyList<PaymentMethodResponse>>("payment-methods:active", async token => await repository.GetActiveAsync(token), CacheTtl,ct);    
    
        return result ?? [];
    }
}
