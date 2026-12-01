using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Ewallet.Application.DTOs;
using Ewallet.Domain.Entities;
using Ewallet.Infrastructure.Persistence;
using Ewallet.IntegrationTests.Fixtures;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ewallet.IntegrationTests.Endpoints;

public sealed class AuthEndpointsTests : IClassFixture<EwalletApiFactory>, IDisposable
{
    private readonly EwalletApiFactory _factory;
    private readonly HttpClient _client;

    public AuthEndpointsTests(EwalletApiFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
    }

    [Fact]
    public async Task Register_WithValidData_ShouldReturn201AndCreateCustomerWithZeroBalanceWalletInDb()
    {
        
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..8];
        var request = new RegisterRequest(
            FullName: "Bando Mega Test",
            UserName: $"bando_{uniqueSuffix}",
            Email: $"bando.{uniqueSuffix}@test.local",
            PhoneNumber: $"0812{Random.Shared.Next(10000000, 99999999)}",
            Password: "Password123!"
        );

        
        using var response = await _client.PostAsJsonAsync("/api/v1/auth/register", request);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var body = await response.Content.ReadFromJsonAsync<AuthUserResponse>();
        Assert.NotNull(body);
        Assert.Equal(request.Email, body.Email);
        Assert.Equal("CUSTOMER", body.Role);
        Assert.Equal(0m, body.Balance);
        Assert.True(body.WalletId > 0);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var walletInDb = await db.Wallets
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.UserId == body.Id);

        Assert.NotNull(walletInDb);
        Assert.Equal(0m, walletInDb.Balance);
        Assert.Equal(WalletStatusEnum.ACTIVE, walletInDb.Status);
        Assert.False(string.IsNullOrWhiteSpace(walletInDb.WalletNumber));
    }

    [Fact]
    public async Task Register_WithDuplicateEmail_ShouldReturn409Conflict()
    {
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..8];
        var email = $"dup.{uniqueSuffix}@test.local";

        var firstRequest = new RegisterRequest(
            FullName: "User Pertama",
            UserName: $"user1_{uniqueSuffix}",
            Email: email,
            PhoneNumber: $"0813{Random.Shared.Next(10000000, 99999999)}",
            Password: "Password123!"
        );

        using var firstResponse = await _client.PostAsJsonAsync("/api/v1/auth/register", firstRequest);
        Assert.Equal(HttpStatusCode.Created, firstResponse.StatusCode);

        var secondRequest = new RegisterRequest(
            FullName: "User Kedua",
            UserName: $"user2_{uniqueSuffix}",
            Email: email,
            PhoneNumber: $"0814{Random.Shared.Next(10000000, 99999999)}",
            Password: "Password123!"
        );

        
        using var secondResponse = await _client.PostAsJsonAsync("/api/v1/auth/register", secondRequest);

        Assert.Equal(HttpStatusCode.Conflict, secondResponse.StatusCode);
    }

    [Fact]
    public async Task Login_WithValidCredentials_ShouldReturn200WithJwtTokenThatCanAccessProtectedEndpoint()
    {
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..8];
        const string password = "StrongPassword123!";
        var registerReq = new RegisterRequest(
            FullName: "Login Valid User",
            UserName: $"login_{uniqueSuffix}",
            Email: $"login.{uniqueSuffix}@test.local",
            PhoneNumber: $"0815{Random.Shared.Next(10000000, 99999999)}",
            Password: password
        );

        using var regRes = await _client.PostAsJsonAsync("/api/v1/auth/register", registerReq);
        Assert.Equal(HttpStatusCode.Created, regRes.StatusCode);

        var loginReq = new LoginRequest(Identifier: registerReq.Email, Password: password);

        
        using var loginRes = await _client.PostAsJsonAsync("/api/v1/auth/login", loginReq);

        Assert.Equal(HttpStatusCode.OK, loginRes.StatusCode);

        var loginBody = await loginRes.Content.ReadFromJsonAsync<LoginResponse>();
        Assert.NotNull(loginBody);
        Assert.Equal("Bearer", loginBody.TokenType);
        Assert.False(string.IsNullOrWhiteSpace(loginBody.AccessToken));
        Assert.Equal(registerReq.Email, loginBody.User.Email);

        using var meRequest = new HttpRequestMessage(HttpMethod.Get, "/api/v1/auth/me");
        meRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", loginBody.AccessToken);

        using var meResponse = await _client.SendAsync(meRequest);
        Assert.Equal(HttpStatusCode.OK, meResponse.StatusCode);
    }

    [Fact]
    public async Task Login_WithWrongPassword_ShouldReturn401Unauthorized()
    {
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..8];
        var registerReq = new RegisterRequest(
            FullName: "Wrong Pass User",
            UserName: $"wrong_{uniqueSuffix}",
            Email: $"wrong.{uniqueSuffix}@test.local",
            PhoneNumber: $"0816{Random.Shared.Next(10000000, 99999999)}",
            Password: "CorrectPassword123!"
        );

        using var regRes = await _client.PostAsJsonAsync("/api/v1/auth/register", registerReq);
        Assert.Equal(HttpStatusCode.Created, regRes.StatusCode);

        var invalidLoginReq = new LoginRequest(
            Identifier: registerReq.Email,
            Password: "WrongPassword999!"
        );

        
        using var loginRes = await _client.PostAsJsonAsync("/api/v1/auth/login", invalidLoginReq);

        Assert.Equal(HttpStatusCode.Unauthorized, loginRes.StatusCode);
    }

    public void Dispose()
    {
        _client.Dispose();
    }
}