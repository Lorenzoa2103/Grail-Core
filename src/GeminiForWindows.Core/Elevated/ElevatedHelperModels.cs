namespace GeminiForWindows.Core.Elevated;

/// <summary>Closed set of operations the elevated helper will ever perform. No shell, no free parameters.</summary>
public enum ElevatedOperation
{
    GetServiceStatus,
    RestartService,
    FlushDnsCache
}

public sealed record ElevatedServiceDefinition(string Id, string ServiceName, string DisplayName);

public enum ElevatedOperationOutcome
{
    Succeeded,
    BlockedKillSwitch,
    BlockedConfirmationDenied,
    BlockedNoConfirmationHandler,
    BlockedUnknownOperation,
    BlockedUnknownService,
    BlockedInvalidRequest,
    FailedHelperUnavailable,
    FailedTimeout,
    Failed
}

public sealed record ElevatedOperationResult(
    bool IsSuccess,
    ElevatedOperationOutcome Outcome,
    string Operation,
    string? ServiceId,
    string? ServiceStatus,
    string Message);

/// <summary>Wire request: exactly these fields, validated helper-side as untrusted input.</summary>
public sealed record ElevatedHelperRequest(string RequestId, string Operation, string? ServiceId);

public sealed record ElevatedHelperResponse(
    string RequestId,
    bool IsSuccess,
    string Outcome,
    string? ServiceStatus,
    string Message);

public sealed record ElevatedAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    string TriggerSource,
    string? ServiceId,
    string Outcome,
    string Summary);
