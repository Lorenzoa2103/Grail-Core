using System.Text;
using GeminiForWindows.Core.Elevated;
using GeminiForWindows.Core.Policy;
using GeminiForWindows.Core.Storage;

namespace GeminiForWindows.Tests;

public sealed class ElevatedHelperTests
{
    [Fact]
    public void Protocol_AcceptsOnlyClosedSchemaOperationsAndServices()
    {
        string id = Guid.NewGuid().ToString("N");
        Assert.True(ElevatedHelperProtocol.TryParseRequest(
            $$"""{"request_id":"{{id}}","operation":"RestartService","service_id":"spooler"}""",
            out ElevatedHelperRequest? request, out _));
        Assert.Equal("spooler", request!.ServiceId);

        // Unknown operation, unknown service, extra field, path-like service, oversized payload: all rejected.
        Assert.False(ElevatedHelperProtocol.TryParseRequest(
            $$"""{"request_id":"{{id}}","operation":"RunShell","service_id":"spooler"}""", out _, out _));
        Assert.False(ElevatedHelperProtocol.TryParseRequest(
            $$"""{"request_id":"{{id}}","operation":"RestartService","service_id":"lsass"}""", out _, out _));
        Assert.False(ElevatedHelperProtocol.TryParseRequest(
            $$"""{"request_id":"{{id}}","operation":"RestartService","service_id":"spooler","command":"calc"}""", out _, out _));
        Assert.False(ElevatedHelperProtocol.TryParseRequest(
            $$"""{"request_id":"{{id}}","operation":"RestartService","service_id":"C:\\Windows"}""", out _, out _));
        Assert.False(ElevatedHelperProtocol.TryParseRequest(
            $$"""{"request_id":"{{id}}","operation":"FlushDnsCache","service_id":"spooler"}""", out _, out _));
        string oversized = $$"""{"request_id":"{{id}}","operation":"FlushDnsCache","pad":"{{new string('x', ElevatedHelperProtocol.MaxMessageBytes)}}"}""";
        Assert.False(ElevatedHelperProtocol.TryParseRequest(oversized, out _, out _));
        Assert.False(ElevatedHelperProtocol.TryParseRequest("not json", out _, out _));
    }

    [Fact]
    public async Task MutatingOperation_RequiresConfirmation_AndAuditsMetadataOnly()
    {
        using var sandbox = new ElevatedTestSandbox();
        var store = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var transport = new FakeTransport();
        var denied = new ElevatedHelperClientService(
            transport, new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => false)), store);
        ElevatedOperationResult blocked = await denied.ExecuteAsync("RestartService", "spooler", "ui");
        Assert.Equal(ElevatedOperationOutcome.BlockedConfirmationDenied, blocked.Outcome);
        Assert.Equal(0, transport.Calls);

        var approved = new ElevatedHelperClientService(
            transport, new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => true)), store);
        ElevatedOperationResult ok = await approved.ExecuteAsync("RestartService", "spooler", "ui");
        Assert.True(ok.IsSuccess);
        Assert.Equal(1, transport.Calls);

        IReadOnlyList<ElevatedAuditEntry> audit = store.GetRecentElevatedAuditEntries(10);
        Assert.Equal(2, audit.Count);
        Assert.All(audit, entry => Assert.DoesNotContain("calc", entry.Summary, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task KillSwitchAndUnknownInputs_BlockBeforeTransport()
    {
        using var sandbox = new ElevatedTestSandbox();
        var store = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var transport = new FakeTransport();
        var service = new ElevatedHelperClientService(
            transport, new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => true)), store);

        Assert.Equal(ElevatedOperationOutcome.BlockedUnknownOperation,
            (await service.ExecuteAsync("RunShell", null, "ui")).Outcome);
        Assert.Equal(ElevatedOperationOutcome.BlockedUnknownService,
            (await service.ExecuteAsync("RestartService", "lsass", "ui")).Outcome);

        killSwitch.Engage();
        Assert.Equal(ElevatedOperationOutcome.BlockedKillSwitch,
            (await service.ExecuteAsync("FlushDnsCache", null, "ui")).Outcome);
        Assert.Equal(0, transport.Calls);
    }

    [Fact]
    public async Task Timeout_IsReportedAndAudited()
    {
        using var sandbox = new ElevatedTestSandbox();
        var store = new SqliteChatStore(sandbox.DbPath);
        using var killSwitch = new KillSwitch();
        var service = new ElevatedHelperClientService(
            new HangingTransport(),
            new PolicyEngine(killSwitch, new DelegateConfirmationHandler(_ => true)),
            store,
            timeout: TimeSpan.FromMilliseconds(100));

        ElevatedOperationResult result = await service.ExecuteAsync("FlushDnsCache", null, "ui");
        Assert.Equal(ElevatedOperationOutcome.FailedTimeout, result.Outcome);
        Assert.Contains(store.GetRecentElevatedAuditEntries(5),
            entry => entry.Outcome == nameof(ElevatedOperationOutcome.FailedTimeout));
    }

    private sealed class FakeTransport : IElevatedHelperTransport
    {
        public int Calls { get; private set; }

        public Task<ElevatedHelperResponse> SendAsync(
            ElevatedHelperRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(new ElevatedHelperResponse(
                request.RequestId, true, "Succeeded", "Running", "OK"));
        }
    }

    private sealed class HangingTransport : IElevatedHelperTransport
    {
        public async Task<ElevatedHelperResponse> SendAsync(
            ElevatedHelperRequest request, TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("Unreachable.");
        }
    }

    private sealed class DelegateConfirmationHandler(Func<ToolConfirmationRequest, bool> callback) : IActionConfirmationHandler
    {
        public Task<bool> ConfirmAsync(ToolConfirmationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(callback(request));
    }

    private sealed class ElevatedTestSandbox : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "gfw-elevated-tests-" + Guid.NewGuid().ToString("N"));

        public ElevatedTestSandbox() => Directory.CreateDirectory(_root);

        public string DbPath => Path.Combine(_root, "test.db");

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); }
            catch { /* best effort cleanup */ }
        }
    }
}
