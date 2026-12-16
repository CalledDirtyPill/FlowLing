using FlowLing.Core.Engines;
using FlowLing.Core.Models;
using Newtonsoft.Json;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;

namespace FlowLing.Core.Services;

public class TranslateService : IDisposable
{
    private static readonly object DiagnosticWriteLock = new();
    private readonly Dictionary<string, ITranslateEngine> _engines = new();
    private readonly object _usageBreakdownLock = new();
    private readonly Dictionary<(string providerId, string modelId, TranslationMode mode), MutableTokenUsage>
        _usageBreakdown = new();
    private TranslationDiagnosticsOptions _diagnosticsOptions;
    private long _firstAttemptSuccessCount;
    private long _correctionAttemptCount;
    private long _correctionSuccessCount;
    private long _finalFailureCount;
    private long _inputTokenCount;
    private long _outputTokenCount;
    private long _cachedInputTokenCount;
    private long _totalTokenCount;
    private long _missingUsageCount;

    public string DefaultEngineId { get; private set; } = "";

    public TranslateService() : this(null)
    {
    }

    public TranslateService(TranslationDiagnosticsOptions? diagnosticsOptions)
    {
        _diagnosticsOptions = diagnosticsOptions ?? TranslationDiagnosticsOptions.Disabled();
    }

    public void UpdateDiagnosticsOptions(TranslationDiagnosticsOptions diagnosticsOptions)
    {
        _diagnosticsOptions = diagnosticsOptions;
    }

    public void RegisterEngine(ITranslateEngine engine)
    {
        if (_engines.TryGetValue(engine.ProviderId, out var existing) &&
            !ReferenceEquals(existing, engine))
        {
            existing.Dispose();
        }

        _engines[engine.ProviderId] = engine;
        if (string.IsNullOrEmpty(DefaultEngineId))
            DefaultEngineId = engine.ProviderId;
    }

    public void SetDefaultEngine(string engineId)
    {
        if (!_engines.ContainsKey(engineId))
            throw new ArgumentException($"Engine '{engineId}' is not registered.");
        DefaultEngineId = engineId;
    }

    public IReadOnlyList<ITranslateEngine> GetRegisteredEngines()
    {
        return _engines.Values.ToList().AsReadOnly();
    }

    public void RetainOnlyEngines(IEnumerable<string> providerIds)
    {
        var retained = providerIds.ToHashSet(StringComparer.Ordinal);
        foreach (var id in _engines.Keys.ToList())
        {
            if (retained.Contains(id))
                continue;

            _engines[id].Dispose();
            _engines.Remove(id);
        }

        if (!_engines.ContainsKey(DefaultEngineId))
            DefaultEngineId = _engines.Keys.FirstOrDefault() ?? "";
    }

    public ITranslateEngine? GetDefaultEngine()
    {
        return _engines.TryGetValue(DefaultEngineId, out var engine) ? engine : null;
    }

    public Task<string> Translate(
        string text,
        string systemPrompt,
        CancellationToken ct,
        string? engineId = null)
    {
        var targetLanguage = MatchPromptField(systemPrompt, "TARGET_LANGUAGE");
        var sourceLanguageHint = MatchPromptField(systemPrompt, "SOURCE_LANGUAGE_DETECTED");
        return Translate(
            new TranslationRequest(
                text,
                sourceLanguageHint,
                targetLanguage,
                systemPrompt),
            ct,
            engineId);
    }

    public async Task<string> Translate(
        TranslationRequest request,
        CancellationToken ct,
        string? engineId = null)
    {
        return (await TranslateWithOutcome(request, ct, engineId)).Text;
    }

