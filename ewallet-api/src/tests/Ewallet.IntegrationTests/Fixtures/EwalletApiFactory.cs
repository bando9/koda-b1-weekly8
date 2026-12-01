using Ewallet.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ewallet.IntegrationTests.Fixtures;

public sealed class EwalletApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _testDbName = $"KodaWallet_Test_{Guid.NewGuid():N}";
    private string TestConnectionString =>
        $"Server=localhost;Database={_testDbName};Integrated Security=True;Encrypt=True;TrustServerCertificate=True;";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.UseSetting("ConnectionStrings:newEwallet", TestConnectionString);
        builder.UseSetting("Jwt:Issuer", "KodaWallet.TestIssuer");
        builder.UseSetting("Jwt:Audience", "KodaWallet.TestAudience");
        builder.UseSetting("Jwt:AccessTokenMinutes", "15");
        builder.UseSetting("Jwt:SigningKeyBase64", Convert.ToBase64String(
            System.Text.Encoding.UTF8.GetBytes("SuperSecretTestingSigningKey_Minimum32Bytes!")));

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<DbContextOptions<AppDbContext>>();
            services.AddDbContext<AppDbContext>(options =>
                options.UseSqlServer(TestConnectionString));
        });
    }

    public async Task InitializeAsync()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(TestConnectionString)
            .Options;

        await using var db = new AppDbContext(options);
        await db.Database.MigrateAsync();
    }

    public new async Task DisposeAsync()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(TestConnectionString)
            .Options;

        await using var db = new AppDbContext(options);
        await db.Database.EnsureDeletedAsync();

        await base.DisposeAsync();
    }
}