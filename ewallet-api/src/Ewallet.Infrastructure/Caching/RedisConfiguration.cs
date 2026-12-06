using Ewallet.Application.Abstractions.Caching;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ewallet.Infrastructure.Caching;

public static class RedisConfiguration
{
    public static IServiceCollection AddRedisCaching(
        this IServiceCollection services, IConfiguration configuration
    )
    {
        var connectionString = configuration.GetConnectionString("Redis");

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException("Redis connection string is not configured");
        }

        var instanceName = configuration["Redis:InstanceName"] ?? "KodaWallet";

        services.AddStackExchangeRedisCache(options =>
        {
            options.Configuration = connectionString;
            options.InstanceName = instanceName;
        });

        services.AddScoped<ICacheService, RedisCacheService>();

        return services;
    }
}