    /// <summary>
    /// Explains the request's text (<see cref="TranslationMode.Explain"/>). Engines that can stream report
    /// each step through <paramref name="onProgress"/> as the answer arrives; others report once at the end.
    /// Unlike translation there is no correction retry: the text is already on screen while it streams, and
    /// an explanation has no "unchanged source" failure to correct. An empty answer throws.
    /// </summary>
    public async Task<ExplainSnapshot> ExplainAsync(
        TranslationRequest request,
        Action<ExplainSnapshot>? onProgress,
        CancellationToken ct,
        string? engineId = null)
    {
        var id = engineId ?? DefaultEngineId;
        if (!_engines.TryGetValue(id, out var engine))
            throw new ArgumentException($"Engine '{id}' is not registered.");

        var raw = new System.Text.StringBuilder();
        if (engine is IStreamingTranslateEngine streaming)
        {
            var response = await streaming.TranslateStreaming(request, delta =>
            {
                raw.Append(delta);
                onProgress?.Invoke(ExplainStreamParser.Parse(raw.ToString()));
            }, ct);
            RecordUsage(engine.ProviderId, engine.ModelId, request.Mode, response.Usage);
        }
        else
        {
            var response = await engine.Translate(request, ct);
            RecordUsage(engine.ProviderId, engine.ModelId, request.Mode, response.Usage);
            raw.Append(response.Content);
        }

        var result = ExplainStreamParser.Parse(raw.ToString());
        if (string.IsNullOrWhiteSpace(result.Text))
            throw new TranslationValidationException(
                TranslationValidationFailureCode.EmptyTranslation,
                TranslationValidationFailureCode.EmptyTranslation);

        result = result with { Kind = result.Kind ?? ExplainKind.Other, Text = result.Text.Trim() };
        onProgress?.Invoke(result);
        return result;
    }

    /// <summary>
    /// Like <see cref="Translate(TranslationRequest, CancellationToken, string?)"/>. With
    /// <paramref name="allowUnverified"/>, output that only fails the heuristic checks (unchanged, too similar,
    /// wrong script) after correction is returned with a warning instead of throwing: a selection that is
    /// mixed-language, already in the target language or code often has no "proper" translation, and for the
    /// ball's quick popup an error helps less than the model's answer. Callers opt in explicitly; everything
    /// else (main panel, comparison) stays strict.
    /// <para>With <paramref name="onProgress"/>, an engine that can stream reports the translation while it is
    /// written. The checks still run on the complete answer, so a reported text may be replaced: a report with
    /// <see cref="TranslationProgress.IsRetry"/> and no text says that the second attempt starts.</para>
    /// </summary>
    public async Task<TranslationOutcome> TranslateWithOutcome(
        TranslationRequest request,
        CancellationToken ct,
        string? engineId = null,
        bool allowUnverified = false,
        Action<TranslationProgress>? onProgress = null)
    {
        var id = engineId ?? DefaultEngineId;
        if (!_engines.TryGetValue(id, out var engine))
            throw new ArgumentException($"Engine '{id}' is not registered.");

        var tokenLimit = engine.OutputTokenLimit is > 0 and var configured
            ? configured
            : TranslationTokenBudget.DefaultLimit;
        var tokenBudget = Math.Min(
            request.MaxOutputTokens ?? TranslationTokenBudget.Calculate(request.SourceText), tokenLimit);
        var correctionBudget = (int)Math.Min(tokenBudget * 2L, tokenLimit);
        request = request with { MaxOutputTokens = tokenBudget };

        var text = request.SourceText;
        var targetLanguage = request.TargetLanguage;
        var alternateLanguage = request.AlternateTargetLanguage;
        var systemPrompt = request.SystemPrompt;
        var diagnosticAttempts = new List<TranslationDiagnosticAttempt>();
        var initialRequest = request with
        {
            Attempt = TranslationAttempt.Initial,
            PreviousOutput = null,
            ValidationFailureCode = null
        };
        var initialResponse = await RequestAsync(engine, initialRequest, onProgress, ct);
        RecordUsage(engine.ProviderId, engine.ModelId, request.Mode, initialResponse.Usage);
        var rawOutput = initialResponse.Content;
        var parsed = StructuredTranslationOutput.Analyze(rawOutput);
        var validation = Validate(text, targetLanguage, alternateLanguage, parsed, initialResponse.FinishReason);
        diagnosticAttempts.Add(new TranslationDiagnosticAttempt(
            "initial", rawOutput, parsed, validation, initialResponse.Usage, initialResponse.FinishReason));

        if (validation.IsValid)
        {
            Interlocked.Increment(ref _firstAttemptSuccessCount);
        }
        else if (allowUnverified && IsUsableDespite(parsed, validation))
        {
            // Content heuristics only: a second request rarely changes the answer for mixed-language text,
            // code or names, so the quick popup shows this one with a notice instead of paying for a retry.
            return Finish(engine, request, systemPrompt, diagnosticAttempts, parsed, validation.FailureCode);
        }
        else if (validation.FailureCode == TranslationValidationFailureCode.OutputTruncated &&
                 correctionBudget <= tokenBudget)
        {
            // Already at the limit: asking again would cost the same wait and stop at the same place.
            if (allowUnverified && PartialTranslation(rawOutput) is { } partial)
                return Finish(engine, request, systemPrompt, diagnosticAttempts, partial, validation.FailureCode);

            Interlocked.Increment(ref _finalFailureCount);
            throw new TranslationValidationException(validation.FailureCode, validation.FailureCode);
        }
        else
        {
            Interlocked.Increment(ref _correctionAttemptCount);
            ct.ThrowIfCancellationRequested();
            var correctionPrompt = TranslationProtocol.BuildCorrectionPrompt(systemPrompt, validation.FailureCode, request);
            var correctionRequest = request with
            {
                SystemPrompt = correctionPrompt,
                Attempt = TranslationAttempt.Correction,
                PreviousOutput = null,
                ValidationFailureCode = validation.FailureCode,
                MaxOutputTokens = correctionBudget
            };
            onProgress?.Invoke(new TranslationProgress("", IsRetry: true));
            var correctedResponse = await RequestAsync(engine, correctionRequest, onProgress, ct);
            RecordUsage(engine.ProviderId, engine.ModelId, request.Mode, correctedResponse.Usage);
            var correctedRawOutput = correctedResponse.Content;
            var correctedParsed = StructuredTranslationOutput.Analyze(correctedRawOutput);
            var correctedValidation = Validate(
                text, targetLanguage, alternateLanguage, correctedParsed, correctedResponse.FinishReason);
            diagnosticAttempts.Add(new TranslationDiagnosticAttempt(
                "correction", correctedRawOutput, correctedParsed, correctedValidation,
                correctedResponse.Usage, correctedResponse.FinishReason));

            if (!correctedValidation.IsValid)
            {
                if (allowUnverified)
                {
                    if (IsUsableDespite(correctedParsed, correctedValidation))
                        return Finish(engine, request, correctionPrompt, diagnosticAttempts,
                            correctedParsed, correctedValidation.FailureCode);
                    if (IsUsableDespite(parsed, validation))
                        return Finish(engine, request, correctionPrompt, diagnosticAttempts,
                            parsed, validation.FailureCode);
                    if (correctedValidation.FailureCode == TranslationValidationFailureCode.OutputTruncated &&
                        PartialTranslation(correctedRawOutput) is { } partial)
                        return Finish(engine, request, correctionPrompt, diagnosticAttempts,
                            partial, correctedValidation.FailureCode);
                }

                Interlocked.Increment(ref _finalFailureCount);
                ErrorLogger.Trace(
                    $"Translation rejected [{engine.ProviderId}/{engine.ModelId}, {request.Mode}]: " +
                    $"initial={validation.FailureCode}, correction={correctedValidation.FailureCode}");
                WriteLlmOutputDiagnosticIfEnabled(
                    engine.ProviderId,
                    engine.ModelId,
                    request.Mode,
                    text,
                    correctionPrompt,
                    diagnosticAttempts,
                    "");

                throw new TranslationValidationException(
                    validation.FailureCode,
                    correctedValidation.FailureCode);
            }

            Interlocked.Increment(ref _correctionSuccessCount);
            parsed = correctedParsed;
            systemPrompt = correctionPrompt;
        }

        return Finish(engine, request, systemPrompt, diagnosticAttempts, parsed, TranslationValidationFailureCode.None);
    }

