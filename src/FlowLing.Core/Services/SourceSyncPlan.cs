namespace FlowLing.Core.Services;

/// <summary>One piece of the source that has to follow an edit of its translation.</summary>
/// <param name="Source">The source text of this piece; empty when the user added new text.</param>
/// <param name="PreviousTranslation">What the piece was translated to before the edit.</param>
/// <param name="EditedTranslation">The piece of the translation as the user edited it.</param>
public sealed record SourceSyncSegment(string Source, string PreviousTranslation, string EditedTranslation);

/// <summary>A span of the updated source, as a character offset and length.</summary>
public readonly record struct SourceSyncRange(int Start, int Length);

/// <param name="Text">The updated source.</param>
/// <param name="ChangedRanges">Where the updated source differs from the old one (deletions leave no span).</param>
/// <param name="ChangeCount">Changed pieces plus deleted paragraphs.</param>
public sealed record SourceSyncResult(string Text, IReadOnlyList<SourceSyncRange> ChangedRanges, int ChangeCount);

/// <summary>
/// Works out locally which parts of the source an edited translation affects, so the model only rewrites
/// those parts instead of reproducing the whole source.
///
/// Asking a model to "change only what the edit requires" and return the full source costs output tokens
/// for every unchanged sentence, and small or local models drift: they rephrase, drop lines or translate
/// untouched parts. Here unchanged text never leaves the machine and is copied back byte for byte; deleted
/// paragraphs are removed without a request at all.
///
/// Alignment, from fine to coarse:
/// 1. Lines. Translations keep line structure, so when source and previous translation have the same number
///    of lines, line i of one corresponds to line i of the other. Lines of the edited translation are
///    diffed against the previous translation; each changed run of lines becomes one segment.
/// 2. Sentences. Inside a single changed line whose source, previous and edited text all have the same
///    number of sentences, only the changed sentences become segments.
/// 3. Whole text. When the line structure does not match, everything is one segment.
/// </summary>
public sealed class SourceSyncPlan
{
    private readonly List<Piece> _pieces;

    private SourceSyncPlan(List<Piece> pieces, string newLine, int deletionCount = 0)
    {
        _pieces = pieces;
        NewLine = newLine;
        DeletionCount = deletionCount;
        Segments = pieces.SelectMany(Flatten).ToList();

        static IEnumerable<SourceSyncSegment> Flatten(Piece piece) =>
            piece.Segment is not null ? [piece.Segment] : piece.Children.SelectMany(Flatten);
    }

    /// <summary>The pieces that need a model; the rest of the source is kept as it is.</summary>
    public IReadOnlyList<SourceSyncSegment> Segments { get; }

    /// <summary>True when the edit changed nothing that needs a model (no edit, or only deletions).</summary>
    public bool IsLocalOnly => Segments.Count == 0;

    private string NewLine { get; }

    private int DeletionCount { get; }

    public static SourceSyncPlan Create(string source, string previousTranslation, string editedTranslation)
    {
        var newLine = source.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var sourceLines = SplitLines(source);
        var previousLines = SplitLines(previousTranslation);
        var editedLines = SplitLines(editedTranslation);

        if (sourceLines.Length != previousLines.Length)
        {
            var whole = Normalize(previousTranslation) == Normalize(editedTranslation)
                ? Piece.Fixed(source)
                : Piece.Sync(new SourceSyncSegment(source, previousTranslation, editedTranslation));
            return new SourceSyncPlan([whole], newLine);
        }

        var pieces = new List<Piece>();
        var sourceIndex = 0;
        var deletions = 0;
        foreach (var hunk in DiffLines(previousLines, editedLines))
        {
            if (hunk.Unchanged)
            {
                for (var i = 0; i < hunk.OldCount; i++)
                    pieces.Add(Piece.Line(sourceLines[sourceIndex + i]));
                sourceIndex += hunk.OldCount;
                continue;
            }

            var sourcePart = sourceLines.Skip(sourceIndex).Take(hunk.OldCount).ToArray();
            var previousPart = previousLines.Skip(hunk.OldStart).Take(hunk.OldCount).ToArray();
            var editedPart = editedLines.Skip(hunk.NewStart).Take(hunk.NewCount).ToArray();
            sourceIndex += hunk.OldCount;

            // Pure deletion: drop the matching source lines, no model needed.
            if (editedPart.Length == 0)
            {
                deletions++;
                continue;
            }

            if (sourcePart.Length == 1 && editedPart.Length == 1)
            {
                pieces.Add(Piece.Line(SentencePieces(sourcePart[0], previousPart[0], editedPart[0])));
                continue;
            }

            pieces.Add(Piece.Line(Piece.Sync(new SourceSyncSegment(
                string.Join(newLine, sourcePart),
                string.Join(newLine, previousPart),
                string.Join(newLine, editedPart)))));
        }

        return new SourceSyncPlan(pieces, newLine, deletions);
    }

    /// <summary>
    /// Rebuilds the source with the model's results, given in the order of <see cref="Segments"/>, and
    /// records where it changed so the UI can mark those spans.
    /// </summary>
    public SourceSyncResult Apply(IReadOnlyList<string> results)
    {
        if (results.Count != Segments.Count)
            throw new ArgumentException($"Expected {Segments.Count} results, got {results.Count}.", nameof(results));

        var text = new System.Text.StringBuilder();
        var ranges = new List<SourceSyncRange>();
        var next = 0;

        void Render(Piece piece)
        {
            switch (piece.Kind)
            {
                case PieceKind.Fixed:
                    text.Append(piece.Text);
                    break;
                case PieceKind.Sync:
                    var result = results[next++].Trim();
                    // A piece the model left as it was (e.g. a punctuation-only edit) is not a change.
                    if (result.Length > 0 && result != piece.Segment!.Source.Trim())
                        ranges.Add(new SourceSyncRange(text.Length, result.Length));
                    text.Append(result).Append(piece.Text);
                    break;
                case PieceKind.Group:
                    piece.Children.ForEach(Render);
                    break;
            }
        }

        for (var i = 0; i < _pieces.Count; i++)
        {
            if (i > 0 && _pieces[i].IsLine)
                text.Append(NewLine);
            Render(_pieces[i]);
        }

        return new SourceSyncResult(text.ToString(), ranges, ranges.Count + DeletionCount);
    }

