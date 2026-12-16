using Grail.Core;
using Grail.Tools;

namespace Grail.Tests;

public class SolutionSmokeTests
{
    [Fact]
    public void Projects_ExposeExpectedMetadata()
    {
        Assert.Equal("Grail", AppInfo.Name);
        Assert.Equal("windows", ToolsCatalog.Platform);
        Assert.Equal("Grail.McpServer", typeof(McpServer.Program).Assembly.GetName().Name);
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

