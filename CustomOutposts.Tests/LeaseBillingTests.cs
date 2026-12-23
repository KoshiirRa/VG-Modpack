using System.Collections.Generic;
using OutpostLeasing;
using Xunit;

namespace CustomOutposts.Tests;

/// <summary>
/// Issue #44, M6: lease timers and suspensions were kept per station GUID for the whole game run, saved only turnkey
/// metadata, and reset the timer to zero on a bill (dropping the time past it).
/// </summary>
public sealed class LeaseBillingTests
{
    [Fact]
    public void TimePastABill_CarriesIntoTheNextPeriod()
    {
        float elapsed = 3500f + 250f; // 3600 s interval, one 250 s overrun
        int due = LeaseBilling.TakeDuePeriods(ref elapsed, 3600f, LeaseBilling.MaxCatchUpPeriods, out int forgiven);

        Assert.Equal(1, due);
        Assert.Equal(0, forgiven);
        Assert.Equal(150f, elapsed, 3);
    }

    [Fact]
    public void ALongTick_BillsABoundedNumberOfPeriods_AndKeepsTheRemainder()
    {
        float elapsed = 3600f * 10 + 42f;
        int due = LeaseBilling.TakeDuePeriods(ref elapsed, 3600f, LeaseBilling.MaxCatchUpPeriods, out int forgiven);

        Assert.Equal(LeaseBilling.MaxCatchUpPeriods, due);
        Assert.Equal(10 - LeaseBilling.MaxCatchUpPeriods, forgiven);
        Assert.Equal(42f, elapsed, 3);
    }

    [Fact]
    public void ManySmallTicks_BillExactlyOncePerInterval()
    {
        float elapsed = 0f;
        int billed = 0;
        for (int i = 0; i < 3 * 3600 * 4; i++) // three hours of 0.25 s ticks
        {
            elapsed += 0.25f;
            billed += LeaseBilling.TakeDuePeriods(ref elapsed, 3600f, LeaseBilling.MaxCatchUpPeriods, out _);
        }
        Assert.Equal(3, billed);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(-5f)]
    public void BadTimerValues_AreTreatedAsZero(float bad)
    {
        float elapsed = bad;
        Assert.Equal(0, LeaseBilling.TakeDuePeriods(ref elapsed, 3600f, 2, out _));
        Assert.Equal(0f, elapsed);
        Assert.Equal(0f, LeaseBilling.SanitizeSaved(bad));
    }

    [Fact]
    public void AnotherSave_GetsFreshState_AndTheMenuKeepsTheCurrentOne()
    {
        var states = new PerSession<HashSet<string>>(() => new HashSet<string>());
        var newer = new object();
        var older = new object();

        states.For(newer).Add("station-guid");
        Assert.Contains("station-guid", states.For(null));      // main menu: unchanged
        Assert.DoesNotContain("station-guid", states.For(older)); // an older slot does not inherit the timer
        Assert.Empty(states.For(older));
    }
}
