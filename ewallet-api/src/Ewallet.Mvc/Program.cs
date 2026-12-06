using Ewallet.Infrastructure.Persistence;
using Ewallet.Infrastructure.Persistence.Seeders;
using Ewallet.Mvc.Middlewares;
using Ewallet.Application.Services;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;
using Ewallet.Infrastructure;
using System.Threading.RateLimiting;
using Ewallet.Infrastructure.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using Microsoft.OpenApi;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.OpenApi;
using Ewallet.Application.Security;
using Microsoft.Extensions.Http.Resilience;
using Polly.CircuitBreaker;
using Polly.Timeout;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Ewallet.Application.Abstractions.Observability;
using Ewallet.Application.Abstractions.Caching;
using Ewallet.Infrastructure.Caching;
using Microsoft.Extensions.Caching.Distributed;

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.
builder.Services.AddControllersWithViews();

builder.Services.AddSingleton(TimeProvider.System);

builder.Services.AddOpenApi(options =>
{
    options.AddDocumentTransformer<BearerSecuritySchemeTransformer>();
});

builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();

// *Service
builder.Services.AddScoped<IPaymentMethodService, PaymentMethodService>();
builder.Services.AddScoped<ITopUpService, TopUpService>();
builder.Services.AddScoped<IHistoryService, HistoryService>();
builder.Services.AddScoped<ITransferService, TransferService>();
builder.Services.AddScoped<IAuditLogService, AuditLogService>();

builder.Services.AddInfrastructure(builder.Configuration);


var authPermitLimit = builder.Configuration.GetValue<int>("RateLimiting:AuthPermitLimit", 5);
var authWindowMinutes = builder.Configuration.GetValue<int>("RateLimiting:AuthWindowMinutes", 1);
var refreshPermitLimit = builder.Configuration.GetValue<int>("RateLimiting:RefreshPermitLimit", 10);
var refreshWindowMinutes = builder.Configuration.GetValue<int>("RateLimiting:RefreshWindowMinutes", 2);

// *RateLimiter
builder.Services.AddRateLimiter(options =>
{
    
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.ContentType="application/problem+json";

        int? retryAfterSeconds=null;
        if(context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            retryAfterSeconds=(int)Math.Ceiling(retryAfter.TotalSeconds);
            context.HttpContext.Response.Headers.RetryAfter=retryAfterSeconds.ToString();
        }

        var problemDetails = new ProblemDetails
        {
            Status= StatusCodes.Status429TooManyRequests,
            Title="Too Many Requests",
            Detail = retryAfterSeconds.HasValue
                        ? $"Terlalu banyak percobaan, silahkan coba lagi dalam {retryAfterSeconds} detik."
                        : "Terlalu banyak percobaan, silahkan coba lagi.",
            Instance = context.HttpContext.Request.Path
        };

        await context.HttpContext.Response.WriteAsJsonAsync(problemDetails,cancellationToken);        
    };

    options.AddPolicy("auth", ctx =>
    {
        var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "nihil";
        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"login: {ip}",
            factory: _=> new FixedWindowRateLimiterOptions
            {
                PermitLimit=authPermitLimit,
                Window=TimeSpan.FromMinutes(authWindowMinutes),
                QueueLimit=0,
                AutoReplenishment=true
            }
        );
    });

    options.AddPolicy("auth-refresh", context =>
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "Nihil";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"refresh:{ip}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = refreshPermitLimit,
                Window = TimeSpan.FromMinutes(refreshWindowMinutes),
                QueueLimit = 0,
                AutoReplenishment = true
            }
        );
    });
});

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICorrelationIdAccessor, HttpContextCorrelationIdAccessor>();

builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.TraceIdentifier;
    };
});

var allowedOrigins = builder.Configuration
    .GetSection("Cors:AllowedOrigins")
    .Get<string[]>() ?? [];

builder.Services.AddCors(option =>
{
    option.AddPolicy("ReactClient", policy =>
    {
        policy.WithOrigins(allowedOrigins)
        .AllowAnyHeader()
        .AllowAnyMethod()
        .WithExposedHeaders(CorrelationIdMiddleware.HeaderName)
        .AllowCredentials();
    });
});

builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>(
        name: "sql-server",
        failureStatus: HealthStatus.Unhealthy,
        tags: new[] { "ready" }
    );

// *JWT
var jwtOption = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()
        ?? throw new InvalidOperationException("Konfigurasi JWT blm dilakukan");

