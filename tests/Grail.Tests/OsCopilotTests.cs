using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Grail.Core.Agent;
using Grail.Core.Autonomy;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.FileNavigation;
using Grail.Core.Files;
using Grail.Core.Gemini;
using Grail.Core.OsCopilot;
using Grail.Core.Policy;
using Grail.Core.Security;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools;
using Grail.Tools.OsCopilot;

namespace Grail.Tests;

public sealed class OsCopilotTests
{
    [Fact]
    public async Task Media_ControlsAndNowPlaying_OfficialApi_NoConfirmation_RedactsAndAudits()
    {
        using var tmp = new TempDir();
        using var env = CreateEnv(tmp, withConfirmationHandler: false);

        // Include a secret inside the song title to verify redaction before returning to user or logs.
        const string fakeKey = "AIzaSyMediaTrackSecretKey1234567890ABCDEF";
        env.Media.CurrentStatus = new OsMediaStatus(
            HasActiveSession: true,
            PlaybackStatus: "Playing",
            Title: $"Bohemian Rhapsody {fakeKey}",
            Artist: "Queen",
            Album: "A Night at the Opera",
            SourceApp: "Spotify",
            VolumePercent: 55,
            IsMuted: false,
            OfficialApiUsed: "winrt_smtc+core_audio_com");

        // Natural voice command: "Hey Grail, passa alla prossima canzone"
        OsCopilotNaturalCommandResult nextRes = await env.Service.TryHandleNaturalCommandAsync(
            "conv-media",
            "Hey Grail, passa alla prossima canzone",
            "run-m1",
            triggerSource: "voice");
        Assert.True(nextRes.Matched);
        Assert.Equal(OsMediaAction.NextTrack, env.Media.ExecutedActions[^1].Action);
        Assert.DoesNotContain(fakeKey, nextRes.ReplyText, StringComparison.Ordinal);

        // Previous, pause, play, volume up/down/set, mute/unmute, now playing — all work WITHOUT confirmation handler!
        var commands = new (string Input, OsMediaAction ExpectedAction, int? ExpectedVol, int? ExpectedStep)[]
        {
            ("torna alla canzone precedente", OsMediaAction.PreviousTrack, null, null),
            ("metti in pausa la musica", OsMediaAction.Pause, null, null),
            ("riprendi la musica", OsMediaAction.Play, null, null),
            ("alza il volume di 15", OsMediaAction.VolumeUp, null, 15),
            ("abbassa il volume", OsMediaAction.VolumeDown, null, OsCopilotDefaults.DefaultVolumeStep),
            ("imposta il volume al 42%", OsMediaAction.SetVolume, 42, null),
            ("metti in muto", OsMediaAction.Mute, null, null),
            ("togli il muto", OsMediaAction.Unmute, null, null),
            ("cosa sta suonando?", OsMediaAction.GetStatus, null, null)
        };

        foreach ((string input, OsMediaAction expected, int? expectedVol, int? expectedStep) in commands)
        {
            OsCopilotNaturalCommandResult r = await env.Service.TryHandleNaturalCommandAsync("conv-media", input, "run-m", triggerSource: "voice");
            Assert.True(r.Matched, $"Non rilevato: {input}");
            Assert.DoesNotContain(fakeKey, r.ReplyText, StringComparison.Ordinal);

            if (expected != OsMediaAction.GetStatus)
            {
                (OsMediaAction act, int? vol, int step) = env.Media.ExecutedActions[^1];
                Assert.Equal(expected, act);
                if (expectedVol.HasValue) Assert.Equal(expectedVol.Value, vol);
                if (expectedStep.HasValue) Assert.Equal(expectedStep.Value, step);
            }
            else
            {
                Assert.Contains("Queen", r.ReplyText);
                Assert.Contains("Spotify", r.ReplyText);
                Assert.Contains("[REDACTED]", r.ReplyText);
            }
        }

        // Typed tools via ToolsCatalog + PolicyEngine require NO confirmation for media.
        ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry(
            fileNavigationService: env.FileNav,
            fileOperationsService: env.FileOps,
            osCopilotService: env.Service);

        Assert.True(registry.TryGetTool("os_media_control", out IAgentTool? mediaTool));
        using JsonDocument nextArgs = JsonDocument.Parse("""{"action":"next"}""");
        PolicyEvaluation eval = await env.Policy.EvaluateAsync("os_media_control", mediaTool, nextArgs.RootElement);
        Assert.True(eval.IsPermitted);
        Assert.Equal(PolicyDecision.Allowed, eval.Decision);

        ToolExecutionResult toolExec = await mediaTool!.ExecuteAsync(nextArgs.RootElement);
        Assert.True(toolExec.IsSuccess);
        Assert.Contains("winrt_smtc", toolExec.Output);

        // Audit metadata persisted with trigger_source = voice and no secrets.
        IReadOnlyList<OsCopilotAuditEntry> audits = env.Store.GetRecentOsCopilotAuditEntries(30);
        Assert.Contains(audits, a => a.Category == "media" && a.Operation == "NextTrack" && a.TriggerSource == "voice");
        Assert.All(audits, a => Assert.DoesNotContain(fakeKey, a.Summary, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AppsAndWindows_Allowlist_FocusSnapMaxMin_CloseUnsavedConfirmation_SelfAndSystemGuards()
    {
        using var tmp = new TempDir();
        using var env = CreateEnv(tmp, withConfirmationHandler: true);
        env.ApproveConfirmations = false; // Default deny to prove safe actions don't ask, risky ones DO ask!

        env.Windows.Windows.AddRange([
            new OsWindowSnapshot(101, 2001, "notepad", "appunti.txt - Blocco note", "Notepad", OsWindowState.Normal, false, false, null, 0, 0, 800, 600),
            new OsWindowSnapshot(102, 2002, "notepad", "*bozza.txt - Blocco note", "Notepad", OsWindowState.Normal, false, true, "Indicatore modifica nel titolo finestra", 10, 10, 800, 600),
            new OsWindowSnapshot(103, 2003, "chrome", "Documentazione - Google Chrome", "Chrome_WidgetWin_1", OsWindowState.Maximized, true, false, null, 0, 0, 1920, 1080),
            new OsWindowSnapshot(104, 2004, "customapp", "Tool Aziendale", "CustomClass", OsWindowState.Normal, false, false, null, 0, 0, 640, 480),
            new OsWindowSnapshot(105, env.SelfPid, "Grail.App", "Grail", "HwndWrapper", OsWindowState.Normal, false, false, null, 0, 0, 1200, 800),
            new OsWindowSnapshot(106, 400, "lsass", "Local Security Authority", "SysClass", OsWindowState.Normal, false, false, null, 0, 0, 100, 100)
        ]);

        // 1. Open allowlisted app ("blocco note") works without confirmation.
        OsAppLaunchResult openNotepad = await env.Service.OpenAppAsync("blocco note", "chat");
        Assert.True(openNotepad.IsSuccess);
        Assert.Equal("notepad", openNotepad.AppKey);
        Assert.Empty(env.ConfirmationRequests);

        // 2. Shells and non-allowlisted apps are ALWAYS blocked.
        foreach (string forbidden in new[] { "cmd", "powershell.exe", "pwsh", "bash", "regedit", "unknown_exe_xyz" })
        {
            OsAppLaunchResult blocked = await env.Service.OpenAppAsync(forbidden, "chat");
            Assert.False(blocked.IsSuccess);
            Assert.Equal("BlockedNotInAllowlist", blocked.Outcome);
        }

        // 3. Remote Desktop (mstsc) requires confirmation even though in allowlist.
        OsAppLaunchResult mstscDenied = await env.Service.OpenAppAsync("desktop remoto", "chat");
        Assert.False(mstscDenied.IsSuccess);
        Assert.Single(env.ConfirmationRequests);
        env.ApproveConfirmations = true;
        OsAppLaunchResult mstscOk = await env.Service.OpenAppAsync("mstsc", "chat");
        Assert.True(mstscOk.IsSuccess);

        // 4. List windows, focus, maximize, minimize, restore, snap left/right/side-by-side without confirmation.
        env.ApproveConfirmations = false;
        env.ConfirmationRequests.Clear();

        OsCopilotNaturalCommandResult listCmd = await env.Service.TryHandleNaturalCommandAsync("c-win", "elenca le finestre aperte", "r-w0");
        Assert.True(listCmd.Matched);
        Assert.Contains("appunti.txt", listCmd.ReplyText);
        Assert.Contains("modifiche non salvate", listCmd.ReplyText);

        foreach (string winCmd in new[]
        {
            "porta notepad in primo piano",
            "massimizza notepad",
            "minimizza notepad",
            "ripristina la finestra di notepad",
            "affianca notepad a sinistra",
            "affianca chrome a destra",
            "affianca notepad e chrome"
        })
        {
            OsCopilotNaturalCommandResult res = await env.Service.TryHandleNaturalCommandAsync("c-win", winCmd, "r-w");
            Assert.True(res.Matched, $"Comando finestra non riconosciuto: {winCmd}");
            Assert.Equal(AgentRunStatus.Completed, res.AgentRun?.Status);
        }

        Assert.Empty(env.ConfirmationRequests);
        Assert.Contains(env.Windows.PerformedActions, a => a.Action == OsWindowAction.SnapSideBySide && a.Handle == 101 && a.SecondaryHandle == 103);

        // 5. Close clean allowlisted window (101) succeeds without confirmation.
        OsWindowActionResult closeClean = await env.Service.PerformWindowActionAsync(OsWindowAction.Close, windowHandle: 101);
        Assert.True(closeClean.IsSuccess);
        Assert.False(closeClean.RequiredConfirmation);

        // 6. Close window with UNSAVED changes (102) REQUIRES DestructiveOrAdmin confirmation.
        OsWindowActionResult closeUnsavedDenied = await env.Service.PerformWindowActionAsync(OsWindowAction.Close, windowHandle: 102);
        Assert.False(closeUnsavedDenied.IsSuccess);
        Assert.True(closeUnsavedDenied.RequiredConfirmation);
        Assert.True(closeUnsavedDenied.HadUnsavedWarning);
        Assert.Single(env.ConfirmationRequests);
        Assert.Equal(ToolRiskLevel.DestructiveOrAdmin, env.ConfirmationRequests[0].RiskLevel);

        env.ApproveConfirmations = true;
        OsWindowActionResult closeUnsavedApproved = await env.Service.PerformWindowActionAsync(OsWindowAction.Close, windowHandle: 102);
        Assert.True(closeUnsavedApproved.IsSuccess);
        Assert.True(closeUnsavedApproved.HadUnsavedWarning);

        // 7. Close non-allowlisted window (104) requires confirmation.
        env.ApproveConfirmations = false;
        OsWindowActionResult closeUnknownDenied = await env.Service.PerformWindowActionAsync(OsWindowAction.Close, windowHandle: 104);
        Assert.False(closeUnknownDenied.IsSuccess);
        Assert.True(closeUnknownDenied.RequiredConfirmation);

        // 8. Self-window (Grail) and protected system process (lsass) are ALWAYS blocked fail-closed.
        env.ApproveConfirmations = true;
        OsWindowActionResult selfBlocked = await env.Service.PerformWindowActionAsync(OsWindowAction.Close, windowHandle: 105);
        Assert.False(selfBlocked.IsSuccess);
        Assert.Equal("BlockedSelfWindow", selfBlocked.Outcome);

        OsWindowActionResult sysBlocked = await env.Service.PerformWindowActionAsync(OsWindowAction.Close, windowHandle: 106);
        Assert.False(sysBlocked.IsSuccess);
        Assert.Equal("BlockedProtectedProcess", sysBlocked.Outcome);

        // 9. Smoke-test real WindowsOsWindowBackend helpers: unsaved title detector & UseShellExecute=false launcher.
        Assert.True(WindowsOsWindowBackend.DetectUnsavedChangesFromTitle("*appunti.txt - Blocco note", out _));
        Assert.True(WindowsOsWindowBackend.DetectUnsavedChangesFromTitle("● Program.cs - Visual Studio Code", out _));
        Assert.True(WindowsOsWindowBackend.DetectUnsavedChangesFromTitle("Relazione (modificato)", out _));
        Assert.False(WindowsOsWindowBackend.DetectUnsavedChangesFromTitle("appunti.txt - Blocco note", out _));

        ProcessStartInfo? capturedPsi = null;
        var realWinBackend = new WindowsOsWindowBackend(psi =>
        {
            capturedPsi = psi;
            return 9999;
        });
        OsAppCatalog.TryResolve("notepad", out OsAppEntry? notepadEntry);
        OsAppLaunchBackendResult launchRes = realWinBackend.LaunchAllowlistedApp(notepadEntry!);
        Assert.True(launchRes.IsSuccess);
        Assert.NotNull(capturedPsi);
        Assert.False(capturedPsi!.UseShellExecute);

        var fakeShellEntry = new OsAppEntry("bad", "Bad", "powershell.exe", "powershell", [], []);
        Assert.False(realWinBackend.LaunchAllowlistedApp(fakeShellEntry).IsSuccess);
    }

    [Fact]
    public async Task NaturalFiles_OpenAndWriteWithPreviewAndUndo_RespectsFolderRulesAndExtensions()
    {
        using var tmp = new TempDir();
        string docsDir = tmp.SubDir("Documenti");
        string notePath = Path.Combine(docsDir, "appunti.txt");
        File.WriteAllText(notePath, "Riga iniziale", Encoding.UTF8);

        string exePath = Path.Combine(docsDir, "pericoloso.exe");
        File.WriteAllText(exePath, "MZ", Encoding.UTF8);

        using var env = CreateEnv(tmp, withConfirmationHandler: true, authorizedFolders: [docsDir]);

        // 1. Default Task 37 folder rule is ReadOnly -> writing MUST be blocked!
        OsCopilotNaturalCommandResult blockedRo = await env.Service.TryHandleNaturalCommandAsync(
            "conv-file",
            "aprimi appunti.txt e scrivici ciao",
            "run-f1");
        Assert.True(blockedRo.Matched);
        Assert.Contains("sola lettura", blockedRo.ReplyText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Riga iniziale", File.ReadAllText(notePath, Encoding.UTF8));

        // 2. Switch folder to WriteWithConfirmation -> returns Before/After preview WITHOUT writing until confirmed!
        Assert.True(env.Autonomy.SetFolderAccessLevel(docsDir, FolderAccessLevel.WriteWithConfirmation, out _));
        OsCopilotNaturalCommandResult previewRes = await env.Service.TryHandleNaturalCommandAsync(
            "conv-file",
            "aprimi appunti.txt e scrivici ciao",
            "run-f2");
        Assert.True(previewRes.Matched);
        Assert.Contains("Anteprima", previewRes.ReplyText);
        Assert.Contains("Riga iniziale", previewRes.ReplyText);
        Assert.Contains("ciao", previewRes.ReplyText);
        Assert.Equal("Riga iniziale", File.ReadAllText(notePath, Encoding.UTF8)); // Still untouched!
        Assert.Empty(env.FileOpener.OpenedPaths);

        // User cancels preview -> still untouched!
        OsCopilotNaturalCommandResult cancelRes = await env.Service.TryHandleNaturalCommandAsync("conv-file", "annulla", "run-f2c");
        Assert.True(cancelRes.Matched);
        Assert.Null(env.Service.GetPendingPreview("conv-file"));
        Assert.Equal("Riga iniziale", File.ReadAllText(notePath, Encoding.UTF8));

        // Request again & confirm -> writes, opens file, captures Task 33 Undo snapshot!
        await env.Service.TryHandleNaturalCommandAsync("conv-file", "aprimi appunti.txt e scrivici ciao", "run-f3");
        OsCopilotNaturalCommandResult confirmRes = await env.Service.TryHandleNaturalCommandAsync("conv-file", "conferma", "run-f3-ok");
        Assert.True(confirmRes.Matched);
        Assert.True(confirmRes.AgentRun?.CanUndo);
        Assert.Equal($"Riga iniziale{Environment.NewLine}ciao", File.ReadAllText(notePath, Encoding.UTF8));
        Assert.Single(env.FileOpener.OpenedPaths);
        Assert.Equal(Path.GetFullPath(notePath), env.FileOpener.OpenedPaths[0]);

        // Undo via natural command restores exact original content!
        OsCopilotNaturalCommandResult undoRes = await env.Service.TryHandleNaturalCommandAsync("conv-file", "annulla l'ultima azione", "run-f3-undo");
        Assert.True(undoRes.Matched);
        Assert.Equal("Riga iniziale", File.ReadAllText(notePath, Encoding.UTF8));

        // 3. Switch folder to ReversibleWriteFree -> "aprimi quel file e scrivici ciao" works directly with preview + open + undo!
        Assert.True(env.Autonomy.SetFolderAccessLevel(docsDir, FolderAccessLevel.ReversibleWriteFree, out _));
        env.FileOpener.OpenedPaths.Clear();
        OsCopilotNaturalCommandResult openFirst = await env.Service.TryHandleNaturalCommandAsync("conv-file2", "apri il file appunti.txt", "run-f4");
        Assert.True(openFirst.Matched);
        Assert.Single(env.FileOpener.OpenedPaths);

        OsCopilotNaturalCommandResult writePronoun = await env.Service.TryHandleNaturalCommandAsync("conv-file2", "aprimi quel file e scrivici ciao", "run-f5");
        Assert.True(writePronoun.Matched);
        Assert.True(writePronoun.AgentRun?.CanUndo);
        Assert.Equal($"Riga iniziale{Environment.NewLine}ciao", File.ReadAllText(notePath, Encoding.UTF8));
        Assert.Equal(2, env.FileOpener.OpenedPaths.Count);

        AgentUndoResult rollback = await env.Undo.UndoLatestRunAsync();
        Assert.True(rollback.IsSuccess);
        Assert.Equal("Riga iniziale", File.ReadAllText(notePath, Encoding.UTF8));

        // 4. Executable files and path traversal are ALWAYS blocked (including real WindowsOsFileOpenerBackend guard).
        OsFileActionResult blockedExe = env.Service.OpenAuthorizedFile("pericoloso.exe", "chat");
        Assert.False(blockedExe.IsSuccess);
        Assert.Equal("BlockedUnsafeExtension", blockedExe.Outcome);

        OsFileActionResult blockedTraversal = env.Service.OpenAuthorizedFile(@"..\fuori.txt", "chat");
        Assert.False(blockedTraversal.IsSuccess);

        var realOpener = new WindowsOsFileOpenerBackend(_ => new OsFileOpenBackendResult(true, 1, "stub", "ok"));
        Assert.False(realOpener.OpenDocumentFile(exePath).IsSuccess);
        Assert.True(realOpener.OpenDocumentFile(notePath).IsSuccess);
    }

    [Fact]
    public async Task NaturalFiles_CreateRenameSearchAndOpen_WithUndoAndAmbiguityHandling()
    {
        using var tmp = new TempDir();
        string docsDir = tmp.SubDir("Documenti");
        File.WriteAllText(Path.Combine(docsDir, "fattura_2026.pdf"), "pdf", Encoding.UTF8);
        File.WriteAllText(Path.Combine(docsDir, "nota_uno.txt"), "1", Encoding.UTF8);
        File.WriteAllText(Path.Combine(docsDir, "nota_due.txt"), "2", Encoding.UTF8);

        using var env = CreateEnv(tmp, withConfirmationHandler: true, authorizedFolders: [docsDir]);
        Assert.True(env.Autonomy.SetFolderAccessLevel(docsDir, FolderAccessLevel.ReversibleWriteFree, out _));

        // 1. Create document with default .txt extension + content + Task 33 Undo deletes created file!
        OsCopilotNaturalCommandResult createRes = await env.Service.TryHandleNaturalCommandAsync(
            "conv-doc",
            "crea un nuovo documento spesa con testo pane e latte",
            "run-c1");
        Assert.True(createRes.Matched);
        Assert.True(createRes.AgentRun?.CanUndo);
        string createdPath = Path.Combine(docsDir, "spesa.txt");
        Assert.True(File.Exists(createdPath));
        Assert.Equal("pane e latte", File.ReadAllText(createdPath, Encoding.UTF8));

        // 2. Rename file + Undo restores old name!
        OsCopilotNaturalCommandResult renameRes = await env.Service.TryHandleNaturalCommandAsync(
            "conv-doc",
            "rinomina spesa.txt in spesa_ok.txt",
            "run-c2");
        Assert.True(renameRes.Matched);
        Assert.True(renameRes.AgentRun?.CanUndo);
        string renamedPath = Path.Combine(docsDir, "spesa_ok.txt");
        Assert.False(File.Exists(createdPath));
        Assert.True(File.Exists(renamedPath));

        AgentUndoResult undoRename = await env.Undo.UndoRunAsync("run-c2");
        Assert.True(undoRename.IsSuccess);
        Assert.True(File.Exists(createdPath));
        Assert.False(File.Exists(renamedPath));

        AgentUndoResult undoCreate = await env.Undo.UndoRunAsync("run-c1");
        Assert.True(undoCreate.IsSuccess);
        Assert.False(File.Exists(createdPath));

        // 3. Search and open: unique match opens immediately; multiple ambiguous matches return candidate list.
        OsCopilotNaturalCommandResult uniqueSearch = await env.Service.TryHandleNaturalCommandAsync(
            "conv-doc",
            "cerca e apri fattura",
            "run-c3");
        Assert.True(uniqueSearch.Matched);
        Assert.Equal(AgentRunStatus.Completed, uniqueSearch.AgentRun?.Status);
        Assert.Single(env.FileOpener.OpenedPaths);
        Assert.EndsWith("fattura_2026.pdf", env.FileOpener.OpenedPaths[0], StringComparison.OrdinalIgnoreCase);

        OsCopilotNaturalCommandResult ambiguousSearch = await env.Service.TryHandleNaturalCommandAsync(
            "conv-doc",
            "cerca e apri nota",
            "run-c4");
        Assert.True(ambiguousSearch.Matched);
        Assert.Contains("nota_uno.txt", ambiguousSearch.ReplyText);
        Assert.Contains("nota_due.txt", ambiguousSearch.ReplyText);
        Assert.Single(env.FileOpener.OpenedPaths); // Did not guess blindly!
    }

    [Fact]
    public async Task ChatService_VoiceAndChat_TimelineStopKillSwitchAndManualPlanMode()
    {
        using var tmp = new TempDir();
        string docsDir = tmp.SubDir("Documenti");
        string notePath = Path.Combine(docsDir, "appunti.txt");
        File.WriteAllText(notePath, "Ciao", Encoding.UTF8);

        using var env = CreateEnv(tmp, withConfirmationHandler: true, authorizedFolders: [docsDir]);
        Assert.True(env.Autonomy.SetFolderAccessLevel(docsDir, FolderAccessLevel.ReversibleWriteFree, out _));

        var httpCalls = 0;
        using var httpClient = new HttpClient(new StubHttpHandler(_ =>
        {
            Interlocked.Increment(ref httpCalls);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"i1","outputs":[{"type":"text","text":"Piano sola lettura pronto."}]}""", Encoding.UTF8, "application/json")
            };
        }));

        var keyStore = new GeminiApiKeyStore(new InMemoryProtector(), tmp.Sub("gemini.bin"), envReader: _ => "AIzaSyTestFakeKeyForUnitTestsOnly12345");
        var geminiClient = new GeminiClient(httpClient);
        var chatService = new ChatService(
            keyStore,
            geminiClient,
            env.Store,
            toolRegistry: ToolsCatalog.CreateDefaultRegistry(
                fileNavigationService: env.FileNav,
                fileOperationsService: env.FileOps,
                osCopilotService: env.Service),
            policyEngine: env.Policy,
            undoService: env.Undo,
            safeAutonomyService: env.Autonomy,
            osCopilotService: env.Service);

        var timelineSnapshots = new List<AgentRunSnapshot>();
        chatService.AgentProgressChanged += (_, snap) => timelineSnapshots.Add(snap);

        ChatConversation conv = chatService.StartNewConversation("Test OS Copilot");

        // 1. Voice trigger through ChatService executes directly with Timeline snapshots and zero LLM calls.
        ChatTurnResult voiceTurn = await chatService.SendMessageAsync(
            conv.Id,
            "Hey Grail, passa alla prossima canzone",
            new ChatSendOptions(TriggerSource: "voice"));
        Assert.True(voiceTurn.ApiResult.IsSuccess);
        Assert.Equal(OsCopilotDefaults.BadgeLabel, voiceTurn.AssistantMessage?.Model);
        Assert.Equal(AgentRunStatus.Completed, voiceTurn.AgentRun?.Status);
        Assert.Equal(0, httpCalls);
        Assert.True(timelineSnapshots.Count >= 2); // Running + Completed
        Assert.Contains(env.Store.GetRecentOsCopilotAuditEntries(10), a => a.TriggerSource == "voice" && a.Operation == "NextTrack");

        // 2. Immediate Stop (CancelActiveRun) cancels an in-flight slow OS command cleanly.
        var startedTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        env.Media.CustomDelayAsync = async ct =>
        {
            startedTcs.TrySetResult();
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
        };

        Task<ChatTurnResult> inflightTask = chatService.SendMessageAsync(conv.Id, "alza il volume");
        await startedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.True(chatService.CancelActiveRun());
        ChatTurnResult stoppedTurn = await inflightTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(AgentRunStatus.CancelledByUser, stoppedTurn.AgentRun?.Status);
        env.Media.CustomDelayAsync = null;

        // 3. Manual Plan Mode (read-only) does NOT execute mutating natural commands directly,
        //    while read-only "cosa sta suonando?" still executes cleanly.
        ChatTurnResult planReadOnlyMedia = await chatService.SendMessageAsync(
            conv.Id,
            "cosa sta suonando?",
            new ChatSendOptions(PlanModeOverride: true));
        Assert.Equal(OsCopilotDefaults.BadgeLabel, planReadOnlyMedia.AssistantMessage?.Model);
        Assert.Equal(0, httpCalls);

        int writesBeforePlan = env.FileOpener.OpenedPaths.Count;
        ChatTurnResult planMutating = await chatService.SendMessageAsync(
            conv.Id,
            "aprimi appunti.txt e scrivici vietato_in_plan",
            new ChatSendOptions(PlanModeOverride: true));
        Assert.Equal(1, httpCalls); // Fell through to Plan Mode LLM instead of mutating!
        Assert.Equal("Ciao", File.ReadAllText(notePath, Encoding.UTF8));
        Assert.Equal(writesBeforePlan, env.FileOpener.OpenedPaths.Count);

        // 4. Kill Switch blocks everything immediately.
        env.KillSwitch.Engage();
        int actionsBeforeKs = env.Media.ExecutedActions.Count;
        ChatTurnResult ksTurn = await chatService.SendMessageAsync(conv.Id, "passa alla prossima canzone");
        Assert.False(ksTurn.ApiResult.IsSuccess);
        Assert.Equal(actionsBeforeKs, env.Media.ExecutedActions.Count);

        // 5. Detector guards: never hijack definitional questions or Task 39/40 commands.
        Assert.Equal(OsNaturalCommandKind.None, OsCopilotCommandDetector.Detect("Cos'è il volume audio?").Kind);
        Assert.Equal(OsNaturalCommandKind.None, OsCopilotCommandDetector.Detect("Come funziona Spotify?").Kind);
        Assert.Equal(OsNaturalCommandKind.None, OsCopilotCommandDetector.Detect("Grail, compila questa pagina").Kind);
        Assert.Equal(OsNaturalCommandKind.None, OsCopilotCommandDetector.Detect("Cosa sto guardando?").Kind);
    }

    [Fact]
    public async Task ToolsCatalog_ChatIntentRouter_And_ProgressiveDiscovery_OsToolsIntegration()
    {
        using var tmp = new TempDir();
        using var env = CreateEnv(tmp, withConfirmationHandler: false);

        ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry(
            fileNavigationService: env.FileNav,
            fileOperationsService: env.FileOps,
            osCopilotService: env.Service);

        string[] expectedTools =
        [
            "os_media_status",
            "os_media_control",
            "os_list_windows",
            "os_open_app",
            "os_close_camera",
            "os_window_action",
            "os_open_file",
            "os_search_and_open_file",
            "os_file_write_text"
        ];
        foreach (string name in expectedTools)
        {
            Assert.True(registry.TryGetTool(name, out _), $"Tool mancante nel registro: {name}");
            Assert.False(string.IsNullOrWhiteSpace(AgentPlanDetector.FormatReadableToolName(name)));
        }

        // ChatIntentRouter classifies media, window, app, and natural file requests properly.
        ChatIntentClassification mediaCls = ChatIntentRouter.Classify("alza il volume della musica");
        Assert.Equal(ChatIntent.PcAction, mediaCls.Intent);
        Assert.True((mediaCls.Categories & ChatToolCategory.Media) != 0);

        ChatIntentClassification winCls = ChatIntentRouter.Classify("affianca notepad e chrome");
        Assert.Equal(ChatIntent.PcAction, winCls.Intent);
        Assert.True((winCls.Categories & ChatToolCategory.UiAutomation) != 0);

        ChatIntentClassification appCls = ChatIntentRouter.Classify("apri spotify");
        Assert.Equal(ChatIntent.PcAction, appCls.Intent);
        Assert.True((appCls.Categories & ChatToolCategory.AppsAndStartup) != 0);

        ChatIntentClassification defCls = ChatIntentRouter.Classify("Cos'è il volume in fisica?");
        Assert.Equal(ChatIntent.GeneralQuestion, defCls.Intent);

        // AgentToolDiscovery resolves media category.
        Assert.True(AgentToolDiscovery.TryParseCategory("musica", out ChatToolCategory parsedCat, out bool isAll));
        Assert.False(isAll);
        Assert.Equal(ChatToolCategory.Media, parsedCat);

        // PolicyEngine allows safe os_open_app (notepad) and denies mstsc without confirmation handler.
        Assert.True(registry.TryGetTool("os_open_app", out IAgentTool? openAppTool));
        using JsonDocument notepadArgs = JsonDocument.Parse("""{"app_name":"notepad"}""");
        using JsonDocument mstscArgs = JsonDocument.Parse("""{"app_name":"mstsc"}""");
        Assert.True((await env.Policy.EvaluateAsync("os_open_app", openAppTool, notepadArgs.RootElement)).IsPermitted);
        Assert.False((await env.Policy.EvaluateAsync("os_open_app", openAppTool, mstscArgs.RootElement)).IsPermitted);
        // Fotocamera Windows: in allowlist con protocollo ufficiale, ma conferma obbligatoria (webcam).
        Assert.True(OsAppCatalog.TryResolve("fotocamera", out OsAppEntry? cameraEntry));
        Assert.NotNull(cameraEntry);
        Assert.True(cameraEntry!.RequireConfirmationToOpen);
        Assert.Equal("microsoft.windows.camera:", cameraEntry.LaunchUri);
        Assert.True(OsAppCatalog.TryResolve("camera", out OsAppEntry? cameraAliasEntry));
        Assert.Equal("fotocamera", cameraAliasEntry!.Key);
        Assert.Contains("fotocamera", OsAppCatalog.FormatAllowedKeys(), StringComparison.Ordinal);
        using JsonDocument cameraArgs = JsonDocument.Parse("""{"app_name":"fotocamera"}""");
        Assert.False((await env.Policy.EvaluateAsync("os_open_app", openAppTool, cameraArgs.RootElement)).IsPermitted);
        // Task 64: Chiudi Fotocamera stessa conferma dell'apertura, nessuna nuova.
        Assert.True(registry.TryGetTool("os_close_camera", out IAgentTool? closeCameraTool));
        using JsonDocument emptyArgs = JsonDocument.Parse("{}");
        Assert.False((await env.Policy.EvaluateAsync("os_close_camera", closeCameraTool, emptyArgs.RootElement)).IsPermitted);
    }

    [Fact]
    public async Task CloseWindowsCamera_ClosesOnlyCamera_AndDeclaresAlreadyClosed()
    {
        using var tmp = new TempDir();
        using var env = CreateEnv(tmp, withConfirmationHandler: true);
        env.Windows.Windows.AddRange([
            new OsWindowSnapshot(201, 3001, "ApplicationFrameHost", "Fotocamera", "ApplicationFrameWindow", OsWindowState.Normal, true, false, null, 0, 0, 900, 700),
            new OsWindowSnapshot(202, 3002, "chrome", "Fotocamera - guida - Google Chrome", "Chrome_WidgetWin_1", OsWindowState.Normal, false, false, null, 0, 0, 1200, 800),
            new OsWindowSnapshot(203, 3003, "ApplicationFrameHost", "Calcolatrice", "ApplicationFrameWindow", OsWindowState.Normal, false, false, null, 0, 0, 400, 600)
        ]);
        env.Windows.CameraProcessRunning = true;

        Assert.True(env.Service.IsWindowsCameraRunning());
        OsCameraCloseResult closed = await env.Service.CloseWindowsCameraAsync("dashboard", alreadyPolicyApproved: true);
        Assert.True(closed.IsSuccess, closed.Message);
        Assert.Equal("Succeeded", closed.Outcome);
        Assert.True(closed.WasRunning);
        Assert.False(closed.IsRunningAfter);
        // Solo la finestra Fotocamera chiusa: Chrome e Calcolatrice intatte.
        Assert.Contains(env.Windows.PerformedActions, a => a.Handle == 201 && a.Action == OsWindowAction.Close);
        Assert.DoesNotContain(env.Windows.PerformedActions, a => a.Handle == 202 || a.Handle == 203);
        Assert.False(env.Service.IsWindowsCameraRunning());

        // Secondo giro: già chiusa, dichiarato senza toccare nulla.
        int actionsBefore = env.Windows.PerformedActions.Count;
        OsCameraCloseResult again = await env.Service.CloseWindowsCameraAsync("dashboard", alreadyPolicyApproved: true);
        Assert.True(again.IsSuccess);
        Assert.Equal("AlreadyClosed", again.Outcome);
        Assert.False(again.WasRunning);
        Assert.Equal(actionsBefore, env.Windows.PerformedActions.Count);
    }

    [Fact]
    public async Task Security_MetadataOnlyAudit_NeverStoresSecretsOrWrittenTextOrRawPaths()
    {
        using var tmp = new TempDir();
        string docsDir = tmp.SubDir("DocumentiPrivati");
        string secretFile = Path.Combine(docsDir, "segreti_personali.txt");
        File.WriteAllText(secretFile, "Contenuto iniziale", Encoding.UTF8);

        const string fakeGroq = "gsk_SuperSecretGroqAuditTest1234567890ABCD";
        const string privatePayload = "mio_testo_privato_segreto_42";

        using var env = CreateEnv(tmp, withConfirmationHandler: true, authorizedFolders: [docsDir], extraSecret: fakeGroq);
        Assert.True(env.Autonomy.SetFolderAccessLevel(docsDir, FolderAccessLevel.ReversibleWriteFree, out _));

        env.Media.CurrentStatus = new OsMediaStatus(true, "Playing", $"Track {fakeGroq}", "Artist", null, "Spotify", 50, false, "winrt_smtc");
        await env.Service.GetMediaStatusAsync("voice");
        await env.Service.ExecuteMediaActionAsync(OsMediaAction.NextTrack, triggerSource: "voice");

        OsFileActionResult writeRes = env.Service.WriteOrAppendNaturalFile(
            secretFile,
            OsFileWriteMode.Append,
            $"{privatePayload} {fakeGroq}",
            openAfter: true,
            triggerSource: "chat",
            conversationId: "conv-sec");
        Assert.True(writeRes.IsSuccess);
        Assert.True(writeRes.UndoAvailable);
        Assert.DoesNotContain(fakeGroq, writeRes.Message, StringComparison.Ordinal);

        IReadOnlyList<OsCopilotAuditEntry> audits = env.Store.GetRecentOsCopilotAuditEntries(20);
        Assert.NotEmpty(audits);
        Assert.Contains(audits, a => a.Category == "file" && a.UsedUndoSnapshot && !string.IsNullOrWhiteSpace(a.TargetHash));

        foreach (OsCopilotAuditEntry entry in audits)
        {
            string combined = $"{entry.Category}|{entry.Operation}|{entry.TriggerSource}|{entry.Outcome}|{entry.TargetHash}|{entry.OfficialApi}|{entry.Summary}";
            Assert.DoesNotContain(fakeGroq, combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(privatePayload, combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("segreti_personali.txt", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(docsDir, combined, StringComparison.OrdinalIgnoreCase);
        }
    }

    // -------------------------------------------------------------------------
    // Test harness
    // -------------------------------------------------------------------------

    private static OsTestEnv CreateEnv(
        TempDir tmp,
        bool withConfirmationHandler,
        string[]? authorizedFolders = null,
        string? extraSecret = null)
    {
        var ks = new KillSwitch();
        var store = new SqliteChatStore(tmp.Sub("grail.db"));
        var fileNavStore = new FileNavigationConfigStore(tmp.Sub("filenav.json"));
        if (authorizedFolders is { Length: > 0 })
        {
            fileNavStore.Save(new FileNavigationSettings(authorizedFolders.ToList()));
        }

        var autonomy = new SafeAutonomyService(
            new AutonomyStore(tmp.SubDir("autonomy")),
            fileNavStore,
            ks,
            auditSink: store);

        var env = new OsTestEnv(ks, store, fileNavStore, autonomy);
        IActionConfirmationHandler? handler = withConfirmationHandler
            ? new DelegateConfirmHandler(req =>
            {
                env.ConfirmationRequests.Add(req);
                return env.ApproveConfirmations;
            })
            : null;

        env.Policy = new PolicyEngine(ks, handler, autonomy);
        env.FileNav = new FileNavigationService(fileNavStore, ks, new StubExplorerLauncher(), store);
        var quarantine = new FileQuarantineStore(ks, tmp.SubDir("quarantine"));
        env.FileOps = new FileOperationsService(fileNavStore, quarantine, ks, store, canWriteFolder: autonomy.CanWriteToPath);
        env.Undo = new AgentUndoService(ks, undoDirectory: tmp.SubDir("undo"), auditSink: store);
        env.Media = new FakeMediaBackend();
        env.Windows = new FakeWindowBackend();
        env.FileOpener = new FakeFileOpenerBackend();
        env.Service = new OsCopilotService(
            env.Media,
            env.Windows,
            env.FileOpener,
            env.FileNav,
            env.FileOps,
            fileNavStore,
            env.Policy,
            ks,
            undoService: env.Undo,
            safeAutonomyService: autonomy,
            auditSink: store,
            extraSecretsProvider: extraSecret is null ? null : () => [extraSecret],
            currentProcessId: env.SelfPid);
        return env;
    }

    private sealed class OsTestEnv(
        KillSwitch ks,
        SqliteChatStore store,
        FileNavigationConfigStore fileNavStore,
        SafeAutonomyService autonomy) : IDisposable
    {
        public int SelfPid { get; } = 77777;
        public KillSwitch KillSwitch { get; } = ks;
        public SqliteChatStore Store { get; } = store;
        public FileNavigationConfigStore FileNavStore { get; } = fileNavStore;
        public SafeAutonomyService Autonomy { get; } = autonomy;
        public PolicyEngine Policy { get; set; } = null!;
        public FileNavigationService FileNav { get; set; } = null!;
        public FileOperationsService FileOps { get; set; } = null!;
        public AgentUndoService Undo { get; set; } = null!;
        public FakeMediaBackend Media { get; set; } = null!;
        public FakeWindowBackend Windows { get; set; } = null!;
        public FakeFileOpenerBackend FileOpener { get; set; } = null!;
        public OsCopilotService Service { get; set; } = null!;
        public bool ApproveConfirmations { get; set; } = true;
        public List<ToolConfirmationRequest> ConfirmationRequests { get; } = [];

        public void Dispose() => KillSwitch.Dispose();
    }

    private sealed class FakeMediaBackend : IOsMediaBackend
    {
        public OsMediaStatus CurrentStatus { get; set; } = new(true, "Playing", "Test Track", "Test Artist", null, "Spotify", 50, false, "winrt_smtc+core_audio_com");
        public List<(OsMediaAction Action, int? Volume, int Step)> ExecutedActions { get; } = [];
        public Func<CancellationToken, Task>? CustomDelayAsync { get; set; }

        public async Task<OsMediaStatus> GetStatusAsync(CancellationToken cancellationToken = default)
        {
            if (CustomDelayAsync is not null) await CustomDelayAsync(cancellationToken);
            return CurrentStatus;
        }

        public async Task<OsMediaBackendActionResult> ExecuteActionAsync(OsMediaAction action, int? volumePercent, int volumeStep, CancellationToken cancellationToken = default)
        {
            if (CustomDelayAsync is not null) await CustomDelayAsync(cancellationToken);
            ExecutedActions.Add((action, volumePercent, volumeStep));
            int vol = CurrentStatus.VolumePercent ?? 50;
            bool muted = CurrentStatus.IsMuted ?? false;
            switch (action)
            {
                case OsMediaAction.SetVolume: vol = volumePercent ?? vol; break;
                case OsMediaAction.VolumeUp: vol = Math.Clamp(vol + volumeStep, 0, 100); break;
                case OsMediaAction.VolumeDown: vol = Math.Clamp(vol - volumeStep, 0, 100); break;
                case OsMediaAction.Mute: muted = true; break;
                case OsMediaAction.Unmute: muted = false; break;
            }

            CurrentStatus = CurrentStatus with { VolumePercent = vol, IsMuted = muted };
            return new OsMediaBackendActionResult(true, "winrt_smtc+core_audio_com", CurrentStatus, $"OK {action} ({CurrentStatus.Title})");
        }
    }

    private sealed class FakeWindowBackend : IOsWindowBackend
    {
        public List<OsWindowSnapshot> Windows { get; } = [];
        public List<(long Handle, OsWindowAction Action, long? SecondaryHandle)> PerformedActions { get; } = [];
        public bool CameraProcessRunning { get; set; }

        public IReadOnlyList<OsWindowSnapshot> ListWindows(string? query, int maxWindows) =>
            Windows
                .Where(w => string.IsNullOrWhiteSpace(query) ||
                            w.Title.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                            w.ProcessName.Contains(query, StringComparison.OrdinalIgnoreCase))
                .Take(maxWindows)
                .ToList();

        public OsWindowSnapshot? GetWindow(long windowHandle) =>
            Windows.FirstOrDefault(w => w.WindowHandle == windowHandle);

        public OsAppLaunchBackendResult LaunchAllowlistedApp(OsAppEntry app) =>
            new(true, 4321, "win32_process_start", $"{app.DisplayName} avviato.");

        public OsWindowBackendActionResult PerformWindowAction(long windowHandle, OsWindowAction action, long? secondaryWindowHandle = null)
        {
            PerformedActions.Add((windowHandle, action, secondaryWindowHandle));
            if (action == OsWindowAction.Close)
            {
                OsWindowSnapshot? closed = Windows.FirstOrDefault(w => w.WindowHandle == windowHandle);
                Windows.RemoveAll(w => w.WindowHandle == windowHandle);
                if (closed is not null && OsCameraWindowMatcher.IsCameraWindow(closed))
                {
                    CameraProcessRunning = false;
                }
            }

            return new OsWindowBackendActionResult(true, "uia_window_pattern", $"Azione {action} completata.");
        }

        public bool IsProcessRunning(string processName) =>
            CameraProcessRunning &&
            string.Equals(processName, OsCameraWindowMatcher.CameraProcessName, StringComparison.OrdinalIgnoreCase);

        public OsWindowBackendActionResult CloseProcessMainWindows(string processName)
        {
            if (!IsProcessRunning(processName))
            {
                return new OsWindowBackendActionResult(false, "process_main_window", "Processo non in esecuzione.");
            }

            CameraProcessRunning = false;
            Windows.RemoveAll(OsCameraWindowMatcher.IsCameraWindow);
            return new OsWindowBackendActionResult(true, "process_main_window", "Chiusura richiesta.");
        }
    }

    private sealed class FakeFileOpenerBackend : IOsFileOpenerBackend
    {
        public List<string> OpenedPaths { get; } = [];

        public OsFileOpenBackendResult OpenDocumentFile(string canonicalFilePath)
        {
            OpenedPaths.Add(canonicalFilePath);
            return new OsFileOpenBackendResult(true, 5555, "win32_shellexecute", "File aperto.");
        }
    }

    private sealed class StubExplorerLauncher : IExplorerLauncher
    {
        public int? OpenFolder(string canonicalDirectoryPath) => 1234;
        public int? SelectFile(string canonicalFilePath) => 1234;
    }

    private sealed class DelegateConfirmHandler(Func<ToolConfirmationRequest, bool> callback) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(callback(request));
    }

    private sealed class InMemoryProtector : IByteProtector
    {
        public byte[] Protect(byte[] plaintext) => plaintext.ToArray();
        public byte[] Unprotect(byte[] ciphertext) => ciphertext.ToArray();
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "grail-osc-test-" + Guid.NewGuid().ToString("N")[..10]);
        public TempDir() => Directory.CreateDirectory(Root);
        public string Sub(string name) => Path.Combine(Root, name);
        public string SubDir(string name)
        {
            string p = Path.Combine(Root, name);
            Directory.CreateDirectory(p);
            return p;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
            }
            catch
            {
            }
        }
    }
}
