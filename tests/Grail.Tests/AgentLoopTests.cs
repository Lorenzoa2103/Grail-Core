using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Grail.Core.Agent;
using Grail.Core.Brain;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.Gemini;
using Grail.Core.Groq;
using Grail.Core.Memory;
using Grail.Core.Policy;
using Grail.Core.Settings;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools.Security;
using Grail.Tools.Settings;

namespace Grail.Tests;

public sealed class AgentLoopTests
{
    [Fact]
    public async Task AgentLoop_MultiStep_ExecutesSequentially_RecoversFromError_AndSavesEpisodicMemoryWithoutSecrets()
    {
        int callNum = 0;
        using var geminiHttp = new HttpClient(new StubHandler((_, _) =>
        {
            callNum++;
            return Task.FromResult(callNum switch
            {
                1 => GeminiToolCall("int-1", "c1", "get_system_status", "{}"),
                2 => GeminiToolCall("int-2", "c2", "flaky_tool", """{"query":"test"}"""),
                3 => GeminiToolCall("int-3", "c3", "list_processes", "{}"),
                _ => GeminiOk("int-4", "Fatto: controllato stato, gestito errore e verificati processi.")
            });
        }));

        int flakyAttempts = 0;
        var registry = new ToolRegistry([
            new FakeTool("get_system_status", "Stato sistema.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, """{"cpu":12}""")),
            new FakeTool("flaky_tool", "Strumento che fallisce.", ToolRiskLevel.ReadOnly, () =>
            {
                flakyAttempts++;
                return new ToolExecutionResult(false, string.Empty, "errore temporaneo con AIzaSyABCDEFGHIJKLMNOPQRSTUV123456");
            }),
            new FakeTool("list_processes", "Lista processi.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, """{"count":42}"""))
        ]);

        var events = new List<AgentRunSnapshot>();
        using var env = new TestEnv(geminiHttp, registry);
        env.Chat.AgentProgressChanged += (_, snap) => events.Add(snap);

        ChatConversation conv = env.Chat.EnsureActiveConversation();
        ChatTurnResult turn = await env.Chat.SendMessageAsync(conv.Id, "Controlla il PC e verifica i processi.");

        Assert.True(turn.ApiResult.IsSuccess);
        Assert.NotNull(turn.AgentRun);
        Assert.Equal(AgentRunStatus.Completed, turn.AgentRun!.Status);
        Assert.Equal(3, turn.AgentRun.StepCount);
        Assert.Equal(AgentDefaults.DefaultMaxSteps, turn.AgentRun.MaxSteps);
        Assert.Equal(1, flakyAttempts);
        Assert.Equal(AgentStepStatus.Succeeded, turn.AgentRun.Steps[0].Status);
        Assert.Equal(AgentStepStatus.Failed, turn.AgentRun.Steps[1].Status);
        Assert.Equal(AgentStepStatus.Succeeded, turn.AgentRun.Steps[2].Status);
        Assert.NotNull(turn.AgentRun.Summary);
        Assert.Equal(2, turn.AgentRun.Summary!.DoneItems.Count);
        Assert.Single(turn.AgentRun.Summary.NotDoneItems);
        Assert.True(events.Count >= 4);

        // Episodic memory (Task 32) recorded outcome and recovery lesson, with zero secrets or raw file contents.
        EpisodicSummary? episode = env.Memory.GetEpisodicSummary(conv.Id);
        Assert.NotNull(episode);
        Assert.Contains("Completed", episode!.SummaryText, StringComparison.Ordinal);
        Assert.Contains("get_system_status", episode.SummaryText, StringComparison.Ordinal);
        Assert.Contains("flaky_tool", episode.SummaryText, StringComparison.Ordinal);
        Assert.Contains("Recuperato errore", episode.SummaryText, StringComparison.Ordinal);
        Assert.DoesNotContain("AIzaSy", episode.SummaryText, StringComparison.Ordinal);

        // Metadata-only audit recorded.
        IReadOnlyList<AgentAuditEntry> audits = env.Store.GetRecentAgentAuditEntries(10);
        Assert.Contains(audits, a => a.EventType == "run_finished" && a.Status == "Completed" && a.StepCount == 3);
    }

    [Fact]
    public async Task AgentLoop_RespectsConfigurableMaxStepsCap()
    {
        int calls = 0;
        using var geminiHttp = new HttpClient(new StubHandler((_, _) =>
        {
            calls++;
            return Task.FromResult(GeminiToolCall($"int-{calls}", $"c{calls}", "get_system_status", "{}"));
        }));

        var registry = new ToolRegistry([
            new FakeTool("get_system_status", "Stato.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, """{"ok":true}"""))
        ]);

        using var env = new TestEnv(geminiHttp, registry);
        Assert.Equal(12, AgentSettings.Default.MaxSteps);

        ChatConversation conv = env.Chat.EnsureActiveConversation();
        ChatTurnResult turn = await env.Chat.SendMessageAsync(conv.Id, "Continua a controllare", new ChatSendOptions(MaxStepsOverride: 2));

        Assert.False(turn.ApiResult.IsSuccess);
        Assert.NotNull(turn.AgentRun);
        Assert.Equal(AgentRunStatus.MaxStepsReached, turn.AgentRun!.Status);
        Assert.Equal(2, turn.AgentRun.StepCount);
        Assert.Equal(2, turn.AgentRun.MaxSteps);
    }

    [Fact]
    public async Task AgentLoop_RespectsTotalTimeout_AndReportsTimedOutStatus()
    {
        using var geminiHttp = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(GeminiToolCall("int-1", "c1", "slow_tool", "{}"))));

        var registry = new ToolRegistry([
            new AsyncFakeTool("slow_tool", "Lento.", ToolRiskLevel.ReadOnly, async (_, ct) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return new ToolExecutionResult(true, "{}");
            })
        ]);

        using var env = new TestEnv(geminiHttp, registry);
        ChatConversation conv = env.Chat.EnsureActiveConversation();

        ChatTurnResult turn = await env.Chat.SendMessageAsync(
            conv.Id,
            "Esegui lento",
            new ChatSendOptions(TotalTimeoutOverride: TimeSpan.FromMilliseconds(120)));

        Assert.False(turn.ApiResult.IsSuccess);
        Assert.NotNull(turn.AgentRun);
        Assert.Equal(AgentRunStatus.TimedOut, turn.AgentRun!.Status);
        Assert.Contains("Tempo massimo", turn.ApiResult.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PlanMode_BlocksWriteToolsInReadOnly_ThenSupportsApproveModifyAndCancel()
    {
        int callNum = 0;
        var capturedBodies = new List<string>();
        using var geminiHttp = new HttpClient(new StubHandler((req, _) =>
        {
            capturedBodies.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            callNum++;
            return Task.FromResult(callNum switch
            {
                // Plan phase 1: model tries to call write tool (must be blocked!), then outputs plan.
                1 => GeminiToolCall("int-1", "c1", "write_action", """{"action":"apply"}"""),
                2 => GeminiOk("int-2", "Piano: 1) esegui write_action."),
                // Modify phase: returns revised plan.
                3 => GeminiOk("int-3", "Piano v2: 1) controlla prima, 2) esegui write_action."),
                // Approve phase: write tool executes with no confirmation.
                4 => GeminiToolCall("int-4", "c4", "write_action", """{"action":"apply"}"""),
                _ => GeminiOk("int-5", "Piano v2 eseguito con successo.")
            });
        }));

        int writeExecuted = 0;
        int confirmCount = 0;
        var registry = new ToolRegistry([
            new FakeTool("get_system_status", "Stato.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("write_action", "Scrive.", ToolRiskLevel.ReversibleWrite, () =>
            {
                writeExecuted++;
                return new ToolExecutionResult(true, """{"done":true}""");
            })
        ]);

        var confirm = new StubConfirmation(_ => { confirmCount++; return true; });
        using var env = new TestEnv(geminiHttp, registry, confirmationHandler: confirm);
        ChatConversation conv = env.Chat.EnsureActiveConversation();

        // 1) Start in manual Plan mode.
        env.Chat.IsManualPlanMode = true;
        ChatTurnResult planTurn = await env.Chat.SendMessageAsync(conv.Id, "Applica una modifica");

        Assert.True(planTurn.ApiResult.IsSuccess);
        Assert.Equal(0, writeExecuted);
        Assert.Equal(0, confirmCount); // Never even prompted PolicyEngine during Plan mode!
        Assert.DoesNotContain("\"write_action\"", capturedBodies[0], StringComparison.Ordinal); // Not exposed in tool schema
        Assert.NotNull(planTurn.AgentRun?.PendingPlan);
        Assert.Equal(AgentRunStatus.AwaitingPlanApproval, planTurn.AgentRun!.Status);
        Assert.Equal(AgentStepStatus.BlockedPlanMode, planTurn.AgentRun.Steps[0].Status);

        // 2) Modify plan -> still read-only, new pending plan.
        string plan1Id = planTurn.AgentRun.PendingPlan!.PlanId;
        ChatTurnResult modTurn = await env.Chat.ModifyPendingPlanAsync(conv.Id, "Aggiungi un controllo prima", plan1Id);
        Assert.Equal(AgentRunStatus.AwaitingPlanApproval, modTurn.AgentRun!.Status);
        Assert.Contains("Piano v2", modTurn.AgentRun.PendingPlan!.PlanText, StringComparison.Ordinal);
        Assert.Equal(0, writeExecuted);

        // 3) Approve plan -> executes write_action, no confirmation prompt!
        ChatTurnResult execTurn = await env.Chat.ApprovePendingPlanAsync(conv.Id, modTurn.AgentRun.PendingPlan.PlanId);
        Assert.True(execTurn.ApiResult.IsSuccess);
        Assert.Equal(0, confirmCount);
        Assert.Equal(1, writeExecuted);
        Assert.Null(env.Chat.GetPendingPlan(conv.Id));

        // 4) Cancel pending plan.
        callNum = 1; // Next call returns "Piano: 1) ..."
        ChatTurnResult planToCancel = await env.Chat.SendMessageAsync(conv.Id, "Altra modifica");
        Assert.NotNull(env.Chat.GetPendingPlan(conv.Id));
        Assert.True(env.Chat.CancelPendingPlan(conv.Id));
        Assert.Null(env.Chat.GetPendingPlan(conv.Id));
    }

    [Fact]
    public void PlanMode_AutoDetectsComplexOrRiskyRequests_AndAllowsSimpleReads()
    {
        ChatIntentClassification simple = ChatIntentRouter.Classify("Mostrami CPU e RAM");
        Assert.False(AgentPlanDetector.RequiresPlanMode("Mostrami CPU e RAM", simple, manualPlanMode: false, autoPlanForComplex: true, out _));

        ChatIntentClassification risky = ChatIntentRouter.Classify("Elimina il file e termina il processo 1234");
        Assert.True(AgentPlanDetector.RequiresPlanMode("Elimina il file e termina il processo 1234", risky, manualPlanMode: false, autoPlanForComplex: true, out _));

        ChatIntentClassification explicitPlan = ChatIntentRouter.Classify("Fai un piano per controllare i processi");
        Assert.True(AgentPlanDetector.RequiresPlanMode("Fai un piano per controllare i processi", explicitPlan, manualPlanMode: false, autoPlanForComplex: false, out _));

        const string directBrowserPrompt =
            "Usa Playwright MCP. Prima apri in Chrome questa pagina: https://www.roboform.com/filling-test-all-fields " +
            "Poi usa lo strumento browser_fill_fields per impostare un solo campo non testuale, scegliendo una casella di spunta " +
            "oppure un menu a tendina che riesci a identificare con certezza dallo snapshot fresco della pagina. " +
            "Non usare l’automazione Windows click_at/type_text e non premere pulsanti di invio.";
        ChatIntentClassification directBrowser = ChatIntentRouter.Classify(directBrowserPrompt);
        Assert.False(AgentPlanDetector.RequiresPlanMode(
            directBrowserPrompt, directBrowser, manualPlanMode: false, autoPlanForComplex: true, out _));
        Assert.True(AgentPlanDetector.RequiresPlanMode(
            directBrowserPrompt, directBrowser, manualPlanMode: true, autoPlanForComplex: true, out _));

        const string destructiveBrowserPrompt =
            "Usa Playwright MCP e browser_click per eliminare l'account sul sito, poi chiudi la scheda.";
        ChatIntentClassification destructiveBrowser = ChatIntentRouter.Classify(destructiveBrowserPrompt);
        Assert.True(AgentPlanDetector.RequiresPlanMode(
            destructiveBrowserPrompt, destructiveBrowser, manualPlanMode: false, autoPlanForComplex: true, out _));
    }

    [Fact]
    public async Task ProgressiveToolDiscovery_ExposesCorePlusDiscoverTool_UnlocksCategoryOnNextRound()
    {
        var capturedRequests = new List<string>();
        int callNum = 0;
        using var geminiHttp = new HttpClient(new StubHandler((req, _) =>
        {
            capturedRequests.Add(req.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            callNum++;
            return Task.FromResult(callNum switch
            {
                1 => GeminiToolCall("int-1", "c1", AgentDefaults.DiscoverToolsName, """{"category":"settings"}"""),
                2 => GeminiToolCall("int-2", "c2", "list_windows_settings", "{}"),
                _ => GeminiOk("int-3", "Impostazioni lette dopo scoperta.")
            });
        }));

        // Build a 10-tool registry (> default threshold 8).
        var registry = new ToolRegistry([
            new FakeTool("get_system_status", "Stato.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("list_processes", "Processi.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("list_services", "Servizi.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("list_directory", "Dir.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("search_files", "Cerca.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("get_file_info", "Info.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("list_windows_settings", "Lista impostazioni.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, """{"settings":[]}""")),
            new FakeTool("capture_system_snapshot", "Snapshot.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("ui_list_windows", "Finestre.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}")),
            new FakeTool("list_installed_apps", "App.", ToolRiskLevel.ReadOnly, () => new ToolExecutionResult(true, "{}"))
        ]);

        using var env = new TestEnv(geminiHttp, registry);
        ChatConversation conv = env.Chat.EnsureActiveConversation();

        // Neutral prompt that does not mention "settings" so settings tool is NOT initially included.
        ChatTurnResult turn = await env.Chat.SendMessageAsync(conv.Id, "Aiutami a controllare qualcosa sul PC.");

        Assert.True(turn.ApiResult.IsSuccess);
        Assert.Equal(3, capturedRequests.Count);
        // Round 1: core + discover_tools, NOT list_windows_settings or ui_list_windows.
        Assert.Contains("\"discover_tools\"", capturedRequests[0], StringComparison.Ordinal);
        Assert.DoesNotContain("\"list_windows_settings\"", capturedRequests[0], StringComparison.Ordinal);
        Assert.DoesNotContain("\"ui_list_windows\"", capturedRequests[0], StringComparison.Ordinal);
        // Round 2: after discover_tools(category="settings"), list_windows_settings IS unlocked!
        Assert.Contains("\"list_windows_settings\"", capturedRequests[1], StringComparison.Ordinal);
        Assert.DoesNotContain("\"ui_list_windows\"", capturedRequests[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AgentUndoService_SnapshotsFilesBeforeWrite_RestoresOnlyTargetRun_DetectsConflicts_AndKeepsJournalMetadataOnly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "grail-undo-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var ks = new KillSwitch();
            var undo = new AgentUndoService(ks, undoDirectory: Path.Combine(tempDir, "undo-store"));

            string fileA = Path.Combine(tempDir, "a.txt");
            string fileB = Path.Combine(tempDir, "b.txt");
            string fileNew = Path.Combine(tempDir, "created.txt");
            const string secretContent = "CONTENUTO_SEGRETO_NON_IN_JOURNAL_sk-1234567890abcdefghij";
            File.WriteAllText(fileA, "originale A");
            File.WriteAllText(fileB, secretContent);

            // Run 1 modifies fileA.
            string eA = undo.CaptureFileBeforeWrite("run-1", "write_file", fileA)!;
            File.WriteAllText(fileA, "modificato A");
            undo.RecordFileAfterWrite("run-1", eA, fileA);

            // Run 2 modifies fileB and creates fileNew.
            string eB = undo.CaptureFileBeforeWrite("run-2", "write_file", fileB)!;
            File.WriteAllText(fileB, "modificato B");
            undo.RecordFileAfterWrite("run-2", eB, fileB);

            string eNew = undo.CaptureFileBeforeWrite("run-2", "write_file", fileNew)!;
            File.WriteAllText(fileNew, "nuovo");
            undo.RecordFileAfterWrite("run-2", eNew, fileNew);

            // Verify journal.json is strictly metadata-only (no file content, no raw full path, no secret).
            string journalJson = File.ReadAllText(undo.JournalPath);
            Assert.DoesNotContain(secretContent, journalJson, StringComparison.Ordinal);
            Assert.DoesNotContain("originale A", journalJson, StringComparison.Ordinal);
            Assert.DoesNotContain(tempDir, journalJson, StringComparison.OrdinalIgnoreCase);

            // Undo Run 2: restores fileB and deletes fileNew, leaving Run 1's fileA untouched!
            AgentUndoResult res2 = await undo.UndoLatestRunAsync();
            Assert.True(res2.IsSuccess);
            Assert.Equal("run-2", res2.RunId);
            Assert.Equal(2, res2.RestoredCount);
            Assert.Equal(secretContent, File.ReadAllText(fileB));
            Assert.False(File.Exists(fileNew));
            Assert.Equal("modificato A", File.ReadAllText(fileA));

            // External edit on fileA causes conflict refusal.
            File.WriteAllText(fileA, "edit esterno");
            AgentUndoResult res1 = await undo.UndoRunAsync("run-1");
            Assert.False(res1.IsSuccess);
            Assert.Equal(1, res1.ConflictCount);
            Assert.Equal("edit esterno", File.ReadAllText(fileA));
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AgentLoop_UserCancelStopsInFlightRunDistinctFromKillSwitch_AndUndoBlocksOnKillSwitch()
    {
        var toolStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var geminiHttp = new HttpClient(new StubHandler((_, _) =>
            Task.FromResult(GeminiToolCall("int-1", "c1", "blocking_tool", "{}"))));

        var registry = new ToolRegistry([
            new AsyncFakeTool("blocking_tool", "Blocca.", ToolRiskLevel.ReadOnly, async (_, ct) =>
            {
                toolStarted.TrySetResult();
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return new ToolExecutionResult(true, "{}");
            })
        ]);

        using var env = new TestEnv(geminiHttp, registry);
        ChatConversation conv = env.Chat.EnsureActiveConversation();

        Task<ChatTurnResult> runningTask = env.Chat.SendMessageAsync(conv.Id, "Avvia blocco");
        await toolStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(env.Chat.HasActiveRun);

        // User cancel (NOT kill switch).
        Assert.True(env.Chat.CancelActiveRun());
        ChatTurnResult cancelledTurn = await runningTask;
        Assert.Equal(AgentRunStatus.CancelledByUser, cancelledTurn.AgentRun!.Status);
        Assert.False(env.Chat.KillSwitch.IsEngaged);

        // Now test kill switch in-flight.
        toolStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<ChatTurnResult> ksTask = env.Chat.SendMessageAsync(conv.Id, "Avvia blocco 2");
        await toolStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        env.Chat.EngageKillSwitch();
        ChatTurnResult ksTurn = await ksTask;
        Assert.Equal(AgentRunStatus.BlockedKillSwitch, ksTurn.AgentRun!.Status);

        // Undo is blocked while kill switch is engaged.
        AgentUndoResult undoBlocked = await env.Undo.UndoRunAsync("any");
        Assert.False(undoBlocked.IsSuccess);
        Assert.Contains("Stop emergenza", undoBlocked.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AgentLoop_WindowsSettingAndFileModifyingTool_AutomaticallyRecordAndUndo()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "grail-filemod-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            string targetFile = Path.Combine(tempDir, "note.txt");
            File.WriteAllText(targetFile, "v1");

            int callNum = 0;
            using var geminiHttp = new HttpClient(new StubHandler((_, _) =>
            {
                callNum++;
                return Task.FromResult(callNum switch
                {
                    1 => GeminiToolCall("int-1", "c1", "write_note", JsonSerializer.Serialize(new { file_path = targetFile, text = "v2" })),
                    2 => GeminiToolCall("int-2", "c2", "set_windows_setting", """{"setting":"apps_theme","value":"light"}"""),
                    _ => GeminiOk("int-3", "Modifiche completate.")
                });
            }));

            var regBackend = new FakeHkcuBackend();
            regBackend.Write(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 0);

            using var env = new TestEnv(geminiHttp, registry: null, confirmationHandler: new StubConfirmation(_ => true), hkcuBackend: regBackend, extraTools:
            [
                new FakeFileWriteTool()
            ]);

            ChatConversation conv = env.Chat.EnsureActiveConversation();
            ChatTurnResult turn = await env.Chat.SendMessageAsync(conv.Id, "Aggiorna nota e tema");

            Assert.True(turn.ApiResult.IsSuccess);
            Assert.True(turn.AgentRun!.CanUndo);
            Assert.Equal("v2", File.ReadAllText(targetFile));

            AgentUndoResult undoRes = await env.Chat.UndoLatestAgentActionAsync();
            Assert.True(undoRes.IsSuccess);
            Assert.Equal(2, undoRes.RestoredCount);
            Assert.Equal("v1", File.ReadAllText(targetFile));
            Assert.Equal(0, regBackend.Read(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme").Value);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void AgentConfigStore_ClampsAndPersists_AndXamlContractsContainTimelineWithoutJargon()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "grail-agcfg-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new AgentConfigStore(Path.Combine(tempDir, "agent_config.json"));
            AgentSettings saved = store.Save(new AgentSettings(MaxSteps: 999, TotalTimeoutSeconds: 1, AutoPlanForComplex: false));
            Assert.Equal(AgentDefaults.MaxMaxSteps, saved.MaxSteps);
            Assert.Equal(AgentDefaults.MinTotalTimeoutSeconds, saved.TotalTimeoutSeconds);
            Assert.False(saved.AutoPlanForComplex);

            AgentSettings reloaded = store.Load();
            Assert.Equal(saved, reloaded);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }

        // XAML contract checks.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Grail.slnx")))
        {
            dir = dir.Parent;
        }
        Assert.NotNull(dir);

        string timelineXaml = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Grail.App", "Controls", "AgentTimelineControl.xaml"));
        string chatXaml = File.ReadAllText(Path.Combine(dir.FullName, "src", "Grail.App", "Views", "ChatSectionView.xaml"));
        string widgetXaml = File.ReadAllText(Path.Combine(dir.FullName, "src", "Grail.App", "Views", "FloatingWidgetWindow.xaml"));
        string settingsXaml = File.ReadAllText(Path.Combine(dir.FullName, "src", "Grail.App", "Views", "GuidedSettingsSectionView.xaml"));

        var forbiddenJargon = new Regex(@"\b(DPAPI|opt-in|envelope|fail-closed|HKCU|PBKDF2|AES-256-GCM)\b", RegexOptions.IgnoreCase);
        Assert.DoesNotMatch(forbiddenJargon, timelineXaml);
        Assert.DoesNotMatch(forbiddenJargon, widgetXaml);
        Assert.Contains("AgentTimelineControl", chatXaml, StringComparison.Ordinal);
        Assert.Contains("PlanModeCheckBox", chatXaml, StringComparison.Ordinal);
        Assert.Contains("AgentTimelineControl", widgetXaml, StringComparison.Ordinal);
        Assert.Contains("IsCompact=\"True\"", widgetXaml, StringComparison.Ordinal);
        Assert.Contains("AgentMaxStepsBox", settingsXaml, StringComparison.Ordinal);
    }

    // --- Helpers ---

    private sealed class TestEnv : IDisposable
    {
        private readonly string _dir;
        public SqliteChatStore Store { get; }
        public MemoryService Memory { get; }
        public AgentUndoService Undo { get; }
        public ChatService Chat { get; }

        public TestEnv(
            HttpClient geminiHttp,
            ToolRegistry? registry,
            IActionConfirmationHandler? confirmationHandler = null,
            IHkcuDwordBackend? hkcuBackend = null,
            IEnumerable<IAgentTool>? extraTools = null)
        {
            _dir = Path.Combine(Path.GetTempPath(), "grail-agent-env-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(_dir);

            var keyStore = new GeminiApiKeyStore(new DpapiByteProtector(), dpapiFilePath: Path.Combine(_dir, "g.dpapi"));
            keyStore.SaveToDpapi("AIzaSyTESTKEY0000000000000000000000");

            Store = new SqliteChatStore(Path.Combine(_dir, "chat.db"));
            var ks = new KillSwitch();
            var policy = new PolicyEngine(ks, confirmationHandler);
            ReversibleSettingsService? settingsSvc = hkcuBackend is not null
                ? new ReversibleSettingsService(hkcuBackend, policy, Store)
                : null;

            ToolRegistry effectiveRegistry;
            if (registry is not null)
            {
                effectiveRegistry = registry;
            }
            else
            {
                var tools = new List<IAgentTool>();
                if (extraTools is not null) tools.AddRange(extraTools);
                if (settingsSvc is not null)
                {
                    tools.Add(new ListWindowsSettingsTool(settingsSvc));
                    tools.Add(new SetWindowsSettingTool(settingsSvc));
                    tools.Add(new UndoWindowsSettingTool(settingsSvc));
                }
                effectiveRegistry = new ToolRegistry(tools);
            }

            Memory = new MemoryService(new MemoryStore(Path.Combine(_dir, "memory")), Store);
            Undo = new AgentUndoService(ks, settingsSvc, Path.Combine(_dir, "undo"), Store);
            Chat = new ChatService(
                keyStore,
                new GeminiClient(geminiHttp),
                Store,
                effectiveRegistry,
                policyEngine: policy,
                memoryService: Memory,
                undoService: Undo);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
        }
    }

    private static HttpResponseMessage GeminiOk(string id, string text)
    {
        string json = JsonSerializer.Serialize(new
        {
            id,
            outputs = new[] { new { type = "text", text } }
        });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static HttpResponseMessage GeminiToolCall(string id, string callId, string name, string argsJson)
    {
        using JsonDocument argsDoc = JsonDocument.Parse(argsJson);
        string json = JsonSerializer.Serialize(new
        {
            id,
            outputs = new object[]
            {
                new
                {
                    type = "function_call",
                    id = callId,
                    name,
                    arguments = argsDoc.RootElement
                }
            }
        });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            handler(request, cancellationToken);
    }

    private sealed class StubConfirmation(Func<ToolConfirmationRequest, bool> handler) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(handler(request));
    }

    private sealed class FakeTool(string name, string desc, ToolRiskLevel risk, Func<ToolExecutionResult> exec) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(name, desc, risk, Parse("""{"type":"object","properties":{}}"""));
        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) => Task.FromResult(exec());
        private static JsonElement Parse(string s) { using var d = JsonDocument.Parse(s); return d.RootElement.Clone(); }
    }

    private sealed class AsyncFakeTool(string name, string desc, ToolRiskLevel risk, Func<JsonElement, CancellationToken, Task<ToolExecutionResult>> exec) : IAgentTool
    {
        public ToolDefinition Definition { get; } = new(name, desc, risk, Parse("""{"type":"object","properties":{}}"""));
        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default) => exec(arguments, cancellationToken);
        private static JsonElement Parse(string s) { using var d = JsonDocument.Parse(s); return d.RootElement.Clone(); }
    }

    private sealed class FakeFileWriteTool : IAgentTool, IFileModifyingTool
    {
        public ToolDefinition Definition { get; } = new(
            "write_note",
            "Scrive un file di test.",
            ToolRiskLevel.ReversibleWrite,
            Parse("""{"type":"object","properties":{"file_path":{"type":"string"},"text":{"type":"string"}},"required":["file_path","text"]}"""));

        public string? GetTargetFilePath(JsonElement arguments) =>
            arguments.TryGetProperty("file_path", out JsonElement el) ? el.GetString() : null;

        public Task<ToolExecutionResult> ExecuteAsync(JsonElement arguments, CancellationToken cancellationToken = default)
        {
            string path = arguments.GetProperty("file_path").GetString()!;
            string text = arguments.GetProperty("text").GetString()!;
            File.WriteAllText(path, text);
            return Task.FromResult(new ToolExecutionResult(true, """{"ok":true}"""));
        }

        private static JsonElement Parse(string s) { using var d = JsonDocument.Parse(s); return d.RootElement.Clone(); }
    }

    private sealed class FakeHkcuBackend : IHkcuDwordBackend
    {
        private readonly Dictionary<(string, string), int> _values = new();
        public HkcuDwordValue Read(string subKey, string valueName) =>
            _values.TryGetValue((subKey, valueName), out int v)
                ? new HkcuDwordValue(RegistryDwordState.Dword, v)
                : new HkcuDwordValue(RegistryDwordState.Missing, 0);
        public void Write(string subKey, string valueName, int value) => _values[(subKey, valueName)] = value;
        public void Delete(string subKey, string valueName) => _values.Remove((subKey, valueName));
        public void NotifySettingChanged(string? broadcastArea) { }
    }
}
