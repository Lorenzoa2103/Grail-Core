using System.Collections.Concurrent;
using System.Text.Json;
using Grail.Core.Antigravity;
using Grail.Core.Chat;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools.Actions;

namespace Grail.Tests;

public sealed class ChatAgyPolishTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir is not null; i++)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Grail.slnx")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Unable to locate Grail repository root.");
    }

    [Fact]
    public void MarkdownParser_ParsesHeadingsBoldListsCodeTables_WithoutRawDelimiters()
    {
        string md = """
            ## Riepilogo **Grail**

            Testo con **grassetto**, *corsivo*, `codice_inline`, identificatore list_directory e [docs](https://example.com).

            - Primo **elemento**
            - Secondo elemento

            1. Passo uno
            2. Passo due

            ```csharp
            int x = 1 + 2;
            ```

            | Nome | Stato |
            | :--- | :---: |
            | **Chat** | `OK` |
            | AGY | Pronto |

            ---
            """;

        IReadOnlyList<MarkdownBlock> blocks = MarkdownDocumentParser.Parse(md);

        Assert.Equal(7, blocks.Count);

        var heading = Assert.IsType<MarkdownHeadingBlock>(blocks[0]);
        Assert.Equal(2, heading.Level);
        Assert.Contains(heading.Inlines, i => i is MarkdownBoldInline { Text: "Grail" });

        var paragraph = Assert.IsType<MarkdownParagraphBlock>(blocks[1]);
        Assert.Contains(paragraph.Inlines, i => i is MarkdownBoldInline { Text: "grassetto" });
        Assert.Contains(paragraph.Inlines, i => i is MarkdownItalicInline { Text: "corsivo" });
        Assert.Contains(paragraph.Inlines, i => i is MarkdownCodeInline { Code: "codice_inline" });
        Assert.Contains(paragraph.Inlines, i => i is MarkdownTextInline t && t.Text.Contains("list_directory", StringComparison.Ordinal));
        Assert.Contains(paragraph.Inlines, i => i is MarkdownLinkInline { Label: "docs", Url: "https://example.com" });

        var ul = Assert.IsType<MarkdownListBlock>(blocks[2]);
        Assert.False(ul.Ordered);
        Assert.Equal(2, ul.Items.Count);
        Assert.Contains(ul.Items[0], i => i is MarkdownBoldInline { Text: "elemento" });

        var ol = Assert.IsType<MarkdownListBlock>(blocks[3]);
        Assert.True(ol.Ordered);
        Assert.Equal(2, ol.Items.Count);

        var code = Assert.IsType<MarkdownCodeBlock>(blocks[4]);
        Assert.Equal("csharp", code.Language);
        Assert.Equal("int x = 1 + 2;", code.Code);

        var table = Assert.IsType<MarkdownTableBlock>(blocks[5]);
        Assert.Equal(2, table.Headers.Count);
        Assert.Equal(2, table.Rows.Count);
        Assert.Contains(table.Rows[0][0], i => i is MarkdownBoldInline { Text: "Chat" });
        Assert.Contains(table.Rows[0][1], i => i is MarkdownCodeInline { Code: "OK" });

        Assert.IsType<MarkdownThematicBreakBlock>(blocks[6]);

        // Ensure no stray raw ** or | leaked into text runs.
        foreach (MarkdownBlock block in blocks)
        {
            foreach (string raw in ExtractTextRuns(block))
            {
                Assert.DoesNotContain("**", raw, StringComparison.Ordinal);
                Assert.DoesNotContain("|", raw, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void MarkdownParser_HandlesUnclosedCodeFence_AndEmptyInput()
    {
        Assert.Empty(MarkdownDocumentParser.Parse(null));
        Assert.Empty(MarkdownDocumentParser.Parse(string.Empty));

        IReadOnlyList<MarkdownBlock> blocks = MarkdownDocumentParser.Parse("```python\nprint('hi')");
        var code = Assert.Single(blocks) as MarkdownCodeBlock;
        Assert.NotNull(code);
        Assert.Equal("python", code!.Language);
        Assert.Equal("print('hi')", code.Code);
    }

    [Fact]
    public async Task AntigravityService_StreamsRedactedProgress_AndTransitionsIsRunning()
    {
        using var temp = new TempSandbox();
        const string activeSecret = "SUPER-SECRET-API-KEY-26B";
        const string groqSecret = "gsk_1234567890abcdefghijklmnop";

        var updates = new ConcurrentQueue<AntigravityProgressUpdate>();
        var runner = new StreamingStubRunner(spec =>
        {
            spec.OnOutput?.Invoke(new AntigravityProcessOutputChunk(false, $"Step 1 ok {activeSecret}\n"));
            spec.OnOutput?.Invoke(new AntigravityProcessOutputChunk(false, $"Step 2 token {groqSecret}\n"));
            return new AntigravityProcessRunResult(0, $"Step 1 ok {activeSecret}\nStep 2 token {groqSecret}\n", string.Empty, false, false, 25);
        });

        AntigravityCliService service = temp.CreateService(runner, activeApiKey: activeSecret);
        service.ProgressChanged += (_, u) => updates.Enqueue(u);

        AntigravityCliResult result = await service.RunTaskAsync(
            new AntigravityCliRequest("Spiega il file", temp.ProjectDir, Mode: AntigravityTaskMode.Ask));

        Assert.True(result.IsSuccess);
        AntigravityProgressUpdate[] list = updates.ToArray();
        Assert.Contains(list, u => u.Phase == "starting" && u.IsRunning && u.Mode == "plan");
        Assert.Contains(list, u => u.Phase == "output" && u.IsRunning && !string.IsNullOrEmpty(u.OutputChunk));
        Assert.Contains(list, u => u.Phase == "completed" && !u.IsRunning);

        foreach (AntigravityProgressUpdate u in list)
        {
            if (u.OutputChunk is not null)
            {
                Assert.DoesNotContain(activeSecret, u.OutputChunk, StringComparison.Ordinal);
                Assert.DoesNotContain(groqSecret, u.OutputChunk, StringComparison.Ordinal);
                Assert.Contains(SecretRedactor.Placeholder, u.OutputChunk, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public async Task AntigravityService_CancelActiveRun_KillsRealProcess_AsCancelledByUser()
    {
        using var temp = new TempSandbox();
        string pingExe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "ping.exe");
        var guard = new AntigravityWorkspaceGuard(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ping.exe" });
        var runner = new ProcessTreeAntigravityRunner();

        AntigravityCliService service = temp.CreateService(runner, guard: guard, executablePath: pingExe);
        service.SaveSettings(new AntigravityCliSettings(
            Enabled: true,
            ExecutablePath: pingExe,
            AllowedWorkspaces: [temp.ProjectDir],
            DefaultTimeoutSeconds: 30));

        // Use ProcessTreeAntigravityRunner directly for a long ping cancelled mid-flight,
        // and verify AntigravityCliService maps user cancellation to CancelledByUser (not KillSwitch).
        using var cancelCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
        AntigravityProcessRunResult raw = await runner.RunAsync(
            new AntigravityProcessSpec(pingExe, temp.ProjectDir, ["-n", "20", "127.0.0.1"], TimeSpan.FromSeconds(30)),
            cancelCts.Token);

        Assert.True(raw.Cancelled);
        Assert.False(raw.TimedOut);
        Assert.Null(raw.ExitCode);
        Assert.True(raw.DurationMs < 6000, $"Expected fast user cancel termination, got {raw.DurationMs} ms.");

        // Now verify service CancelActiveRun() marks outcome CancelledByUser (not CancelledByKillSwitch).
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var waitRunner = new AsyncStubRunner(async (_, ct) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), ct);
                return new AntigravityProcessRunResult(0, "done", string.Empty, false, false, 15000);
            }
            catch (OperationCanceledException)
            {
                return new AntigravityProcessRunResult(null, string.Empty, string.Empty, false, true, 120);
            }
        });

        AntigravityCliService svc = temp.CreateService(waitRunner);
        Task<AntigravityCliResult> runTask = svc.RunTaskAsync(
            new AntigravityCliRequest("Analizza", temp.ProjectDir, Mode: AntigravityTaskMode.Ask));

        await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(svc.HasActiveRun);
        Assert.True(svc.CancelActiveRun());

        AntigravityCliResult res = await runTask;
        Assert.False(res.IsSuccess);
        Assert.Equal(AntigravityCliOutcome.CancelledByUser, res.Outcome);
        Assert.False(svc.HasActiveRun);
        Assert.Equal("CancelledByUser", svc.GetRecentAuditEntries()[0].Outcome);
    }

    [Fact]
    public async Task RunAntigravityCliTool_UsesDedicatedChatWorkspace_AndPlanModeByDefault()
    {
        using var temp = new TempSandbox();
        string chatWs = AntigravityCliService.EnsureDefaultChatWorkspace(Path.Combine(temp.Root, "agy-chat-ws"));

        AntigravityProcessSpec? lastSpec = null;
        var runner = new StreamingStubRunner(spec =>
        {
            lastSpec = spec;
            return new AntigravityProcessRunResult(0, "ok", string.Empty, false, false, 10);
        });

        AntigravityCliService service = temp.CreateService(runner);
        AntigravityCliSettings saved = service.SaveSettings(new AntigravityCliSettings(
            Enabled: true,
            ExecutablePath: temp.FakeExe,
            AllowedWorkspaces: [temp.ProjectDir],
            DefaultTimeoutSeconds: 60,
            ChatDefaultWorkspace: chatWs));

        Assert.Equal(chatWs, saved.ChatDefaultWorkspace);
        Assert.Contains(chatWs, saved.EffectiveAllowedWorkspaces, StringComparer.OrdinalIgnoreCase);

        var tool = new RunAntigravityCliTool(service);

        // 1) Omitting workspace and mode -> dedicated chat workspace + plan mode (ask)
        using (JsonDocument doc = JsonDocument.Parse("""{"prompt": "Cos'è un record in C#?"}"""))
        {
            ToolExecutionResult exec = await tool.ExecuteAsync(doc.RootElement);
            Assert.True(exec.IsSuccess);
            Assert.NotNull(lastSpec);
            Assert.Equal(chatWs, lastSpec!.WorkingDirectory);
            Assert.Contains("plan", lastSpec.Arguments);
            Assert.DoesNotContain("accept-edits", lastSpec.Arguments);
        }

        // 2) Explicit mode='code' + explicit project workspace -> accept-edits + project workspace
        string codeArgs = JsonSerializer.Serialize(new
        {
            prompt = "Aggiungi un metodo helper",
            workspace = temp.ProjectDir,
            mode = "code"
        });
        using (JsonDocument doc = JsonDocument.Parse(codeArgs))
        {
            ToolExecutionResult exec = await tool.ExecuteAsync(doc.RootElement);
            Assert.True(exec.IsSuccess);
            Assert.Equal(temp.ProjectDir, lastSpec!.WorkingDirectory);
            Assert.Contains("accept-edits", lastSpec.Arguments);
        }
    }

    [Fact]
    public void WpfViews_ExposeMarkdownRenderer_LiveAgyProgress_CancelButtons_AndChatWorkspace()
    {
        string repoRoot = FindRepoRoot();
        string viewsDir = Path.Combine(repoRoot, "src", "Grail.App", "Views");

        string chatXaml = File.ReadAllText(Path.Combine(viewsDir, "ChatSectionView.xaml"));
        Assert.Contains("controls:MarkdownMessageView", chatXaml, StringComparison.Ordinal);
        Assert.Contains("AgyProgressBanner", chatXaml, StringComparison.Ordinal);
        Assert.Contains("CancelAgyButton", chatXaml, StringComparison.Ordinal);

        string agyXaml = File.ReadAllText(Path.Combine(viewsDir, "AgySectionView.xaml"));
        Assert.Contains("CancelAgyTaskButton", agyXaml, StringComparison.Ordinal);
        Assert.Contains("AgyChatWorkspaceTextBox", agyXaml, StringComparison.Ordinal);
        Assert.Contains("plan", agyXaml, StringComparison.Ordinal);
        Assert.Contains("accept-edits", agyXaml, StringComparison.Ordinal);

        string guidedXaml = File.ReadAllText(Path.Combine(viewsDir, "GuidedSettingsSectionView.xaml"));
        Assert.Contains("AgyChatWorkspaceBox", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("CreateDefaultChatWorkspace_Click", guidedXaml, StringComparison.Ordinal);
    }

    private static IEnumerable<string> ExtractTextRuns(MarkdownBlock block)
    {
        switch (block)
        {
            case MarkdownHeadingBlock h:
                foreach (string s in ExtractInlineTexts(h.Inlines)) yield return s;
                break;
            case MarkdownParagraphBlock p:
                foreach (string s in ExtractInlineTexts(p.Inlines)) yield return s;
                break;
            case MarkdownListBlock l:
                foreach (IReadOnlyList<MarkdownInline> item in l.Items)
                    foreach (string s in ExtractInlineTexts(item)) yield return s;
                break;
            case MarkdownTableBlock t:
                foreach (IReadOnlyList<MarkdownInline> header in t.Headers)
                    foreach (string s in ExtractInlineTexts(header)) yield return s;
                foreach (IReadOnlyList<IReadOnlyList<MarkdownInline>> row in t.Rows)
                    foreach (IReadOnlyList<MarkdownInline> cell in row)
                        foreach (string s in ExtractInlineTexts(cell)) yield return s;
                break;
        }
    }

    private static IEnumerable<string> ExtractInlineTexts(IReadOnlyList<MarkdownInline> inlines)
    {
        foreach (MarkdownInline inline in inlines)
        {
            if (inline is MarkdownTextInline t)
            {
                yield return t.Text;
            }
        }
    }

    private sealed class StreamingStubRunner(Func<AntigravityProcessSpec, AntigravityProcessRunResult> handler) : IAntigravityProcessRunner
    {
        public Task<AntigravityProcessRunResult> RunAsync(AntigravityProcessSpec spec, CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(spec));
    }

    private sealed class AsyncStubRunner(Func<AntigravityProcessSpec, CancellationToken, Task<AntigravityProcessRunResult>> handler) : IAntigravityProcessRunner
    {
        public Task<AntigravityProcessRunResult> RunAsync(AntigravityProcessSpec spec, CancellationToken cancellationToken = default) =>
            handler(spec, cancellationToken);
    }

    private sealed class AlwaysApproveHandler : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(true);
    }

    private sealed class TempSandbox : IDisposable
    {
        public string Root { get; }
        public string ProjectDir { get; }
        public string FakeExe { get; }
        public string ConfigPath { get; }
        public string DbPath { get; }

        public TempSandbox()
        {
            Root = Path.Combine(Path.GetTempPath(), "grail-26b-" + Guid.NewGuid().ToString("N"));
            ProjectDir = Path.Combine(Root, "BigProject");
            Directory.CreateDirectory(ProjectDir);
            FakeExe = Path.Combine(Root, "agy.exe");
            File.WriteAllText(FakeExe, "stub");
            ConfigPath = Path.Combine(Root, "agy_config.json");
            DbPath = Path.Combine(Root, "audit.db");
        }

        public AntigravityCliService CreateService(
            IAntigravityProcessRunner runner,
            AntigravityWorkspaceGuard? guard = null,
            string? executablePath = null,
            string? activeApiKey = null)
        {
            var configStore = new AntigravityCliConfigStore(ConfigPath);
            configStore.SaveSettings(new AntigravityCliSettings(
                Enabled: true,
                ExecutablePath: executablePath ?? FakeExe,
                AllowedWorkspaces: [ProjectDir],
                DefaultTimeoutSeconds: 30));
            var policy = new PolicyEngine(new KillSwitch(), new AlwaysApproveHandler());
            var store = new SqliteChatStore(DbPath);
            return new AntigravityCliService(configStore, runner, policy, store, guard: guard, activeApiKeyProvider: () => activeApiKey);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root))
                {
                    Directory.Delete(Root, recursive: true);
                }
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }
}
