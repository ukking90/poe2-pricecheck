namespace PriceCore;

/// <summary>시세 메모리 캐시. 디스크에는 절대 쓰지 않는다(시세는 수시로 바뀜).
/// 유효 시간(기본 5분)이 지나면 버리고, 개수가 넘치면 오래된 것부터 버린다.</summary>
public sealed class TtlCache<TKey, TValue>(double ttl = 300, int maxEntries = 64) where TKey : notnull
{
    private readonly record struct Entry(TValue Value, DateTime Expires, DateTime Stored);
    private readonly Dictionary<TKey, Entry> _entries = [];
    private readonly Lock _gate = new();
    /// <summary>기본 유효 시간(초)</summary>
    public double Ttl { get; } = ttl;

    public bool TryGet(TKey key, out TValue value, DateTime? now = null)
    {
        lock (_gate)
        {
            value = default!;
            if (!_entries.TryGetValue(key, out var e)) return false;
            if (e.Expires <= (now ?? DateTime.UtcNow)) { _entries.Remove(key); return false; }
            value = e.Value;
            return true;
        }
    }

    /// <summary>ttl 을 주면 이 항목만 그 시간 동안 둔다(싼 템은 길게)</summary>
    public void Set(TKey key, TValue value, double? ttl = null, DateTime? now = null)
    {
        var t = now ?? DateTime.UtcNow;
        lock (_gate)
        {
            foreach (var k in _entries.Where(p => p.Value.Expires <= t).Select(p => p.Key).ToList()) _entries.Remove(k);
            if (_entries.Count >= maxEntries) _entries.Remove(_entries.MinBy(p => p.Value.Stored).Key);
            _entries[key] = new Entry(value, t.AddSeconds(ttl ?? Ttl), t);
        }
    }

    public void Clear() { lock (_gate) _entries.Clear(); }

    public int Count { get { lock (_gate) return _entries.Count; } }
}