if(string.IsNullOrWhiteSpace(jwtOption.Issuer))
    throw new InvalidOperationException("Jwt Issuer blm tersedia");
if(string.IsNullOrWhiteSpace(jwtOption.Audience))
    throw new InvalidOperationException("Jwt Audience blm tersedia");
if(jwtOption.AccessTokenMinutes is <1 or >60)
    throw new InvalidOperationException("Jwt Access Token Minutes hanya antara 1-60 detik");

byte[] signingKeyBytes;
try
{
    signingKeyBytes = Convert.FromBase64String(jwtOption.SigningKeyBase64);
}
catch (FormatException e)
{
    throw new InvalidOperationException("Jwt SigningKeyBase64 tidak menggunakan standar Base 64",e);
}

if(signingKeyBytes.Length <32) throw new InvalidOperationException("Jwt signing key minimal 32 byte");


// *Authenticatoin
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
   options.MapInboundClaims = false;
   options.IncludeErrorDetails = false;
   options.TokenValidationParameters = new TokenValidationParameters
   {
       ValidateIssuer=true,
       ValidIssuer=jwtOption.Issuer,
       ValidateAudience=true,
       ValidAudience=jwtOption.Audience,
       ValidateIssuerSigningKey=true,
       IssuerSigningKey=new SymmetricSecurityKey(signingKeyBytes),
       RequireSignedTokens = true,
       ValidAlgorithms = [
           SecurityAlgorithms.HmacSha256
       ],
       ValidateLifetime = true,
       RequireExpirationTime=true,
       ClockSkew = TimeSpan.Zero,
       NameClaimType =JwtRegisteredClaimNames.Sub,
       RoleClaimType = "role"
   }; 
});

// *Authorization
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AppPolicies.CanAccessCustomerWallet, policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.RequireRole(AppRoles.Customer);
    });

    options.AddPolicy(AppPolicies.CanPerformTransactions, policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.RequireRole(AppRoles.Customer);
    });

    options.AddPolicy(AppPolicies.CanManageUsers, policy =>
    {
        policy.RequireAuthenticatedUser();
        policy.RequireRole(AppRoles.Admin);
    });
});

// *Resilience
if (builder.Environment.IsDevelopment())
{
builder.Services
    .AddHttpClient("PaymentGateway", client =>
    {
        var baseUrl = builder.Configuration["ExternalServices:PaymentGateway:BaseUrl"]
                      ?? "http://localhost:5299";

        client.BaseAddress = new Uri(baseUrl);
        client.Timeout = Timeout.InfiniteTimeSpan;
    })
    .AddStandardResilienceHandler(options =>
    {
        // *TimeOut
        options.TotalRequestTimeout.Timeout = TimeSpan.FromSeconds(12);

        // *Retry
        options.AttemptTimeout.Timeout = TimeSpan.FromSeconds(3);
        options.Retry.MaxRetryAttempts = 2;
        options.Retry.Delay = TimeSpan.FromMilliseconds(500);
        options.Retry.UseJitter = true;
        options.Retry.DisableForUnsafeHttpMethods();

        // *Circuit Breaker
        options.CircuitBreaker.FailureRatio = 0.5;
        options.CircuitBreaker.MinimumThroughput = 4;
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromSeconds(20);
        options.CircuitBreaker.BreakDuration = TimeSpan.FromSeconds(10);
    });
}

if (builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddDistributedMemoryCache();
    builder.Services.AddScoped<ICacheService, RedisCacheService>();
}
else
{
    builder.Services.AddRedisCaching(builder.Configuration);
}

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var services = scope.ServiceProvider;
    var dbContext = services.GetRequiredService<AppDbContext>();
    var isDevOrTest = app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing");

    await dbContext.Database.MigrateAsync();

    await PaymentMethodSeedData.SeedAsync(dbContext);
    await IdentitySeeder.SeedAsync(services, isDevOrTest);

    if (isDevOrTest)
    {
        await TransactionSeedData.SeedAsync(dbContext);
    }
}

app.UseExceptionHandler();

