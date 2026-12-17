namespace Grail.Core.Skills;

public static class SkillDefaults
{
    public const string LoadSkillToolName = "load_skill";
    public const string SkillFileName = "SKILL.md";
    public const string StateFileName = "skills-state.json";
    public const int MaxSkillFileBytes = 64 * 1024;
    public const int MaxSlugLength = 64;
    public const int MaxInstructionCharsForAgent = 16_000;
}

public sealed record SkillMetadata(
    string Name,
    string Description,
    string WhenToUse);

public sealed record SkillStateRecord(
    bool IsEnabled = false,
    bool IsReviewed = false,
    string? ReviewedContentSha256 = null,
    DateTimeOffset? UpdatedUtc = null);

public sealed record SkillEntry(
    string Slug,
    string Name,
    string Description,
    string WhenToUse,
    bool IsBuiltIn,
    bool IsEnabled,
    bool IsReviewed,
    bool NeedsReview,
    bool HasSecret,
    bool IsValid,
    string ContentSha256,
    string StatusLabel,
    string StatusMessage,
    string FolderPath);

public sealed record SkillPreview(
    bool IsValid,
    string Slug,
    string Name,
    string Description,
    string WhenToUse,
    string RawContent,
    string ContentSha256,
    bool HasSecret,
    bool IsEnabled,
    bool NeedsReview,
    string? ErrorMessage = null);

public sealed record SkillOperationResult(
    bool IsSuccess,
    string Slug,
    string Message,
    SkillEntry? Entry = null);

public sealed record SkillLoadResult(
    bool IsSuccess,
    string Slug,
    string? Name = null,
    string? Instructions = null,
    string? ErrorMessage = null);