    /// <summary>
    /// Splits one changed line into sentences when source, previous and edited text agree on the sentence
    /// count; otherwise the whole line is one segment.
    /// </summary>
    private static Piece SentencePieces(string source, string previous, string edited)
    {
        var sourceSentences = SplitSentences(source);
        var previousSentences = SplitSentences(previous);
        var editedSentences = SplitSentences(edited);
        if (sourceSentences.Count < 2 ||
            sourceSentences.Count != previousSentences.Count ||
            previousSentences.Count != editedSentences.Count)
        {
            return Piece.Sync(new SourceSyncSegment(source, previous, edited));
        }

        var children = new List<Piece>();
        for (var i = 0; i < sourceSentences.Count; i++)
        {
            if (Normalize(previousSentences[i]) == Normalize(editedSentences[i]))
            {
                children.Add(Piece.Fixed(sourceSentences[i]));
                continue;
            }

            // Keep the whitespace that followed the source sentence; the model's answer replaces the rest.
            var core = sourceSentences[i].TrimEnd();
            var trailing = sourceSentences[i][core.Length..];
            children.Add(Piece.Sync(new SourceSyncSegment(core, previousSentences[i].Trim(), editedSentences[i].Trim()), trailing));
        }

        return Piece.Group(children);
    }

    internal static List<string> SplitSentences(string text)
    {
        var sentences = new List<string>();
        var start = 0;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i++];
            if (c is not ('.' or '!' or '?' or '。' or '！' or '？'))
                continue;
            // "e.g." / "3.14": a Latin full stop only ends a sentence when whitespace follows.
            if (c == '.' && i < text.Length && !char.IsWhiteSpace(text[i]))
                continue;
            // "e.g. version": a lowercase word after a full stop continues the sentence.
            if (c == '.')
            {
                var next = i;
                while (next < text.Length && char.IsWhiteSpace(text[next]))
                    next++;
                if (next < text.Length && char.IsLower(text[next]))
                    continue;
            }
            while (i < text.Length && text[i] is '"' or '\'' or '”' or '’' or ')' or '）' or '」' or '』')
                i++;
            while (i < text.Length && char.IsWhiteSpace(text[i]))
                i++;
            sentences.Add(text[start..i]);
            start = i;
        }

        if (start < text.Length)
            sentences.Add(text[start..]);
        return sentences;
    }

    private static string[] SplitLines(string text) => text.Replace("\r\n", "\n").Split('\n');

    private static string Normalize(string text) => text.Trim();

    private readonly record struct Hunk(bool Unchanged, int OldStart, int OldCount, int NewStart, int NewCount);

    /// <summary>Line diff (longest common subsequence) of the previous against the edited translation.</summary>
    private static List<Hunk> DiffLines(string[] oldLines, string[] newLines)
    {
        var n = oldLines.Length;
        var m = newLines.Length;
        var lcs = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        for (var j = m - 1; j >= 0; j--)
            lcs[i, j] = Normalize(oldLines[i]) == Normalize(newLines[j])
                ? lcs[i + 1, j + 1] + 1
                : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        var hunks = new List<Hunk>();
        int oi = 0, ni = 0, changeOld = 0, changeNew = 0;
        void FlushChange()
        {
            if (oi - changeOld > 0 || ni - changeNew > 0)
                hunks.Add(new Hunk(false, changeOld, oi - changeOld, changeNew, ni - changeNew));
        }

        while (oi < n || ni < m)
        {
            if (oi < n && ni < m && Normalize(oldLines[oi]) == Normalize(newLines[ni]))
            {
                FlushChange();
                hunks.Add(new Hunk(true, oi, 1, ni, 1));
                oi++;
                ni++;
                changeOld = oi;
                changeNew = ni;
            }
            else if (ni < m && (oi == n || lcs[oi, ni + 1] >= lcs[oi + 1, ni]))
                ni++;
            else
                oi++;
        }

        FlushChange();
        return hunks;
    }

    private enum PieceKind { Fixed, Sync, Group }

    private sealed class Piece
    {
        public PieceKind Kind { get; private init; }
        /// <summary>Fixed: the text. Sync: whitespace appended after the model's answer.</summary>
        public string Text { get; private init; } = "";
        public SourceSyncSegment? Segment { get; private init; }
        public List<Piece> Children { get; private init; } = [];
        /// <summary>A top-level line (joined with new lines) as opposed to the single whole-text piece.</summary>
        public bool IsLine { get; private init; }

        public static Piece Fixed(string text) => new() { Kind = PieceKind.Fixed, Text = text };

        public static Piece Sync(SourceSyncSegment segment, string trailing = "") =>
            new() { Kind = PieceKind.Sync, Segment = segment, Text = trailing };

        public static Piece Group(List<Piece> children) => new() { Kind = PieceKind.Group, Children = children };

        public static Piece Line(string text) => new() { Kind = PieceKind.Fixed, Text = text, IsLine = true };

        public static Piece Line(Piece inner) => new() { Kind = PieceKind.Group, Children = [inner], IsLine = true };
    }
}
