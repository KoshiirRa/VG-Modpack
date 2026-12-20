using System;
using System.Collections.Generic;
using CustomOutposts.Depot;
using Xunit;

namespace CustomOutposts.Tests;

public sealed class TimedLookupCacheTests
{
    private long _now;
    private int _calls;

    private TimedLookupCache<string, int> NewCache(long ttl = 1000) => new TimedLookupCache<string, int>(ttl, () => _now);

    private int Factory(string key)
    {
        _calls++;
        return key.Length * 10 + _calls;
    }

    [Fact]
    public void ReusesAnswerWithinTheLifetime()
    {
        var cache = NewCache();
        var scope = new object();
        int first = cache.GetOrAdd(scope, "abc", Factory);
        _now = 999;
        Assert.Equal(first, cache.GetOrAdd(scope, "abc", Factory));
        Assert.Equal(1, _calls);
    }

    [Fact]
    public void RecomputesAfterTheLifetime()
    {
        var cache = NewCache();
        var scope = new object();
        cache.GetOrAdd(scope, "abc", Factory);
        _now = 1000;
        cache.GetOrAdd(scope, "abc", Factory);
        Assert.Equal(2, _calls);
    }

    [Fact]
    public void KeysAreIndependent()
    {
        var cache = NewCache();
        var scope = new object();
        cache.GetOrAdd(scope, "a", Factory);
        cache.GetOrAdd(scope, "b", Factory);
        cache.GetOrAdd(scope, "a", Factory);
        Assert.Equal(2, _calls);
        Assert.Equal(2, cache.Count);
    }

    [Fact]
    public void NewScopeDropsEverything()
    {
        var cache = NewCache();
        var oldGame = new object();
        cache.GetOrAdd(oldGame, "a", Factory);
        cache.GetOrAdd(oldGame, "b", Factory);
        cache.GetOrAdd(new object(), "a", Factory);
        Assert.Equal(3, _calls);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void ClearForcesARecompute()
    {
        var cache = NewCache();
        var scope = new object();
        cache.GetOrAdd(scope, "a", Factory);
        cache.Clear();
        cache.GetOrAdd(scope, "a", Factory);
        Assert.Equal(2, _calls);
    }

    [Fact]
    public void FailuresAreNotCached()
    {
        var cache = NewCache();
        var scope = new object();
        Assert.Throws<InvalidOperationException>(() => cache.GetOrAdd(scope, "a", _ => throw new InvalidOperationException()));
        Assert.Equal(11, cache.GetOrAdd(scope, "a", Factory));
    }

    [Fact]
    public void ClockGoingBackwardsRecomputes()
    {
        var cache = NewCache();
        var scope = new object();
        _now = 5000;
        cache.GetOrAdd(scope, "a", Factory);
        _now = 4000;
        cache.GetOrAdd(scope, "a", Factory);
        Assert.Equal(2, _calls);
    }

    [Fact]
    public void TupleKeysWithNullPartsWork()
    {
        var cache = new TimedLookupCache<(object, object), int>(1000, () => _now);
        var scope = new object();
        var origin = new object();
        int a = cache.GetOrAdd(scope, (origin, null), _ => ++_calls);
        int b = cache.GetOrAdd(scope, (origin, null), _ => ++_calls);
        int c = cache.GetOrAdd(scope, (origin, new object()), _ => ++_calls);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(2, _calls);
    }
}
