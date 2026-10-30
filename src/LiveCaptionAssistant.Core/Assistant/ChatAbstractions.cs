namespace LiveCaptionAssistant.Core.Assistant;

public sealed record ChatRequest(string ModelId, ChatThinking Thinking, string Instructions, string Input);

public interface IChatResponseClient
{
    /// <summary>Streams the answer text as it is generated.</summary>
    IAsyncEnumerable<string> StreamResponseAsync(ChatRequest request, CancellationToken cancellationToken);
}

public sealed class ChatServiceException : Exception
{
    public const string UsageLimitExceededCode = "subscription_sharing_usage_limit_exceeded";
    public const string InvalidUserCode = "subscription_sharing_invalid_user";

    public ChatServiceException()
    {
    }

    public ChatServiceException(string message)
        : base(message)
    {
    }

    public ChatServiceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ChatServiceException(string message, string? errorCode, int? statusCode, string? requestId = null)
        : base(message)
    {
        ErrorCode = errorCode;
        StatusCode = statusCode;
        RequestId = requestId;
    }

    public string? ErrorCode { get; }

    public int? StatusCode { get; }

    public string? RequestId { get; }

    public bool IsUsageLimit => ErrorCode == UsageLimitExceededCode;
}
