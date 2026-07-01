namespace FlowLing.Core.Services;

public sealed class RecentTranslationCache
{
    private readonly int _capacity;
    private readonly Dictionary<string, string> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<string> _order = new();
    private readonly object _sync = new();
    private bool _enabled = true;

    public RecentTranslationCache(int capacity)
    {
        if (capacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    public bool Enabled
    {
        get
        {
            lock (_sync) return _enabled;
        }
        set
        {
            lock (_sync)
            {
                if (_enabled == value)
                    return;
                _enabled = value;
                if (!value)
                    ClearCore();
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_sync) return _entries.Count;
        }
    }

    public bool TryGet(string key, out string value)
    {
        lock (_sync)
        {
            if (!_enabled)
            {
                value = "";
                return false;
            }

            if (!_entries.TryGetValue(key, out value!))
                return false;
            _order.Remove(key);
            _order.AddFirst(key);
            return true;
        }
    }

    public void Add(string key, string value)
    {
        lock (_sync)
        {
            if (!_enabled)
                return;

            _entries[key] = value;
            _order.Remove(key);
            _order.AddFirst(key);

            while (_entries.Count > _capacity && _order.Last != null)
            {
                var oldest = _order.Last.Value;
                _order.RemoveLast();
                _entries.Remove(oldest);
            }
        }
    }

    public bool Remove(string key)
    {
        lock (_sync)
        {
            _order.Remove(key);
            return _entries.Remove(key);
        }
    }

    public void Clear()
    {
        lock (_sync) ClearCore();
    }

    private void ClearCore()
    {
        _entries.Clear();
        _order.Clear();
    }
}
