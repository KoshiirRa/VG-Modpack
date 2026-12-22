using Xunit;

namespace EchoMonitorBot.Tests;

/// <summary>Issue #44, L2: a button event without a custom ID is answered and dropped instead of throwing.</summary>
public sealed class InteractionGuardTests
{
    [Theory]
    [InlineData(3, null, true)]
    [InlineData(3, "", true)]
    [InlineData(3, "  ", true)]
    [InlineData(3, "em:dismiss", false)]
    [InlineData(2, null, false)]
    [InlineData(4, null, false)]
    public void MalformedButton(int type, string? customId, bool expected)
        => Assert.Equal(expected, InteractionGuard.IsMalformedButton(type, customId));
}