    private static async Task<TranslationEngineResponse> RequestAsync(
        ITranslateEngine engine,
        TranslationRequest request,
        Action<TranslationProgress>? onProgress,
        CancellationToken ct)
    {
        if (onProgress is null || engine is not IStreamingTranslateEngine streaming)
            return await engine.Translate(request, ct);

        var raw = new System.Text.StringBuilder();
        return await streaming.TranslateStreaming(request, delta =>
        {
            raw.Append(delta);
            // Same {"kind","text"} shape as an explanation.
            var text = ExplainStreamParser.Parse(raw.ToString()).Text;
            if (text.Length > 0)
                onProgress(new TranslationProgress(text, request.Attempt == TranslationAttempt.Correction));
        }, ct);
    }

    /// <summary>What an answer cut off by the token limit contains so far; null if that is nothing.</summary>
    private static StructuredTranslationParseResult? PartialTranslation(string rawOutput)
    {
        var text = ExplainStreamParser.Parse(rawOutput).Text.Trim();
        return text.Length == 0
            ? null
            : new StructuredTranslationParseResult(text, "", "", StructuredTranslationParseKind.PlainTextFallback);
    }

    private static TranslationValidationResult Validate(
        string text,
        string targetLanguage,
        string alternateLanguage,
        StructuredTranslationParseResult parsed,
        string? finishReason)
    {
        return IsLengthTruncated(finishReason)
            ? TranslationValidationResult.Failure(
                TranslationValidationFailureCode.OutputTruncated,
                "The model output was truncated by its token limit.")
            : TranslationResultValidator.Validate(text, targetLanguage, parsed, alternateLanguage);
    }

