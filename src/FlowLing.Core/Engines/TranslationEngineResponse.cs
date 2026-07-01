namespace FlowLing.Core.Engines;

public sealed record TranslationEngineResponse(
    string Content,
    TokenUsage? Usage = null,
    string? FinishReason = null);

public sealed record TokenUsage(
    long InputTokens,
    long OutputTokens,
    long CachedInputTokens,
    long TotalTokens);
