using EchoEnhanced.CraftPlanner;
using EchoEnhanced.CraftPlanner.Game;
using LightJson;
using Xunit;

namespace EchoEnhanced.Tests;

/// <summary>
/// Issue #44, M8: the craft-order reader ignored the format version and turned unknown task states into Pending, so a
/// save from a newer build could start (and pay for) work twice. Such a block is now kept as is and orders stay off.
/// </summary>
public sealed class CraftOrderSaveFormatTests
{
    private static JsonObject Block(int version = 1, string orderState = "Running", string taskState = "Started", string kind = "Final", string hold = "None")
        => new()
        {
            ["version"] = version,
            ["active"] = new JsonObject
            {
                ["state"] = orderState,
                ["tasks"] = new JsonArray(new JsonObject { ["state"] = taskState, ["kind"] = kind, ["key"] = "k" })
            },
            ["history"] = new JsonArray(),
            ["queue"] = new JsonObject { ["hold"] = hold, ["items"] = new JsonArray() }
        };

    [Fact]
    public void CurrentFormat_IsSupported()
    {
        Assert.True(CraftOrderSaveFormat.IsSupported(Block(), out _));
        Assert.True(CraftOrderSaveFormat.IsSupported(JsonValue.Null, out _));
    }

    [Fact]
    public void FutureVersion_IsNotSupported()
    {
        Assert.False(CraftOrderSaveFormat.IsSupported(Block(version: 2), out string reason));
        Assert.Contains("newer", reason);
    }

    [Theory]
    [InlineData("Running", "Verifying", "Final", "None", "task state")]
    [InlineData("Escrowed", "Started", "Final", "None", "order state")]
    [InlineData("Running", "Started", "Salvage", "None", "task kind")]
    [InlineData("Running", "Started", "Final", "Throttled", "queue state")]
    [InlineData("Running", "7", "Final", "None", "task state")]
    public void UnknownStates_AreNotSupported(string order, string task, string kind, string hold, string expected)
    {
        Assert.False(CraftOrderSaveFormat.IsSupported(Block(orderState: order, taskState: task, kind: kind, hold: hold), out string reason));
        Assert.Contains(expected, reason);
    }
}
