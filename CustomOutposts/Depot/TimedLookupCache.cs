using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace CustomOutposts.Depot;

/// <summary>
/// A small time-limited memo for lookups that are asked for many times a second with the same answer (for example
/// the Forge window recounting depot stock for every recipe row twice a second). Entries live for a fixed time and
/// all of them are dropped when the scope object changes (a new game or load) or <see cref="Clear"/> is called.
/// Thread-safe; the factory runs outside the lock and its exceptions are not cached.
/// </summary>
public sealed class TimedLookupCache<TKey, TValue>
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    private readonly Dictionary<TKey, (TValue Value, long AtMs)> _entries;
    private readonly Func<long> _nowMs;
    private readonly long _ttlMs;
    private readonly object _lock = new object();
    private object _scope;

    public TimedLookupCache(long ttlMs, Func<long> nowMs = null, IEqualityComparer<TKey> comparer = null)
    {
        _ttlMs = Math.Max(0, ttlMs);
        _nowMs = nowMs ?? (() => Clock.ElapsedMilliseconds);
        _entries = new Dictionary<TKey, (TValue, long)>(comparer ?? EqualityComparer<TKey>.Default);
    }

    public int Count
    {
        get { lock (_lock) return _entries.Count; }
    }

    public TValue GetOrAdd(object scope, TKey key, Func<TKey, TValue> factory)
    {
        long now = _nowMs();
        lock (_lock)
        {
            if (!ReferenceEquals(scope, _scope))
            {
                _entries.Clear();
                _scope = scope;
            }
            else if (_entries.TryGetValue(key, out var hit) && now >= hit.AtMs && now - hit.AtMs < _ttlMs)
            {
                return hit.Value;
            }
        }

        TValue value = factory(key);

        lock (_lock)
        {
            if (ReferenceEquals(scope, _scope)) _entries[key] = (value, now);
        }
        return value;
    }

    public void Clear()
    {
        lock (_lock) _entries.Clear();
    }
}
