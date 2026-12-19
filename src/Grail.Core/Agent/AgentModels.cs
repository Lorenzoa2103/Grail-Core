namespace Grail.Core.Agent;

public static class AgentDefaults
{
    public const int DefaultMaxSteps = 12;
    public const int MinMaxSteps = 1;
    public const int MaxMaxSteps = 50;

    public const int DefaultTotalTimeoutSeconds = 180;
    public const int MinTotalTimeoutSeconds = 5;
    public const int MaxTotalTimeoutSeconds = 900;

    public const int DefaultProgressiveDiscoveryThreshold = 8;
    public const string DiscoverToolsName = "discover_tools";
    public const string RunSubagentsToolName = "run_subagents";

    public const int DefaultMaxParallelSubagents = 3;
    public const int MinMaxParallelSubagents = 1;
    public const int MaxMaxParallelSubagents = 8;

    public const int DefaultSubagentMaxSteps = 6;
    public const int MinSubagentMaxSteps = 1;
    public const int MaxSubagentMaxSteps = 20;

    public const int DefaultSubagentTimeoutSeconds = 60;
    public const int MinSubagentTimeoutSeconds = 5;
    public const int MaxSubagentTimeoutSeconds = 300;
    public const int MaxSubagentsPerBatch = 12;

    public const string AgentLoopSystemGuidance =
        "Quando una richiesta richiede più operazioni sul PC, lavora come un agente multi-passo: " +
        "pianifica brevemente, esegui gli strumenti in sequenza, osserva ogni risultato, " +
        "se uno strumento restituisce errore o viene rifiutato prova un'alternativa sicura o adattati senza ripetere all'infinito, " +
        "e verifica l'esito finale prima di rispondere in modo chiaro con cosa è stato fatto e cosa no.";

    public const string PlanModeSystemGuidance =
        "PLAN MODE ATTIVO (SOLA LETTURA). " +
        "Puoi usare SOLO strumenti di sola lettura per raccogliere informazioni. " +
        "NON eseguire modifiche, scritture, chiusure di processi o cambiamenti di impostazioni. " +
        "Al termine dell'analisi, presenta all'utente un piano chiaro e numerato con: " +
        "1) obiettivo, 2) passi proposti in ordine (specificando cosa verrà letto o modificato), 3) eventuali rischi o blocchi di sicurezza. " +
        "L'utente sceglierà se Approvare, Modificare o Annullare il piano.";

    public const string ProgressiveDiscoveryGuidance =
        "Per mantenere il contesto leggero, al momento sono caricati solo gli strumenti principali. " +
        "Se ti serve uno strumento di un'altra categoria (es. impostazioni, snapshot, alimentazione, app, codice, interfaccia grafica, processi, mcp), " +
        "chiama prima `discover_tools` con la categoria o una parola chiave: gli strumenti trovati diventeranno subito disponibili nel passo successivo.";

    public const string SubagentSystemGuidance =
        "Per sotto-compiti davvero indipendenti (es. controllare due aree diverse in parallelo), puoi usare `run_subagents` " +
        "con un elenco di task chiari e autoconclusivi. Ogni subagente ha contesto proprio e tetti propri e non può creare altri subagenti. " +
        "Quando rientrano i risultati, verificali sempre e sintetizzali tu per l'utente.";

    public const string SubagentWorkerGuidance =
        "Sei un subagente temporaneo di Grail incaricato di un singolo sotto-compito specifico. " +
        "Resta focalizzato sull'obiettivo assegnato, rispetta policy e blocchi sensibili, non puoi creare altri subagenti, " +
        "e restituisci un riepilogo conciso, verificato e fattuale all'agente principale.";
}