    private TranslationOutcome Finish(
        ITranslateEngine engine,
        TranslationRequest request,
        string systemPrompt,
        List<TranslationDiagnosticAttempt> diagnosticAttempts,
        StructuredTranslationParseResult parsed,
        TranslationValidationFailureCode warning)
    {
        var output = StripWrappingQuotes(parsed.Translation, request.SourceText);
        WriteLlmOutputDiagnosticIfEnabled(
            engine.ProviderId,
            engine.ModelId,
            request.Mode,
            request.SourceText,
            systemPrompt,
            diagnosticAttempts,
            output);

        var kind = parsed.Kind == TranslationResultKind.Untranslatable &&
                   TranslationResultValidator.IsSourceUnchanged(request.SourceText, output)
            ? TranslationResultKind.Untranslatable
            : TranslationResultKind.Translation;
        return new TranslationOutcome(output, warning, kind);
    }

    /// <summary>Failures that judge the content heuristically, as opposed to missing or broken output.</summary>
    internal static bool IsSoftValidationFailure(TranslationValidationFailureCode code) => code is
        TranslationValidationFailureCode.UnchangedSource or
        TranslationValidationFailureCode.SuspiciouslySimilar or
        TranslationValidationFailureCode.UntranslatedContent or
        TranslationValidationFailureCode.TargetScriptMissing or
        TranslationValidationFailureCode.TargetMetadataMismatch;

    private static bool IsUsableDespite(StructuredTranslationParseResult parsed, TranslationValidationResult validation) =>
        IsSoftValidationFailure(validation.FailureCode) &&
        parsed.ParseKind != StructuredTranslationParseKind.Invalid &&
        !string.IsNullOrWhiteSpace(parsed.Translation);

    public TranslationMetricsSnapshot GetMetricsSnapshot()
    {
        IReadOnlyList<TranslationUsageBreakdown> usageBreakdown;
        lock (_usageBreakdownLock)
        {
            usageBreakdown = _usageBreakdown.Select(pair => new TranslationUsageBreakdown(
                pair.Key.providerId,
                pair.Key.modelId,
                pair.Key.mode,
                pair.Value.InputTokens,
                pair.Value.OutputTokens,
                pair.Value.CachedInputTokens,
                pair.Value.TotalTokens,
                pair.Value.MissingUsageCount)).ToList();
        }

        return new TranslationMetricsSnapshot(
            Interlocked.Read(ref _firstAttemptSuccessCount),
            Interlocked.Read(ref _correctionAttemptCount),
            Interlocked.Read(ref _correctionSuccessCount),
            Interlocked.Read(ref _finalFailureCount),
            Interlocked.Read(ref _inputTokenCount),
            Interlocked.Read(ref _outputTokenCount),
            Interlocked.Read(ref _cachedInputTokenCount),
            Interlocked.Read(ref _totalTokenCount),
            Interlocked.Read(ref _missingUsageCount),
            usageBreakdown);
    }

    private void RecordUsage(
        string providerId,
        string modelId,
        TranslationMode mode,
        TokenUsage? usage)
    {
        if (usage == null)
        {
            Interlocked.Increment(ref _missingUsageCount);
        }
        else
        {
            Interlocked.Add(ref _inputTokenCount, usage.InputTokens);
            Interlocked.Add(ref _outputTokenCount, usage.OutputTokens);
            Interlocked.Add(ref _cachedInputTokenCount, usage.CachedInputTokens);
            Interlocked.Add(ref _totalTokenCount, usage.TotalTokens);
        }

        lock (_usageBreakdownLock)
        {
            var key = (providerId, modelId, mode);
            if (!_usageBreakdown.TryGetValue(key, out var breakdown))
            {
                breakdown = new MutableTokenUsage();
                _usageBreakdown[key] = breakdown;
            }

            if (usage == null)
            {
                breakdown.MissingUsageCount++;
            }
            else
            {
                breakdown.InputTokens += usage.InputTokens;
                breakdown.OutputTokens += usage.OutputTokens;
                breakdown.CachedInputTokens += usage.CachedInputTokens;
                breakdown.TotalTokens += usage.TotalTokens;
            }
        }
    }

    private static bool IsLengthTruncated(string? finishReason)
    {
        return string.Equals(finishReason, "length", StringComparison.OrdinalIgnoreCase);
    }

