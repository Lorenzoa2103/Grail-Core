namespace GeminiForWindows.Core.Settings;

public enum RegistryDwordState
{
    Missing,
    Dword,
    UnsupportedKind
}

public readonly record struct HkcuDwordValue(RegistryDwordState State, int Value)
{
    public static HkcuDwordValue Missing { get; } = new(RegistryDwordState.Missing, 0);

    public static HkcuDwordValue Unsupported { get; } = new(RegistryDwordState.UnsupportedKind, 0);

    public static HkcuDwordValue Of(int value) => new(RegistryDwordState.Dword, value);
}

/// <summary>
/// Per-user (HKCU) DWORD backend. There is deliberately no hive parameter: machine-wide or
/// admin-only settings (HKLM, services, policies) are out of scope and belong to the elevated helper (Task 18).
/// Sub-keys and value names only ever come from <see cref="ReversibleSettingsCatalog"/>, never from the model.
/// </summary>
public interface IHkcuDwordBackend
{
    HkcuDwordValue Read(string subKey, string valueName);

    void Write(string subKey, string valueName, int value);

    void Delete(string subKey, string valueName);

    /// <summary>Best-effort notification so the shell picks up the change (e.g. WM_SETTINGCHANGE).</summary>
    void NotifySettingChanged(string? area);
}

public sealed record ReversibleSettingOption(string Label, int Value);

public sealed record ReversibleSettingDefinition(
    string Id,
    string DisplayName,
    string SubKey,
    string ValueName,
    int DefaultWhenMissing,
    IReadOnlyList<ReversibleSettingOption> Options,
    string? BroadcastArea = null)
{
    public ReversibleSettingOption? FindOption(string? label) =>
        string.IsNullOrWhiteSpace(label)
            ? null
            : Options.FirstOrDefault(o => string.Equals(o.Label, label.Trim(), StringComparison.OrdinalIgnoreCase));

    public string LabelFor(int value) =>
        Options.FirstOrDefault(o => o.Value == value)?.Label ?? "non_standard";

    public int EffectiveValue(HkcuDwordValue raw) =>
        raw.State == RegistryDwordState.Dword ? raw.Value : DefaultWhenMissing;
}

public enum SettingsChangeStatus
{
    Pending,
    Applied,
    Failed,
    Undone
}

/// <summary>
/// Journal row written BEFORE the registry is touched: it holds the previous value needed for undo.
/// </summary>
public sealed record SettingsChangeRecord(
    string ChangeId,
    string SettingId,
    bool PreviousExisted,
    int? PreviousValue,
    int NewValue,
    SettingsChangeStatus Status,
    string TriggerSource,
    DateTimeOffset CreatedUtc,
    DateTimeOffset? UndoneUtc);

public enum SettingsOperationOutcome
{
    Applied,
    NoChange,
    Undone,
    BlockedKillSwitch,
    BlockedConfirmationDenied,
    BlockedNoConfirmationHandler,
    BlockedUnknownSetting,
    BlockedInvalidValue,
    BlockedUnsupportedExistingValue,
    BlockedChangeNotFound,
    BlockedNotUndoable,
    BlockedConflict,
    Failed
}

public sealed record SettingsOperationResult(
    bool IsSuccess,
    SettingsOperationOutcome Outcome,
    string SettingId,
    string? ChangeId,
    string Message);

public sealed record SettingCurrentState(
    ReversibleSettingDefinition Definition,
    HkcuDwordValue Raw,
    string EffectiveLabel);

public sealed record SettingsAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string Operation,
    string TriggerSource,
    string SettingId,
    string? ChangeId,
    string Outcome,
    string Summary);