if (app.Environment.IsDevelopment())
{
    app.MapGet("/api/v1/demo/payment-gateway", async Task<IResult> (
        string? scenario,
        IHttpClientFactory factory,
        ILoggerFactory loggerFactory,
        CancellationToken ct) =>
    {
        var logger = loggerFactory.CreateLogger("KodaWallet.PaymentGateway");
        using var client = factory.CreateClient("PaymentGateway");

        try
        {
            var path = "/pg/verify?referenceNo=PROV-DEMO-001&scenario="
                       + Uri.EscapeDataString(scenario ?? "normal");

            using var response = await client.GetAsync(path, ct);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Payment Gateway mengembalikan status {StatusCode}", (int)response.StatusCode);
                return Results.Problem(
                    title: "Payment Gateway Unavailable",
                    detail: "Layanan verifikasi pembayaran sedang bermasalah.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            return Results.Content(body, "application/json");
        }
        catch (TimeoutRejectedException)
        {
            logger.LogWarning("Payment Gateway request timeout");
            return Results.Problem(
                title: "Payment Gateway Timeout",
                detail: "Waktu tunggu verifikasi pembayaran habis.",
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (BrokenCircuitException)
        {
            logger.LogWarning("Payment Gateway circuit breaker sedang OPEN");
            return Results.Problem(
                title: "Payment Gateway Temporarily Unavailable",
                detail: "Sirkuit proteksi aktif karena kegagalan berulang. Coba beberapa saat lagi.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (HttpRequestException ex)
        {
            logger.LogError(ex, "Koneksi ke Payment Gateway gagal");
            return Results.Problem(
                title: "Payment Gateway Connection Failed",
                detail: "Tidak dapat terhubung ke layanan Payment Gateway.",
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }).AllowAnonymous();

    app.MapGet("/api/dev/redis-test", async(
        IDistributedCache cache,
        CancellationToken ct )=>
    {
        const string key = "connection-test";
        const string message = "Redis connection successfull";

        await cache.SetStringAsync(
            key,
            message,
            new DistributedCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5)
            },ct);
        
        var result = await cache.GetStringAsync(key,ct);

        if(result != message)
        {
            return Results.Problem(
                statusCode: 503,
                detail: "Redis verification failed."
            );
        }

        return Results.Ok(new
        {
            status = "Connected",
            key,
            value = result
        });
    }).AllowAnonymous();
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{

    app.MapOpenApi();

    app.UseExceptionHandler("/Home/Error");
    

    app.MapScalarApiReference("/scalar",options => 
    {
        options
            .WithTitle("Ewallet API").WithDefaultHttpClient(ScalarTarget.CSharp, ScalarClient.HttpClient)
            .AddPreferredSecuritySchemes("Bearer");;
    });
    
    app.MapGet("/", () => Results.Redirect("/scalar"));
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<RequestTimingMiddleware>();
app.UseExceptionHandler();

app.UseHttpsRedirection();
app.UseRouting();

app.UseCors("ReactClient");

app.UseAuthentication();

app.UseAuthorization();

app.UseRateLimiter();

app.MapHealthChecks(
    "/health/live",
    new HealthCheckOptions
    {
        Predicate = _ => false
    }
).AllowAnonymous();

app.MapHealthChecks(
    "/health/ready",
    new HealthCheckOptions
    {
        Predicate = check => check.Tags.Contains("ready"),
        ResponseWriter = async (context, report) =>
        {
            context.Response.ContentType = "application/json";

            var response = new
            {
                status = report.Status.ToString(),
                totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 2),
                checks = report.Entries.Select(e => new
                {
                    name = e.Key,
                    status = e.Value.Status.ToString(),
                    durationMs = Math.Round(e.Value.Duration.TotalMilliseconds, 2),
                    error = e.Value.Exception?.Message
                })
            };

            await context.Response.WriteAsJsonAsync(response);
        }
    }
).AllowAnonymous();



app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();


app.Run();


public partial class Program { }

internal sealed class BearerSecuritySchemeTransformer(
    IAuthenticationSchemeProvider authenticationSchemeProvider) : IOpenApiDocumentTransformer
{
    public async Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        var authenticationSchemes = await authenticationSchemeProvider.GetAllSchemesAsync();
        if (authenticationSchemes.Any(authScheme => authScheme.Name == "Bearer"))
        {
            var requirements = new Dictionary<string, IOpenApiSecurityScheme>
            {
                ["Bearer"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    In = ParameterLocation.Header,
                    BearerFormat = "JWT",
                    Description = "Masukkan token JWT"
                }
            };

            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes = requirements;

            foreach (var pathItem in document.Paths.Values)
            {
                if (pathItem.Operations is null) continue;

                foreach (var operation in pathItem.Operations.Values)
                {
                    operation.Security ??= [];
                    operation.Security.Add(new OpenApiSecurityRequirement
                    {
                        [new OpenApiSecuritySchemeReference("Bearer", document)] = []
                    });
                }
            }
        }
    }
}