public sealed record AgentSettings(
    int MaxSteps = AgentDefaults.DefaultMaxSteps,
    int TotalTimeoutSeconds = AgentDefaults.DefaultTotalTimeoutSeconds,
    bool AutoPlanForComplex = true,
    bool ProgressiveToolDiscoveryEnabled = true,
    int ProgressiveDiscoveryThreshold = AgentDefaults.DefaultProgressiveDiscoveryThreshold,
    bool SubagentsEnabled = true,
    int MaxParallelSubagents = AgentDefaults.DefaultMaxParallelSubagents,
    int SubagentMaxSteps = AgentDefaults.DefaultSubagentMaxSteps,
    int SubagentTimeoutSeconds = AgentDefaults.DefaultSubagentTimeoutSeconds)
{
    public static readonly AgentSettings Default = new();

    public AgentSettings Normalize() => new(
        MaxSteps: Math.Clamp(MaxSteps, AgentDefaults.MinMaxSteps, AgentDefaults.MaxMaxSteps),
        TotalTimeoutSeconds: Math.Clamp(TotalTimeoutSeconds, AgentDefaults.MinTotalTimeoutSeconds, AgentDefaults.MaxTotalTimeoutSeconds),
        AutoPlanForComplex: AutoPlanForComplex,
        ProgressiveToolDiscoveryEnabled: ProgressiveToolDiscoveryEnabled,
        ProgressiveDiscoveryThreshold: Math.Clamp(ProgressiveDiscoveryThreshold, 1, 100),
        SubagentsEnabled: SubagentsEnabled,
        MaxParallelSubagents: Math.Clamp(MaxParallelSubagents, AgentDefaults.MinMaxParallelSubagents, AgentDefaults.MaxMaxParallelSubagents),
        SubagentMaxSteps: Math.Clamp(SubagentMaxSteps, AgentDefaults.MinSubagentMaxSteps, AgentDefaults.MaxSubagentMaxSteps),
        SubagentTimeoutSeconds: Math.Clamp(SubagentTimeoutSeconds, AgentDefaults.MinSubagentTimeoutSeconds, AgentDefaults.MaxSubagentTimeoutSeconds));

    public TimeSpan TotalTimeout => TimeSpan.FromSeconds(Math.Clamp(
        TotalTimeoutSeconds,
        AgentDefaults.MinTotalTimeoutSeconds,
        AgentDefaults.MaxTotalTimeoutSeconds));
}

public enum AgentRunMode
{
    Normal,
    PlanModeReadOnly,
    PlanApprovedExecution
}

public enum AgentRunStatus
{
    Running,
    AwaitingPlanApproval,
    Completed,
    MaxStepsReached,
    TimedOut,
    CancelledByUser,
    BlockedKillSwitch,
    Failed
}

public enum AgentStepStatus
{
    Running,
    Succeeded,
    Failed,
    Denied,
    BlockedPlanMode,
    Cancelled,
    BlockedKillSwitch
}

public sealed record AgentStepRecord(
    int StepIndex,
    string ToolName,
    string RedactedTarget,
    AgentStepStatus Status,
    long DurationMs,
    string OutcomeSummary,
    bool IsUndoable = false);

public sealed record AgentRunSummary(
    IReadOnlyList<string> DoneItems,
    IReadOnlyList<string> NotDoneItems,
    string Headline);

public sealed record AgentPendingPlan(
    string PlanId,
    string ConversationId,
    string OriginalUserMessage,
    string PlanText,
    DateTimeOffset CreatedUtc,
    string ReasonSummary,
    // Task 77: skill da slash da ricaricare anche in approvazione/modifica piano.
    string? ExplicitSkillSlug = null);

public enum SubagentStatus
{
    Queued,
    Running,
    Completed,
    MaxStepsReached,
    TimedOut,
    Cancelled,
    BlockedKillSwitch,
    Failed
}

public sealed record SubagentCardRecord(
    string SubagentId,
    string Title,
    SubagentStatus Status,
    int StepCount,
    int MaxSteps,
    long ElapsedMs,
    string Summary,
    string? LastToolName = null);

public sealed record AgentRunSnapshot(
    string RunId,
    string ConversationId,
    AgentRunMode Mode,
    AgentRunStatus Status,
    int StepCount,
    int MaxSteps,
    long ElapsedMs,
    IReadOnlyList<AgentStepRecord> Steps,
    AgentRunSummary? Summary = null,
    AgentPendingPlan? PendingPlan = null,
    string? UndoGroupId = null,
    bool CanUndo = false,
    string? StatusMessage = null,
    IReadOnlyList<SubagentCardRecord>? Subagents = null);

public sealed record ChatSendOptions(
    bool? PlanModeOverride = null,
    int? MaxStepsOverride = null,
    TimeSpan? TotalTimeoutOverride = null,
    bool SkipAutoPlan = false,
    string TriggerSource = "chat",
    bool IsRemoteExecution = false,
    bool IsAwayExecution = false,
    // Task 77: skill invocata esplicitamente con slash; Grail ne carica le istruzioni
    // complete nel prompt senza dipendere dalla scelta del modello di chiamare load_skill.
    string? ExplicitSkillSlug = null);

public sealed record AgentAuditEntry(
    long Id,
    DateTimeOffset TimestampUtc,
    string RunId,
    string EventType,
    string Status,
    int StepCount,
    long DurationMs,
    string Summary);

public interface IAgentAuditSink
{
    void RecordAgentAudit(string runId, string eventType, string status, int stepCount, long durationMs, string summary);
}