    public async Task CompareAsync(
        ComparisonSession session,
        TranslationRequest baseRequest,
        CancellationToken ct = default)
    {
        session.LastRunAt = DateTimeOffset.Now;

        var tasks = session.Slots.Select(async slot =>
        {
            slot.State = ComparisonSlotState.Translating;
            var sw = Stopwatch.StartNew();
            try
            {
                if (string.IsNullOrEmpty(slot.EngineId) || !_engines.TryGetValue(slot.EngineId!, out var engine))
                {
                    slot.State = ComparisonSlotState.Error;
                    slot.ErrorMessage = "Engine not found";
                    ErrorLogger.Trace($"CompareAsync: EngineId '{slot.EngineId ?? "(null)"}' not found");
                    return;
                }

                slot.EngineName = engine.Name;
                slot.ModelId = engine.ModelId;

                ErrorLogger.Trace($"CompareAsync: calling {engine.Name} ({engine.ModelId})");
                slot.TranslatedText = await Translate(baseRequest, ct, slot.EngineId);
                slot.State = ComparisonSlotState.Completed;
                ErrorLogger.Trace($"CompareAsync: {engine.Name} completed, result length={slot.TranslatedText?.Length ?? 0}");
            }
            catch (OperationCanceledException)
            {
                slot.State = ComparisonSlotState.Error;
                slot.ErrorMessage = "Cancelled";
                ErrorLogger.Trace($"CompareAsync: {slot.EngineId} cancelled");
            }
            catch (Exception ex)
            {
                slot.State = ComparisonSlotState.Error;
                slot.ErrorMessage = ex is TranslationValidationException invalid ? invalid.MessageCode : ex.Message;
                ErrorLogger.Log(ex, $"CompareAsync slot '{slot.EngineId}'");
            }
            finally
            {
                sw.Stop();
                slot.ElapsedMs = sw.ElapsedMilliseconds;
            }
        });

        await Task.WhenAll(tasks);
    }

    public async Task RetrySlotAsync(
        ComparisonSlot slot,
        TranslationRequest baseRequest,
        CancellationToken ct = default)
    {
        slot.State = ComparisonSlotState.Translating;
        var sw = Stopwatch.StartNew();
        try
        {
            if (!_engines.TryGetValue(slot.EngineId, out _))
            {
                slot.State = ComparisonSlotState.Error;
                slot.ErrorMessage = "Engine not found";
                return;
            }

            slot.TranslatedText = await Translate(baseRequest, ct, slot.EngineId);
            slot.State = ComparisonSlotState.Completed;
        }
        catch (OperationCanceledException)
        {
            slot.State = ComparisonSlotState.Error;
            slot.ErrorMessage = "Cancelled";
        }
        catch (Exception ex)
        {
            slot.State = ComparisonSlotState.Error;
            slot.ErrorMessage = ex is TranslationValidationException invalid ? invalid.MessageCode : ex.Message;
        }
        finally
        {
            sw.Stop();
            slot.ElapsedMs = sw.ElapsedMilliseconds;
        }
    }

    public void Dispose()
    {
        foreach (var engine in _engines.Values)
            engine.Dispose();

        _engines.Clear();
        DefaultEngineId = "";
    }

    internal static string StripWrappingQuotes(string translated, string original)
    {
        var trimmed = translated.Trim();
        if (trimmed.Length < 2)
            return translated;

        if (IsWrappedInQuotes(original.Trim()))
            return translated;

        var first = trimmed[0];
        var last = trimmed[^1];
        if (!IsMatchingQuotePair(first, last))
            return translated;

        return trimmed[1..^1].Trim();
    }

    private static bool IsWrappedInQuotes(string text)
    {
        return text.Length >= 2 && IsMatchingQuotePair(text[0], text[^1]);
    }

    private static bool IsMatchingQuotePair(char first, char last)
    {
        return (first, last) switch
        {
            ('"', '"') => true,
            ('\'', '\'') => true,
            ('“', '”') => true,
            ('‘', '’') => true,
            ('「', '」') => true,
            ('『', '』') => true,
            ('《', '》') => true,
            _ => false
        };
    }

