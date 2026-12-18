using Grail.Core.Chat;
using Grail.Core.UiAutomation;
using Grail.Tools.Vision;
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
            new UiWindowInfo(1, 100, "Grail.App", "Grail Widget", "Window", true, false, new UiBoundingBox(0, 0, 400, 600)),
            new UiWindowInfo(2, 200, "chrome", "Modulo", "Chrome_WidgetWin_1", true, true, new UiBoundingBox(0, 0, 1200, 800)),
            new UiWindowInfo(3, 300, "chrome", "Modulo", "Chrome_WidgetWin_1", true, false, new UiBoundingBox(0, 0, 1200, 800))
        };

        UiWindowInfo? selected = WindowsCopilotScreenProbe.SelectExternalWindow(windows, currentProcessId: 100);

        Assert.NotNull(selected);
        Assert.Equal(3, selected.WindowHandle);
    }
}
