using System.Text.Json;
using Ewallet.Application.Abstractions.Caching;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace Ewallet.Infrastructure.Caching;

public sealed class RedisCacheService(
    IDistributedCache cache,
    ILogger<RedisCacheService> logger
) : ICacheService
{
    public async Task<T?> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T?>> factory, TimeSpan expiration, CancellationToken ct = default) where T : class
    {
        try
        {
            var cacheData = await cache.GetStringAsync(key, ct);
            if(cacheData is not null)
            {
                var result = JsonSerializer.Deserialize<T>(cacheData);
                if(result is not null)
                {
                    logger.LogDebug("Cache HIT for {CacheKey}", key);
                    return result;
                }

                logger.LogDebug("Cache MISS for {CacheKey}",key);
            }
        }
        catch (Exception ex) when (
            ex is RedisConnectionException
            or RedisTimeoutException
            or JsonException
        )
        {
            logger.LogWarning(ex, "Cache read failder for {CacheKey}. Falling back to database",key);
        }

        var data = await factory(ct);
        if(data is null) return null;

        try
        {
            var json = JsonSerializer.Serialize(data);
            await cache.SetStringAsync(
                key,
                json,
                new DistributedCacheEntryOptions
                {
                    AbsoluteExpirationRelativeToNow = expiration
                }
            );
        }
        catch (Exception ex) when(
            ex is RedisConnectionException
            or RedisTimeoutException
        )
        {
            logger.LogWarning(ex, "Cache write failed for {CacheKey}", key);
        }

        return data;
    }

    public async Task RemoveAsync(string key, CancellationToken ct = default)
    {
        try
        {
            await cache.RemoveAsync(key,ct);
            logger.LogDebug("Cache invalidated for {CacheKey}",key);
        }
        catch (Exception ex) when (
            ex is RedisConnectionException
            or RedisTimeoutException
        )
        {
            logger.LogWarning(ex, "Cache invalidation failed for {CacheKey}",key);
        }
    }
}