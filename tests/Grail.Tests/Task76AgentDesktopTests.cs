using Grail.Core.Vision;
using Grail.Tools.Vision;

namespace Grail.Tests;

/// <summary>Task 76: occhi via agent-desktop, nessuno screenshot/fallback immagine.</summary>
public sealed class Task76AgentDesktopTests
{
    private const string VsCodeSnapshot = """
        {"version":"2.7","ok":true,"command":"snapshot","data":{
          "app":"Code","snapshot_id":"s1","ref_count":8,"complete":true,
          "window":{"id":"w-9","title":"main.py - Visual Studio Code"},
          "tree":{"role":"window","name":"main.py - Visual Studio Code","children":[
            {"role":"button","name":"File","ref_id":"@s1:e1","states":[]},
            {"role":"document","name":"main.py","ref_id":"@s1:e2","states":["focused"],
             "value":"def saluta(nome):\n    return f'Ciao {nome}'\n\nprint(saluta('mondo'))"},
            {"role":"textfield","name":"Password","ref_id":"@s1:e3","states":["secure"],"value":"segreto"},
            {"role":"statictext","name":"Python 3.12","states":[]}
          ]}}}
        """;

    [Fact]
    public void ParseSnapshot_VsCode_ExtractsEditorTextControlsAndSkipsSecure()
    {
        AgentDesktopSnapshot snapshot = AgentDesktopEyes.ParseSnapshotEnvelope(VsCodeSnapshot);

        Assert.True(snapshot.IsSuccess);
        Assert.Equal("Code", snapshot.App);
        Assert.True(snapshot.Complete);
        string? text = AgentDesktopEyes.ExtractVisibleText(snapshot.Root, 8192);
        Assert.Contains("def saluta(nome):", text, StringComparison.Ordinal);
        Assert.DoesNotContain("segreto", text, StringComparison.Ordinal);
        Assert.Contains(AgentDesktopEyes.ExtractControls(snapshot.Root, 20),
            c => c.ControlType == "Document");
        Assert.Contains("@s1:e2", AgentDesktopEyes.FindTextRefs(snapshot.Root));
        Assert.DoesNotContain("@s1:e3", AgentDesktopEyes.FindTextRefs(snapshot.Root));
    }

    [Fact]
    public void ParseGet_ValueExceedsReadLimit_CarriesNumbers()
    {
        AgentDesktopGetResult get = AgentDesktopEyes.ParseGetEnvelope("""
            {"version":"2.7","ok":false,"command":"get","error":{
              "code":"ACTION_FAILED","message":"too long",
              "details":{"kind":"value_exceeds_read_limit","value_length":5000,"read_limit":2048,"retryable":false},
              "disposition":{"delivery":"not_delivered","retry":"safe"}}}
            """);

        Assert.False(get.IsSuccess);
        Assert.Equal("value_exceeds_read_limit", get.ErrorKind);
        Assert.Equal(5000, get.ValueLength);
        Assert.Equal(2048, get.ReadLimit);
        Assert.Equal(2048, AgentDesktopEyes.TextReadLimitChars);
    }

    [Fact]
    public void SparseElectronTree_IsDetectedForSettleRetry()
    {
        AgentDesktopSnapshot sparse = AgentDesktopEyes.ParseSnapshotEnvelope("""
            {"ok":true,"command":"snapshot","data":{"app":"Code","snapshot_id":"s2",
             "ref_count":1,"complete":false,"tree":{"role":"window","name":"Code","children":[]}}}
            """);

        Assert.True(AgentDesktopEyes.IsSparse(sparse, null));
        Assert.True(AgentDesktopEyes.LooksLikeElectronApp("Code"));
        Assert.Equal(30_000, AgentDesktopEyes.OnDemandTimeoutMs);
    }

    [Fact]
    public void Probe_OnDemand_ReadsEditorTextViaSnapshotAndGet()
    {
        var runner = new FakeRunner(args => args[0] switch
        {
            "snapshot" => VsCodeSnapshot,
            "get" => """{"ok":true,"command":"get","data":{"value":"def saluta(nome):\n    return f'Ciao {nome}'"}}""",
            _ => """{"ok":false,"error":{"code":"INVALID_ARGS","message":"no"}}"""
        });
        var probe = new AgentDesktopCopilotScreenProbe(runner, currentProcessId: 9999,
            settleDelay: (_, _) => { });

        RawForegroundScreenSample? sample = probe.ProbeForeground(20, includeVisibleText: true);

        Assert.NotNull(sample);
        Assert.Equal("Code", sample.ProcessName);
        Assert.Contains("def saluta", sample.VisibleTextOnDemand, StringComparison.Ordinal);
        Assert.Contains(runner.Calls, c => c[0] == "snapshot" && c.Contains("--timeout-ms") && c.Contains("30000"));
        Assert.DoesNotContain(runner.Calls, c => c.Contains("screenshot"));
    }

