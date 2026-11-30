namespace Ewallet.Infrastructure.Persistence.Entities;

public sealed class IdempotencyRequest
{
    private IdempotencyRequest(){}

    public long UserId {get;private set;}
    public string Scope {get;private set;} = string.Empty;
    public Guid Key  {get;private set;}
    public string RequestHash  {get;private set;} = string.Empty;
    public string Status   {get;private set;} = string.Empty;
    public string? ResponseJson {get;private set;}
    public DateTimeOffset CreatedAtUtc {get;private set;}
    public DateTimeOffset CompletedAtUtc {get;private set;}
    

    public IdempotencyRequest(long userId, string scope, Guid key, string requestHash, DateTimeOffset nowUtc)
    {
        UserId = userId;
        Scope = scope;
        Key = key;
        RequestHash = requestHash;
        Status = "Processing";
        CreatedAtUtc = nowUtc;
    }

    public void Complete(string responseJson, DateTimeOffset nowUtc)
    {
        ResponseJson=responseJson;
        Status="Completed";
        CompletedAtUtc=nowUtc;
    }
    
}