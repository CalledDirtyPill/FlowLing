using System.IO;
using System.Text.Json;
using FlowLing.Core.Models;
using FlowLing.Core.Services;

namespace FlowLing.Core.Engines;

/// <summary>
/// Request adjustments learned at runtime from provider error responses
/// (for example a model that rejects <c>temperature</c>).
/// </summary>
public sealed class EngineCompatibility
{
    public HashSet<string> RemovedParameters { get; set; } = new(StringComparer.Ordinal);
    public bool UseMaxCompletionTokens { get; set; }

    public EngineCompatibility Clone() => new()
    {
        RemovedParameters = new HashSet<string>(RemovedParameters, StringComparer.Ordinal),
        UseMaxCompletionTokens = UseMaxCompletionTokens
    };

    /// <summary>Learned adjustments are tied to an endpoint + model pair, so switching model starts clean.</summary>
    public static string KeyFor(EngineConfig config) =>
        $"{OpenAIEngine.NormalizeEndpoint(config.Endpoint)}|{config.Model}".ToLowerInvariant();
}

public interface IEngineCompatibilityStore
{
    EngineCompatibility? Get(string key);
    void Set(string key, EngineCompatibility compatibility);
}

public sealed class InMemoryEngineCompatibilityStore : IEngineCompatibilityStore
{
    private readonly Dictionary<string, EngineCompatibility> _items = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public EngineCompatibility? Get(string key)
    {
        lock (_gate)
            return _items.TryGetValue(key, out var value) ? value.Clone() : null;
    }

    public void Set(string key, EngineCompatibility compatibility)
    {
        lock (_gate)
            _items[key] = compatibility.Clone();
    }
}

/// <summary>Persists learned adjustments next to config.json so they survive restarts.</summary>
public sealed class FileEngineCompatibilityStore : IEngineCompatibilityStore
{
    private readonly string _filePath;
    private readonly object _gate = new();
    private Dictionary<string, EngineCompatibility>? _cache;

    public FileEngineCompatibilityStore(string filePath)
    {
        _filePath = filePath;
    }

    public static FileEngineCompatibilityStore CreateDefault()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return new FileEngineCompatibilityStore(Path.Combine(appData, "FlowLing", "engine-compat.json"));
    }

    public EngineCompatibility? Get(string key)
    {
        lock (_gate)
            return Load().TryGetValue(key, out var value) ? value.Clone() : null;
    }

    public void Set(string key, EngineCompatibility compatibility)
    {
        lock (_gate)
        {
            var items = Load();
            items[key] = compatibility.Clone();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
                File.WriteAllText(_filePath, JsonSerializer.Serialize(items, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch (Exception ex)
            {
                ErrorLogger.Trace($"FileEngineCompatibilityStore: failed to save: {ex.Message}");
            }
        }
    }

    private Dictionary<string, EngineCompatibility> Load()
    {
        if (_cache is not null)
            return _cache;

        _cache = new Dictionary<string, EngineCompatibility>(StringComparer.Ordinal);
        try
        {
            if (File.Exists(_filePath))
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, EngineCompatibility>>(File.ReadAllText(_filePath));
                if (loaded is not null)
                {
                    foreach (var pair in loaded)
                        _cache[pair.Key] = pair.Value;
                }
            }
        }
        catch (Exception ex)
        {
            ErrorLogger.Trace($"FileEngineCompatibilityStore: ignoring unreadable file: {ex.Message}");
        }

        return _cache;
    }
}
