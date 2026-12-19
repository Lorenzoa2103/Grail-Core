using Grail.Core.Chat;
using Grail.Core.Vision;
using Xunit;

namespace Grail.Tests;

public sealed class Task57VoiceEyesBrowserTests
{
    [Theory]
    [InlineData("compila il form su Chrome")]
    [InlineData("Grail, compila questa pagina con Playwright")]
    [InlineData("browser_execute_form_fill")]
    public void BrowserRequests_RecognizeWebTools(string message)
    {
        ChatIntentClassification classification = ChatIntentRouter.Classify(message);
        Assert.True((classification.Categories & ChatToolCategory.Web) != 0);
    }

    [Fact]
    public void SelectExternalWindow_SkipsGrailMinimizedAndHidden()
    {
        var windows = new[]
        {
            new AgentDesktopWindow("w-1", "Grail.App", "Grail Widget", true, false, true),
            new AgentDesktopWindow("w-2", "chrome", "Modulo", false, true, true),
            new AgentDesktopWindow("w-3", "chrome", "Modulo", false, false, true)
        };

        AgentDesktopWindow? selected = AgentDesktopEyes.SelectExternalWindow(windows);

        Assert.NotNull(selected);
        Assert.Equal("w-3", selected.Id);
    }
}
