using System.Text.Json;
using LiveCaptionAssistant.Core.Assistant;
using LiveCaptionAssistant.Core.Settings;
using LiveCaptionAssistant.Infrastructure.Storage;

namespace LiveCaptionAssistant.Tests.Infrastructure;

public sealed class SettingsSerializationTests
{
    [Theory]
    [InlineData(ChatThinking.Instant)]
    [InlineData(ChatThinking.Medium)]
    [InlineData(ChatThinking.High)]
    public void Chat_thinking_survives_saving_settings(ChatThinking thinking)
    {
        var settings = new AppSettings { ChatThinking = thinking };

        var json = JsonSerializer.Serialize(settings, StorageJsonContext.Default.AppSettings);
        var restored = JsonSerializer.Deserialize(json, StorageJsonContext.Default.AppSettings);

        Assert.NotNull(restored);
        Assert.Equal(thinking, restored.ChatThinking);
    }

    [Fact]
    public void Profiles_saved_with_work_model_settings_start_on_medium_and_keep_everything_else()
    {
        const string saved = """
            {
              "systemAudioDeviceId": "default",
              "captureMicrophone": true,
              "chatModelId": "gpt-5.6-luna",
              "chatReasoningEffort": "low",
              "chatResponseSpeed": "Fast",
              "responsePreferencesVersion": 1,
              "autoAnswerQuestions": true,
              "userBackground": "Senior .NET engineer"
            }
            """;

        var settings = JsonSerializer.Deserialize(saved, StorageJsonContext.Default.AppSettings);

        Assert.NotNull(settings);
        Assert.Equal(ChatThinking.Medium, settings.ChatThinking);
        Assert.True(settings.AutoAnswerQuestions);
        Assert.True(settings.CaptureMicrophone);
        Assert.Equal("default", settings.SystemAudioDeviceId);
        Assert.Equal("Senior .NET engineer", settings.UserBackground);
        var resaved = JsonSerializer.Serialize(settings, StorageJsonContext.Default.AppSettings);
        Assert.DoesNotContain("chatModelId", resaved, StringComparison.Ordinal);
        Assert.DoesNotContain("chatResponseSpeed", resaved, StringComparison.Ordinal);
    }
}
