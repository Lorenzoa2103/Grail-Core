using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Grail.Core.Chat;
using Grail.Core.Config;
using Grail.Core.FileNavigation;
using Grail.Core.Gemini;
using Grail.Core.Groq;
using Grail.Core.Policy;
using Grail.Core.Storage;
using Grail.Core.Tools;
using Grail.Tools;
using Grail.Tools.FileNavigation;
using Grail.Tools.Security;

namespace Grail.Tests;

public sealed class FileNavigationTests : IDisposable
{
    private readonly string _tempDir;

    public FileNavigationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "grail-filenav-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                // Remove any NTFS junctions before recursive delete so cleanup is clean and safe.
                foreach (string dir in Directory.EnumerateDirectories(_tempDir, "*", SearchOption.AllDirectories))
                {
                    var di = new DirectoryInfo(dir);
                    if ((di.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        di.Delete(recursive: false);
                    }
                }

                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Ignore temp cleanup locks.
        }
    }

    [Fact]
    public void PathGuard_BlocksUnauthorizedTraversalUncAndSymlinkJunctionEscape()
    {
        string authorizedDir = Path.Combine(_tempDir, "AuthorizedDocs");
        string outsideDir = Path.Combine(_tempDir, "OutsideSecret");
        Directory.CreateDirectory(authorizedDir);
        Directory.CreateDirectory(outsideDir);
        File.WriteAllText(Path.Combine(outsideDir, "private.txt"), "top-secret-content");
        File.WriteAllText(Path.Combine(authorizedDir, "notes.txt"), "hello");

        string configPath = Path.Combine(_tempDir, "filenav.json");
        var configStore = new FileNavigationConfigStore(configPath);
        using var killSwitch = new KillSwitch();
        var store = new SqliteChatStore(Path.Combine(_tempDir, "grail.db"));
        var service = new FileNavigationService(configStore, killSwitch, auditSink: store);

        // 1) Empty allowlist fails closed.
        DirectoryListingResult emptyRes = service.ListDirectory(authorizedDir);
        Assert.False(emptyRes.IsSuccess);
        Assert.Equal(FileNavigationOutcome.BlockedNotAuthorized, emptyRes.Outcome);

        // Authorize only authorizedDir.
        service.AddAllowedFolder(authorizedDir);

        // 2) Outside folder refused clearly.
        DirectoryListingResult outsideRes = service.ListDirectory(outsideDir);
        Assert.False(outsideRes.IsSuccess);
        Assert.Equal(FileNavigationOutcome.BlockedNotAuthorized, outsideRes.Outcome);
        Assert.Contains("fuori dalle cartelle autorizzate", outsideRes.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // 3) Traversal '..' refused.
        DirectoryListingResult traversalRes = service.ListDirectory(Path.Combine(authorizedDir, "..", "OutsideSecret"));
        Assert.False(traversalRes.IsSuccess);
        Assert.Equal(FileNavigationOutcome.BlockedPathTraversal, traversalRes.Outcome);

        // 4) UNC / device prefix refused.
        DirectoryListingResult uncRes = service.ListDirectory(@"\\server\share");
        Assert.False(uncRes.IsSuccess);
        Assert.Equal(FileNavigationOutcome.BlockedPathTraversal, uncRes.Outcome);

        // 5) NTFS Junction inside authorizedDir pointing to outsideDir is blocked both directly and during listing/search.
        string junctionPath = Path.Combine(authorizedDir, "escape_link");
        if (TryCreateDirectoryJunction(junctionPath, outsideDir))
        {
            DirectoryListingResult directLink = service.ListDirectory(junctionPath);
            Assert.False(directLink.IsSuccess);
            Assert.Equal(FileNavigationOutcome.BlockedSymlinkEscape, directLink.Outcome);

            FileInfoResult fileViaLink = service.GetFileInfo(Path.Combine(junctionPath, "private.txt"));
            Assert.False(fileViaLink.IsSuccess);
            Assert.Equal(FileNavigationOutcome.BlockedSymlinkEscape, fileViaLink.Outcome);

            // Listing authorizedDir skips the escaping junction and never leaks outside entries.
            DirectoryListingResult listRes = service.ListDirectory(authorizedDir);
            Assert.True(listRes.IsSuccess);
            Assert.DoesNotContain(listRes.Entries, e => string.Equals(e.Name, "escape_link", StringComparison.OrdinalIgnoreCase));
            Assert.True(listRes.SkippedOutsideLinkCount >= 1);

            // Searching authorizedDir never descends into the escaping junction.
            FileSearchResult searchRes = service.SearchFiles("private", authorizedDir);
            Assert.True(searchRes.IsSuccess);
            Assert.Empty(searchRes.Matches);
        }

        // Verify metadata-only audit never stores paths or filenames.
        IReadOnlyList<FileNavigationAuditEntry> audits = store.GetRecentFileNavigationAuditEntries(20);
        Assert.NotEmpty(audits);
        foreach (FileNavigationAuditEntry audit in audits)
        {
            Assert.DoesNotContain("AuthorizedDocs", audit.Summary, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("OutsideSecret", audit.Summary, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("private.txt", audit.Summary, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ReadOnlyOperations_FilterSensitiveFiles_RedactSecretNames_TruncateAndRespectKillSwitch()
    {
        string docsDir = Path.Combine(_tempDir, "Docs");
        string subDir = Path.Combine(docsDir, "Fatture");
        string sshDir = Path.Combine(docsDir, ".ssh");
        Directory.CreateDirectory(subDir);
        Directory.CreateDirectory(sshDir);

        File.WriteAllText(Path.Combine(docsDir, ".env"), "SECRET=123");
        File.WriteAllText(Path.Combine(docsDir, "cert.pem"), "PRIVATE KEY");
        File.WriteAllText(Path.Combine(sshDir, "id_rsa"), "SSH KEY");
        File.WriteAllText(Path.Combine(docsDir, "appunti_gsk_FAKE_SECRET_TOKEN_1234567890.txt"), "body-never-read");
        File.WriteAllText(Path.Combine(subDir, "fattura_2026_01.pdf"), "pdf-bytes");
        for (int i = 1; i <= 8; i++)
        {
            File.WriteAllText(Path.Combine(docsDir, $"doc_{i:D2}.txt"), "never-read-content");
        }

        var configStore = new FileNavigationConfigStore(Path.Combine(_tempDir, "filenav.json"));
        configStore.AddFolder(docsDir);
        using var killSwitch = new KillSwitch();
        var store = new SqliteChatStore(Path.Combine(_tempDir, "grail.db"));
        var service = new FileNavigationService(configStore, killSwitch, auditSink: store);

        // 1) Sensitive files (.env, cert.pem, .ssh) are hidden and refused directly.
        DirectoryListingResult listed = service.ListDirectory(docsDir, maxEntries: 5);
        Assert.True(listed.IsSuccess);
        Assert.True(listed.Truncated);
        Assert.Equal(5, listed.TotalReturned);
        Assert.False(string.IsNullOrWhiteSpace(listed.TruncationReason));
        Assert.True(listed.HiddenSensitiveCount >= 3);
        Assert.DoesNotContain(listed.Entries, e => e.Name is ".env" or "cert.pem" or ".ssh");

        FileInfoResult envInfo = service.GetFileInfo(Path.Combine(docsDir, ".env"));
        Assert.False(envInfo.IsSuccess);
        Assert.Equal(FileNavigationOutcome.BlockedSensitivePath, envInfo.Outcome);

        // 2) Secret token inside a filename is redacted in output.
        FileSearchResult redactedSearch = service.SearchFiles("appunti", docsDir);
        Assert.True(redactedSearch.IsSuccess);
        Assert.Single(redactedSearch.Matches);
        Assert.DoesNotContain("gsk_FAKE_SECRET_TOKEN_1234567890", redactedSearch.Matches[0].Name, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", redactedSearch.Matches[0].Name, StringComparison.Ordinal);

        // 3) Search by wildcard finds nested file with metadata only (no content).
        FileSearchResult pdfSearch = service.SearchFiles("*.pdf", docsDir);
        Assert.True(pdfSearch.IsSuccess);
        Assert.Single(pdfSearch.Matches);
        Assert.Equal("fattura_2026_01.pdf", pdfSearch.Matches[0].Name);
        Assert.Equal(".pdf", pdfSearch.Matches[0].Extension);
        Assert.Equal(9, pdfSearch.Matches[0].SizeBytes);

        // 4) GetFileInfo returns metadata only.
        FileInfoResult pdfInfo = service.GetFileInfo(Path.Combine(subDir, "fattura_2026_01.pdf"));
        Assert.True(pdfInfo.IsSuccess);
        Assert.NotNull(pdfInfo.Entry);
        Assert.Equal("file", pdfInfo.Entry!.Kind);
        Assert.Equal(9, pdfInfo.Entry.SizeBytes);
        Assert.NotNull(pdfInfo.CreatedUtc);

        // 5) Kill switch blocks all operations immediately.
        killSwitch.Engage();
        Assert.Equal(FileNavigationOutcome.BlockedKillSwitch, service.ListDirectory(docsDir).Outcome);
        Assert.Equal(FileNavigationOutcome.BlockedKillSwitch, service.SearchFiles("doc", docsDir).Outcome);
        Assert.Equal(FileNavigationOutcome.BlockedKillSwitch, service.GetFileInfo(Path.Combine(docsDir, "doc_01.txt")).Outcome);
    }

    [Fact]
    public async Task OpenInExplorer_RequiresLocalConfirmation_AndLaunchesExplorerWithoutShell()
    {
        string docsDir = Path.Combine(_tempDir, "DocumentiTest");
        Directory.CreateDirectory(docsDir);
        string sampleFile = Path.Combine(docsDir, "Contratto.pdf");
        File.WriteAllText(sampleFile, "dummy");

        var configStore = new FileNavigationConfigStore(Path.Combine(_tempDir, "filenav.json"));
        configStore.AddFolder(docsDir);
        using var killSwitch = new KillSwitch();

        var launched = new List<ProcessStartInfo>();
        var launcher = new WindowsExplorerLauncher(psi =>
        {
            launched.Add(psi);
            return 4242;
        });

        var service = new FileNavigationService(configStore, killSwitch, launcher);
        var tool = new OpenInExplorerTool(service);
        Assert.Equal(ToolRiskLevel.ReversibleWrite, tool.Definition.RiskLevel);

        // Without confirmation handler -> fail-closed denied.
        var noConfirmPolicy = new PolicyEngine(killSwitch, confirmationHandler: null);
        JsonElement dirArgs = JsonDocument.Parse(JsonSerializer.Serialize(new { path = docsDir })).RootElement.Clone();
        PolicyEvaluation deniedEval = await noConfirmPolicy.EvaluateAsync("open_in_explorer", tool, dirArgs);
        Assert.False(deniedEval.IsPermitted);
        Assert.Equal(PolicyDecision.DeniedNoConfirmationHandler, deniedEval.Decision);
        Assert.Empty(launched);

        // With confirmation approved -> launches explorer.exe with UseShellExecute = false.
        int confirmCalls = 0;
        var approvingPolicy = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ =>
        {
            confirmCalls++;
            return Task.FromResult(true);
        }));

        PolicyEvaluation dirEval = await approvingPolicy.EvaluateAsync("open_in_explorer", tool, dirArgs);
        Assert.True(dirEval.IsPermitted);
        ToolExecutionResult dirExec = await tool.ExecuteAsync(dirArgs);
        Assert.True(dirExec.IsSuccess);
        Assert.Equal(1, confirmCalls);
        Assert.Single(launched);
        Assert.False(launched[0].UseShellExecute);
        Assert.EndsWith("explorer.exe", launched[0].FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(docsDir, launched[0].ArgumentList);

        // Selecting a file passes /select,"<path>" without shell.
        JsonElement fileArgs = JsonDocument.Parse(JsonSerializer.Serialize(new { path = sampleFile })).RootElement.Clone();
        PolicyEvaluation fileEval = await approvingPolicy.EvaluateAsync("open_in_explorer", tool, fileArgs);
        Assert.True(fileEval.IsPermitted);
        ToolExecutionResult fileExec = await tool.ExecuteAsync(fileArgs);
        Assert.True(fileExec.IsSuccess);
        Assert.Equal(2, launched.Count);
        Assert.False(launched[1].UseShellExecute);
        Assert.Equal($"/select,\"{sampleFile}\"", launched[1].Arguments);
    }

    [Fact]
    public async Task GrailChatLadder_OpenDocumentsAndListContents_WorksAcrossGroqAndGemini()
    {
        // Simulate Lorenzo's Documents folder authorized in Grail.
        string fakeDocumentsDir = Path.Combine(_tempDir, "Documents");
        Directory.CreateDirectory(fakeDocumentsDir);
        Directory.CreateDirectory(Path.Combine(fakeDocumentsDir, "Progetti"));
        File.WriteAllText(Path.Combine(fakeDocumentsDir, "CV_Lorenzo.pdf"), "pdf-placeholder");
        File.WriteAllText(Path.Combine(fakeDocumentsDir, "Appunti.txt"), "txt-placeholder");

        var configStore = new FileNavigationConfigStore(Path.Combine(_tempDir, "filenav.json"));
        configStore.AddFolder(fakeDocumentsDir);

        var pathGuard = new FileNavigationPathGuard(alias =>
            string.Equals(alias, "documenti", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(alias, "documents", StringComparison.OrdinalIgnoreCase)
                ? fakeDocumentsDir
                : null);

        using var killSwitch = new KillSwitch();
        var store = new SqliteChatStore(Path.Combine(_tempDir, "grail-chat.db"));
        var openedDirs = new List<string>();
        var fileNavService = new FileNavigationService(
            configStore,
            killSwitch,
            new StubExplorerLauncher(d => { openedDirs.Add(d); return 777; }, _ => 778),
            auditSink: store,
            pathGuard: pathGuard);

        ToolRegistry registry = ToolsCatalog.CreateDefaultRegistry(fileNavigationService: fileNavService);
        Assert.True(registry.TryGetTool("list_directory", out _));
        Assert.True(registry.TryGetTool("search_files", out _));
        Assert.True(registry.TryGetTool("get_file_info", out _));
        Assert.True(registry.TryGetTool("open_in_explorer", out _));

        var confirmedTools = new List<string>();
        var policyEngine = new PolicyEngine(killSwitch, new DelegateConfirmationHandler(req =>
        {
            confirmedTools.Add(req.ToolName);
            return Task.FromResult(true);
        }));

        // 1) Test on Groq (first model of the ladder): "aprimmi la cartella Documenti e dimmi cosa contiene"
        int groqTurn = 0;
        using var groqHttp = new HttpClient(new StubHandler(req =>
        {
            groqTurn++;
            if (groqTurn == 1)
            {
                return JsonResponse(HttpStatusCode.OK, """
                    {
                      "id": "chatcmpl-doc-1",
                      "model": "openai/gpt-oss-120b",
                      "choices": [
                        {
                          "message": {
                            "role": "assistant",
                            "content": null,
                            "tool_calls": [
                              {
                                "id": "call_open",
                                "type": "function",
                                "function": { "name": "open_in_explorer", "arguments": "{\"path\":\"Documenti\"}" }
                              },
                              {
                                "id": "call_list",
                                "type": "function",
                                "function": { "name": "list_directory", "arguments": "{\"path\":\"Documenti\"}" }
                              }
                            ]
                          }
                        }
                      ]
                    }
                    """);
            }

            string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            Assert.Contains("CV_Lorenzo.pdf", body, StringComparison.Ordinal);
            Assert.Contains("Progetti", body, StringComparison.Ordinal);
            return JsonResponse(HttpStatusCode.OK, """
                {
                  "id": "chatcmpl-doc-2",
                  "model": "openai/gpt-oss-120b",
                  "choices": [
                    {
                      "message": {
                        "role": "assistant",
                        "content": "Ho aperto la cartella Documenti in Esplora file. Contiene la cartella Progetti e i file Appunti.txt e CV_Lorenzo.pdf."
                      }
                    }
                  ]
                }
                """);
        }));

        // 2) Test on Gemini (fallback when Groq has no key): same tools work identically!
        int geminiTurn = 0;
        using var geminiHttp = new HttpClient(new StubHandler(req =>
        {
            geminiTurn++;
            if (geminiTurn == 1)
            {
                return JsonResponse(HttpStatusCode.OK, """
                    {
                      "id": "int_doc_1",
                      "outputs": [
                        { "type": "function_call", "id": "fc_list", "name": "list_directory", "arguments": { "path": "Documenti" } }
                      ]
                    }
                    """);
            }

            string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            Assert.Contains("CV_Lorenzo.pdf", body, StringComparison.Ordinal);
            return JsonResponse(HttpStatusCode.OK, """
                {
                  "id": "int_doc_2",
                  "outputs": [
                    { "type": "text", "text": "In Documenti ci sono Progetti, Appunti.txt e CV_Lorenzo.pdf." }
                  ]
                }
                """);
        }));

        var groqKeyStore = new GroqApiKeyStore(
            new DpapiByteProtector(),
            Path.Combine(_tempDir, "groq.dpapi"),
            name => name == "GRAIL_GROQ_API_KEY" ? "gsk_FAKE_TEST_KEY_1234567890abcdef" : null);
        var geminiKeyStore = new GeminiApiKeyStore(
            new DpapiByteProtector(),
            Path.Combine(_tempDir, "gemini.dpapi"),
            name => name == "GRAIL_GEMINI_API_KEY" ? "AIzaSyFAKE_TEST_GEMINI_KEY_123456789" : null);

        var emptyGeminiKeyStore = new GeminiApiKeyStore(new DpapiByteProtector(), Path.Combine(_tempDir, "no_gemini.dpapi"), _ => null);
        var chatWithGroq = new ChatService(
            emptyGeminiKeyStore, new GeminiClient(geminiHttp), store, registry,
            policyEngine: policyEngine, groqKeyStore: groqKeyStore, groqClient: new GroqClient(groqHttp));

        ChatConversation conv1 = chatWithGroq.EnsureActiveConversation();
        ChatTurnResult groqResult = await chatWithGroq.SendMessageAsync(conv1.Id, "aprimmi la cartella Documenti e dimmi cosa contiene");

        Assert.True(groqResult.ApiResult.IsSuccess);
        Assert.Equal("Groq · openai/gpt-oss-120b", groqResult.AssistantMessage?.Model);
        Assert.Contains("CV_Lorenzo.pdf", groqResult.AssistantMessage?.Content ?? string.Empty, StringComparison.Ordinal);
        Assert.Single(confirmedTools);
        Assert.Equal("open_in_explorer", confirmedTools[0]);
        Assert.Single(openedDirs);
        Assert.Equal(fakeDocumentsDir, openedDirs[0]);

        // Now test Gemini path (no Groq key configured)
        var emptyGroqKeyStore = new GroqApiKeyStore(new DpapiByteProtector(), Path.Combine(_tempDir, "no_groq.dpapi"), _ => null);
        var chatWithGemini = new ChatService(
            geminiKeyStore, new GeminiClient(geminiHttp), store, registry,
            policyEngine: policyEngine, groqKeyStore: emptyGroqKeyStore, groqClient: new GroqClient(groqHttp));

        ChatConversation conv2 = chatWithGemini.StartNewConversation("Test Gemini");
        ChatTurnResult geminiResult = await chatWithGemini.SendMessageAsync(conv2.Id, "cosa contiene la cartella Documenti?");

        Assert.True(geminiResult.ApiResult.IsSuccess);
        Assert.Equal("gemini-3.8-flash", geminiResult.AssistantMessage?.Model);
        Assert.Contains("CV_Lorenzo.pdf", geminiResult.AssistantMessage?.Content ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void GuidedSettingsAndConfigStore_PersistAuthorizedFolders_AndExposeStep5Ui()
    {
        string folderA = Path.Combine(_tempDir, "FolderA");
        Directory.CreateDirectory(folderA);

        var configStore = new FileNavigationConfigStore(Path.Combine(_tempDir, "nav_cfg.json"));
        using var killSwitch = new KillSwitch();
        var service = new FileNavigationService(configStore, killSwitch);

        Assert.Equal(FeatureHealthState.NotConfigured, GuidedSetupHelper.EvaluateFileNavigationStatus(service).State);

        service.AddAllowedFolder(folderA);
        Assert.Single(service.GetSettings().AllowedFolders);
        Assert.Equal(FeatureHealthState.Active, GuidedSetupHelper.EvaluateFileNavigationStatus(service).State);

        // Sensitive folder (.ssh) cannot be added to allowlist.
        string sshPath = Path.Combine(_tempDir, ".ssh");
        Directory.CreateDirectory(sshPath);
        Assert.Throws<ArgumentException>(() => service.AddAllowedFolder(sshPath));

        service.RemoveAllowedFolder(folderA);
        Assert.Empty(service.GetSettings().AllowedFolders);

        // Verify GuidedSettingsSectionView.xaml exposes Step 5 without technical jargon.
        string repoRoot = FindRepoRoot();
        string guidedXaml = File.ReadAllText(Path.Combine(repoRoot, "src", "Grail.App", "Views", "GuidedSettingsSectionView.xaml"));
        Assert.Contains("Header=\"Cartelle autorizzate\"", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("Scegli cartella...", guidedXaml, StringComparison.Ordinal);
        Assert.Contains("+ Documenti", guidedXaml, StringComparison.Ordinal);
    }

    private static bool TryCreateDirectoryJunction(string junctionPath, string targetDir)
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{junctionPath}\" \"{targetDir}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using Process? proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            proc.WaitForExit(5000);
            return proc.ExitCode == 0 && Directory.Exists(junctionPath);
        }
        catch
        {
            return false;
        }
    }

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

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    private sealed class DelegateConfirmationHandler(Func<ToolConfirmationRequest, Task<bool>> handler) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            handler(request);
    }

    private sealed class StubExplorerLauncher(Func<string, int?> onDir, Func<string, int?> onFile) : IExplorerLauncher
    {
        public int? OpenFolder(string canonicalDirectoryPath) => onDir(canonicalDirectoryPath);
        public int? SelectFile(string canonicalFilePath) => onFile(canonicalFilePath);
    }
}
