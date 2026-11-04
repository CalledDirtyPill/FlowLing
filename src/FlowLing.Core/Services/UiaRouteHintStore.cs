using System.IO;
using System.Text;
using Newtonsoft.Json;

namespace FlowLing.Core.Services;

internal sealed class UiaRouteHintStore
{
    // 2: route keys no longer embed web pages' DOM class lists (see UiaRouteKey); version 1 entries never match.
    internal const int SchemaVersion = 2;
    internal const int MaxEntries = 256;
    internal const int MaxFileBytes = 1024 * 1024;
    internal static readonly TimeSpan TimeToLive = TimeSpan.FromDays(30);

    private readonly string _filePath;

    public UiaRouteHintStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = filePath;
    }

    public IReadOnlyList<PersistedUiaRouteHint> Load(DateTimeOffset now)
    {
        if (!File.Exists(_filePath))
            return [];

        try
        {
            var info = new FileInfo(_filePath);
            if (info.Length > MaxFileBytes)
                return [];

            var json = File.ReadAllText(_filePath, Encoding.UTF8);
            var document = JsonConvert.DeserializeObject<StoreDocument>(json);
            if (document is null || document.SchemaVersion != SchemaVersion)
                return [];

            return document.Entries
                .Where(item => IsPersistable(item, now))
                .OrderByDescending(item => item.LastSuccessUtc)
                .Take(MaxEntries)
                .Select(Clone)
                .ToArray();
        }
        catch (JsonException)
        {
            MoveCorruptFileAside(now);
            return [];
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
    }

    public void Save(IEnumerable<PersistedUiaRouteHint> hints, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(hints);

        try
        {
            var accepted = new List<PersistedUiaRouteHint>();
            foreach (var item in hints
                         .Where(item => IsPersistable(item, now))
                         .OrderByDescending(item => item.LastSuccessUtc)
                         .Take(MaxEntries))
            {
                var candidate = new StoreDocument
                {
                    SchemaVersion = SchemaVersion,
                    Entries = [.. accepted, Clone(item)]
                };
                var candidateJson = JsonConvert.SerializeObject(candidate, Formatting.Indented);
                if (Encoding.UTF8.GetByteCount(candidateJson) > MaxFileBytes)
                    break;

                accepted.Add(Clone(item));
            }

            var document = new StoreDocument
            {
                SchemaVersion = SchemaVersion,
                Entries = accepted
            };
            var json = JsonConvert.SerializeObject(document, Formatting.Indented);
            var directory = Path.GetDirectoryName(_filePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            var tempPath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                File.Move(tempPath, _filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool IsPersistable(PersistedUiaRouteHint item, DateTimeOffset now)
    {
        var hint = item.Hint;
        return item.ValidationCount >= 2 &&
            item.LastSuccessUtc >= now - TimeToLive &&
            item.LastSuccessUtc <= now + TimeSpan.FromMinutes(5) &&
            hint.Kind == UiaRouteHintKind.StableContainer &&
            !string.IsNullOrWhiteSpace(hint.Identity) &&
            hint.ParentDepth == 0 &&
            hint.ChildPath is { Length: > 0 and <= 32 } &&
            hint.ChildPath.All(index => index is >= 0 and <= 4096);
    }

    private void MoveCorruptFileAside(DateTimeOffset now)
    {
        try
        {
            var directory = Path.GetDirectoryName(_filePath) ?? "";
            var name = Path.GetFileNameWithoutExtension(_filePath);
            var invalidPath = Path.Combine(directory, $"{name}.invalid-{now:yyyyMMddHHmmssfff}");
            File.Move(_filePath, invalidPath, overwrite: true);
        }
        catch
        {
        }
    }

    private static PersistedUiaRouteHint Clone(PersistedUiaRouteHint item) => new(
        UiaRouteHintCache.Clone(item.Hint),
        item.ValidationCount,
        item.LastSuccessUtc);

    private sealed class StoreDocument
    {
        public int SchemaVersion { get; set; }
        public List<PersistedUiaRouteHint> Entries { get; set; } = [];
    }
}