    private void WriteLlmOutputDiagnosticIfEnabled(
        string engineId,
        string modelId,
        TranslationMode mode,
        string sourceText,
        string systemPrompt,
        IReadOnlyList<TranslationDiagnosticAttempt> attempts,
        string finalOutput)
    {
        if (!_diagnosticsOptions.LlmOutputEnabled)
            return;

        try
        {
            Directory.CreateDirectory(_diagnosticsOptions.DirectoryPath);
            var path = Path.Combine(_diagnosticsOptions.DirectoryPath, "llm-output-latest.json");
            var lastAttempt = attempts[^1];
            var parsed = lastAttempt.Parsed;
            var diagnostic = new
            {
                timestamp = DateTimeOffset.UtcNow,
                engineId,
                modelId,
                mode = mode switch { TranslationMode.Quick => "quick", TranslationMode.SourceSync => "sync", TranslationMode.Explain => "explain", _ => "fine" },
                sourceText,
                systemPrompt,
                rawOutput = lastAttempt.RawOutput,
                parsedOutput = parsed.Translation,
                finalOutput,
                parsedAsJson = parsed.ParsedAsJson,
                translationFieldFound = parsed.TranslationFieldFound,
                targetLanguage = MatchPromptField(systemPrompt, "TARGET_LANGUAGE"),
                sourceLanguageDetected = MatchPromptField(systemPrompt, "SOURCE_LANGUAGE_DETECTED"),
                attempts = attempts.Select(attempt => new
                {
                    attempt = attempt.Attempt,
                    rawOutput = attempt.RawOutput,
                    parseKind = attempt.Parsed.ParseKind.ToString(),
                    parsedOutput = attempt.Parsed.Translation,
                    sourceLanguage = attempt.Parsed.SourceLanguage,
                    targetLanguage = attempt.Parsed.TargetLanguage,
                    validationFailureCode = attempt.Validation.IsValid
                        ? null
                        : attempt.Validation.FailureCode.ToString(),
                    similarity = attempt.Validation.Similarity,
                    targetScriptRatio = attempt.Validation.TargetScriptRatio,
                    finishReason = attempt.FinishReason,
                    usage = attempt.Usage == null ? null : new
                    {
                        inputTokens = attempt.Usage.InputTokens,
                        outputTokens = attempt.Usage.OutputTokens,
                        cachedInputTokens = attempt.Usage.CachedInputTokens,
                        totalTokens = attempt.Usage.TotalTokens
                    }
                })
            };

            WriteDiagnosticFileAtomically(
                path,
                JsonConvert.SerializeObject(diagnostic, Formatting.Indented));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"[FlowLing] Failed to write LLM diagnostic: {ex.Message}");
        }
    }

    internal static void WriteDiagnosticFileAtomically(string path, string content)
    {
        lock (DiagnosticWriteLock)
        {
            var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, content);
                File.Move(tempPath, path, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }
    }

    private static string MatchPromptField(string systemPrompt, string fieldName)
    {
        var match = Regex.Match(
            systemPrompt,
            $"^{Regex.Escape(fieldName)}:\\s*(?<value>.+)$",
            RegexOptions.Multiline);

        return match.Success ? match.Groups["value"].Value.Trim() : "";
    }

    private sealed record TranslationDiagnosticAttempt(
        string Attempt,
        string RawOutput,
        StructuredTranslationParseResult Parsed,
        TranslationValidationResult Validation,
        TokenUsage? Usage,
        string? FinishReason);

    private sealed class MutableTokenUsage
    {
        public long InputTokens { get; set; }
        public long OutputTokens { get; set; }
        public long CachedInputTokens { get; set; }
        public long TotalTokens { get; set; }
        public long MissingUsageCount { get; set; }
    }
}

public class TranslationDiagnosticsOptions
{
    public bool LlmOutputEnabled { get; set; }
    public string DirectoryPath { get; set; } = GetDefaultDirectoryPath();

    public static TranslationDiagnosticsOptions Disabled()
    {
        return new TranslationDiagnosticsOptions();
    }

    public static string GetDefaultDirectoryPath()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "FlowLing", "diagnostics");
    }
}

public sealed record TranslationMetricsSnapshot(
    long FirstAttemptSuccessCount,
    long CorrectionAttemptCount,
    long CorrectionSuccessCount,
    long FinalFailureCount,
    long InputTokenCount,
    long OutputTokenCount,
    long CachedInputTokenCount,
    long TotalTokenCount,
    long MissingUsageCount,
    IReadOnlyList<TranslationUsageBreakdown> UsageBreakdown);

public sealed record TranslationUsageBreakdown(
    string ProviderId,
    string ModelId,
    TranslationMode Mode,
    long InputTokenCount,
    long OutputTokenCount,
    long CachedInputTokenCount,
    long TotalTokenCount,
    long MissingUsageCount);
