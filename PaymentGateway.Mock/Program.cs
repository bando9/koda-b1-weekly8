var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

int attempts = 0;


app.MapGet("/pg/verify", async Task<IResult> (
    string? referenceNo,
    string? scenario,
    CancellationToken ct) =>
{
    if (scenario == "down")
    {
        app.Logger.LogWarning("Payment Gateway sedang down untuk Ref {Ref}", referenceNo);
        return Results.StatusCode(503);
    }

    if (scenario == "transient")
    {
        var currentAttempt = Interlocked.Increment(ref attempts);
        app.Logger.LogInformation("Payment Gateway Attempt {Attempt} untuk Ref {Ref}", currentAttempt, referenceNo);

        if (currentAttempt <= 2)
        {
            return Results.StatusCode(503);
        }
    }

    if (scenario == "slow")
    {
        await Task.Delay(TimeSpan.FromSeconds(10), ct);
    }

    return Results.Ok(new
    {
        provider = "KodaPay Gateway",
        referenceNo = referenceNo ?? "PROV-TEST",
        paymentStatus = "SETTLED",
        verifiedAtUtc = DateTimeOffset.UtcNow
    });
});

app.Run("http://localhost:5299");