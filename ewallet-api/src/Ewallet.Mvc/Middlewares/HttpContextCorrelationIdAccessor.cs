using Ewallet.Application.Abstractions.Observability;

namespace Ewallet.Mvc.Middlewares;

public sealed class HttpContextCorrelationIdAccessor(IHttpContextAccessor httpContextAccessor)
    : ICorrelationIdAccessor
{
    public string CorrelationId =>
        httpContextAccessor.HttpContext?.TraceIdentifier ?? Guid.NewGuid().ToString("N");
}