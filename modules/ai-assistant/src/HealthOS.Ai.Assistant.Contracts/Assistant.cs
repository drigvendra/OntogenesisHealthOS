namespace HealthOS.Ai.Assistant.Contracts;

public static class AiDraftStatus
{
    public const string Draft = "draft";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
}

/// <summary>A passage the answer is based on. <see cref="Available"/> and <see cref="Superseded"/> are re-checked whenever a draft is shown.</summary>
public sealed record AiCitation(int Number, Guid DocumentId, int DocumentVersion, string Title, string Excerpt, bool Available = true, bool Superseded = false);

public sealed record AiDraftDto(
    Guid Id, string Capability, string PromptId, string PromptVersion, string Provider, string ModelId, string Question, string Output, bool Refused,
    IReadOnlyList<AiCitation> Citations, int ExcludedSources, string Status, DateTimeOffset CreatedAt, Guid CreatedBy,
    DateTimeOffset? ReviewedAt, Guid? ReviewedBy, string? ReviewNote);

/// <summary>
/// Result of asking the assistant. <c>Mode</c> is "draft" (an AI answer stored for review) or "sources-only"
/// (AI unavailable, over budget or invalid output: matching passages are returned so work can continue).
/// </summary>
public sealed record AskResult(string Mode, string? Reason, AiDraftDto? Draft, IReadOnlyList<AiCitation> Sources);

public static class AiFallbackReasons
{
    public const string Unavailable = "AI_UNAVAILABLE";
    public const string BudgetExceeded = "AI_BUDGET_EXCEEDED";
    public const string InvalidOutput = "AI_OUTPUT_INVALID";
}
