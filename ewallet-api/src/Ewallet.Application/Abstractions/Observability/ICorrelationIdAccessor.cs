namespace Ewallet.Application.Abstractions.Observability;

public interface ICorrelationIdAccessor
{
    string CorrelationId { get; }
}