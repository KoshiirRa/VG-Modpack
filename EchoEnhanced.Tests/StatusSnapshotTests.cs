using System;
using System.Threading;
using LightJson;
using Xunit;

namespace EchoEnhanced.Tests;

/// <summary>Issue #44, M3: the status snapshot is built only through the main-thread runner, never on the worker.</summary>
public sealed class StatusSnapshotTests
{
    [Fact]
    public void BuildsOnlyThroughTheMainThreadRunner()
    {
        int workerThread = Environment.CurrentManagedThreadId;
        int builtOn = -1;
        int runnerCalls = 0;

        string json = StatusSnapshot.Serialize(
            () => { builtOn = Environment.CurrentManagedThreadId; return new JsonObject { { "installed", true } }; },
            build =>
            {
                runnerCalls++;
                JsonObject result = null;
                var main = new Thread(() => result = build());
                main.Start();
                main.Join();
                return result;
            },
            _ => new JsonObject { { "busy", true } });

        Assert.Equal(1, runnerCalls);
        Assert.NotEqual(workerThread, builtOn);
        Assert.Contains("\"installed\":true", json);
    }

    [Fact]
    public void MainThreadTimeout_ReturnsTheFallback_WithoutBuilding()
    {
        bool built = false;
        string json = StatusSnapshot.Serialize(
            () => { built = true; return new JsonObject(); },
            _ => throw new TimeoutException(),
            ex => new JsonObject { { "busy", true }, { "why", ex?.GetType().Name } });

        Assert.False(built);
        Assert.Contains("\"busy\":true", json);
        Assert.Contains("TimeoutException", json);
    }
}
