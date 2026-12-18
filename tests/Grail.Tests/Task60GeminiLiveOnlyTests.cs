namespace Grail.Tests;

public sealed class Task60GeminiLiveOnlyTests
{
    [Fact]
    public void OldVoicePipeline_IsRemoved_AndMicrophoneIsGreenRedOnly()
    {
        string root = FindRepoRoot();
        string[] removed =
        [
            "src/Grail.Core/Voice/VoiceReadyCoordinator.cs",
            "src/Grail.Core/Voice/CompositeWakeWordEngine.cs",
            "src/Grail.Tools/Voice/PiperTextToSpeech.cs",
            "src/Grail.Tools/Voice/WindowsSapiTranscriber.cs",
            "src/Grail.Tools/Voice/OpenWakeWordProcessEngine.cs",
            "src/Grail.App/Assets/openwakeword_worker.py"
        ];
        Assert.All(removed, path => Assert.False(File.Exists(Path.Combine(root, path)), path));

        string chat = File.ReadAllText(Path.Combine(root, "src/Grail.App/Views/ChatSectionView.xaml.cs"));
        Assert.Contains("verde", chat, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rosso", chat, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ChatMuteButton", chat);
        Assert.DoesNotContain("VoiceChatModeButton", chat);
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "TASKS.md")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Repo root not found.");
    }
}