    [Fact]
    public void Probe_GetExceedsLimit_DeclaresLimitationWithNumbers()
    {
        const string snapshot = """
            {"ok":true,"command":"snapshot","data":{"app":"Code","snapshot_id":"s3","ref_count":9,"complete":true,
             "window":{"id":"w-1","title":"big.py - Visual Studio Code"},
             "tree":{"role":"window","name":"big.py","children":[
               {"role":"document","name":"big.py","ref_id":"@s3:e1","states":["focused"]},
               {"role":"button","name":"File","ref_id":"@s3:e2","states":[]},
               {"role":"button","name":"Edit","ref_id":"@s3:e3","states":[]},
               {"role":"button","name":"View","ref_id":"@s3:e4","states":[]},
               {"role":"button","name":"Run","ref_id":"@s3:e5","states":[]},
               {"role":"statictext","name":"Ln 1, Col 1 - Python - UTF-8 - LF - spazi: 4","states":[]}
             ]}}}
            """;
        var runner = new FakeRunner(args => args[0] == "snapshot"
            ? snapshot
            : """{"ok":false,"command":"get","error":{"code":"ACTION_FAILED","message":"too long","details":{"kind":"value_exceeds_read_limit","value_length":5000,"read_limit":2048}}}""");
        var probe = new AgentDesktopCopilotScreenProbe(runner, currentProcessId: 9999,
            settleDelay: (_, _) => { });

        RawForegroundScreenSample? sample = probe.ProbeForeground(20, includeVisibleText: true);

        Assert.NotNull(sample);
        Assert.Contains("5000", sample.ReadLimitation, StringComparison.Ordinal);
        Assert.Contains("2048", sample.ReadLimitation, StringComparison.Ordinal);
        Assert.Contains("non viene inventato", sample.ReadLimitation, StringComparison.Ordinal);
    }

    [Fact]
    public void Client_MissingBundledBinary_DeclaresUnavailableNoPathFallback()
    {
        string emptyDir = Path.Combine(Path.GetTempPath(), "grail-ad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(emptyDir);
        try
        {
            var client = new AgentDesktopClient(baseDirectory: emptyDir);
            Assert.Null(client.ResolveBinaryPath());
            AgentDesktopUnavailableException ex = Assert.Throws<AgentDesktopUnavailableException>(
                () => client.Run(["snapshot"], 3000, CancellationToken.None));
            Assert.Contains("agent-desktop", ex.Message, StringComparison.Ordinal);
            Assert.Contains("Nessun ripiego", ex.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(emptyDir, recursive: true);
        }
    }

    [Fact]
    public void Installer_IsInstalled_DetectsBundledBinaryNextToGrail()
    {
        string dir = Path.Combine(Path.GetTempPath(), "grail-ad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.False(AgentDesktopInstaller.IsInstalled(dir));
            string agentDir = Path.Combine(dir, "agent-desktop");
            Directory.CreateDirectory(agentDir);
            File.WriteAllBytes(Path.Combine(agentDir, AgentDesktopClient.BinaryFileName), [0x4D, 0x5A]);
            Assert.True(AgentDesktopInstaller.IsInstalled(dir));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("cosa sto guardando? riassumimi cosa fa questo file")]
    [InlineData("riassumi questo modulo")]
    [InlineData("riassumimi cosa fa questo codice")]
    public void ScreenDetector_SummarizeFile(string message)
    {
        Assert.Equal(ScreenCommandKind.SummarizePage,
            ScreenContextCommandDetector.Detect(message).Kind);
    }

    private sealed class FakeRunner(Func<IReadOnlyList<string>, string> handler) : IAgentDesktopRunner
    {
        public List<IReadOnlyList<string>> Calls { get; } = [];

        public string Run(IReadOnlyList<string> arguments, int timeoutMs, CancellationToken cancellationToken)
        {
            Calls.Add(arguments.ToArray());
            return handler(arguments);
        }
    }
}
