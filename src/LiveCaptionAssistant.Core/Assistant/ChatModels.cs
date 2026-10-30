namespace LiveCaptionAssistant.Core.Assistant;

/// <summary>Thinking options of ChatGPT Chat.</summary>
/// <remarks>
/// Medium is the zero value because the source-generated settings serializer gives properties missing
/// from older profiles their zero value, ignoring property initializers.
/// </remarks>
public enum ChatThinking
{
    Medium,
    Instant,
    High,
}

/// <summary>
/// ChatGPT's regular Chat model. Work and Codex models (6.1 Sol, 6 Luna, Astra...) and their
/// effort and speed settings are deliberately not offered.
/// </summary>
public static class ChatGptChat
{
    public const string ModelId = "gpt-5.6-sol";
}
