namespace Ewallet.Application.Exceptions;

public sealed class IdempotencyConflictException : Exception
{
    public string ErrorCode {get;}

    public IdempotencyConflictException(string message, string errorCode = "IDEMPOTENCY_CONFLICT") : base(message)
    {
        ErrorCode=errorCode;
    }

    public IdempotencyConflictException(string message, Exception innerException,string errorCode = "IDEMPOTENCY_CONFLICT") : base(message)
    {
        ErrorCode=errorCode;
    }

    
}