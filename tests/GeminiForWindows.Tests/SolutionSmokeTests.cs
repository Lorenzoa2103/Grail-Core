using GeminiForWindows.Core;
using GeminiForWindows.Tools;

namespace GeminiForWindows.Tests;

public class SolutionSmokeTests
{
    [Fact]
    public void Projects_ExposeExpectedMetadata()
    {
        Assert.Equal("GeminiForWindows", AppInfo.Name);
        Assert.Equal("windows", ToolsCatalog.Platform);
        Assert.Equal("GeminiForWindows.McpServer", typeof(McpServer.Program).Assembly.GetName().Name);
    }

    [Fact]
    public void Core_DoesNotReferenceWpfUiAssemblies()
    {
        var referencedNames = typeof(AppInfo).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name);

        Assert.DoesNotContain("PresentationFramework", referencedNames);
        Assert.DoesNotContain("PresentationCore", referencedNames);
        Assert.DoesNotContain("WindowsBase", referencedNames);
    }
}

