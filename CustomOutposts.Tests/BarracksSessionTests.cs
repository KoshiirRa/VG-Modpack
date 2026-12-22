using CustomOutposts.Barracks;
using Xunit;

namespace CustomOutposts.Tests;

/// <summary>
/// Replays the load order of <c>GamePlayer.FromJsonStaged</c> against the Barracks session guard:
/// LoadCrewSection (session hook) → station restore (ReadCustomData) → first UpdateJobs tick.
/// Issue #44, B1: the hook bound no player, so the first tick wiped the restored settings.
/// </summary>
public sealed class BarracksSessionTests
{
    private static CrewBarracksState Restored() => new CrewBarracksState { PassiveEnabled = false, AutoReplenishEnabled = false };

    [Fact]
    public void ColdLoad_FirstTickKeepsRestoredSettings()
    {
        CrewBarracksService.ClearAllStates();
        var incoming = new object();

        CrewBarracksService.EnsureSessionToken(incoming);                                 // LoadCrewSection prefix
        CrewBarracksService.SetLoadedStateForSession(incoming, "barracks-1", Restored()); // ReadCustomData
        CrewBarracksService.EnsureSessionToken(incoming);                                 // first tick

        Assert.True(CrewBarracksService.TryGetState("barracks-1", out var state));
        Assert.False(state.PassiveEnabled);
        Assert.False(state.AutoReplenishEnabled);
        CrewBarracksService.ClearAllStates();
    }

    [Fact]
    public void SwitchingSaves_DropsPreviousSaveAndKeepsTheNewOne()
    {
        CrewBarracksService.ClearAllStates();
        var saveA = new object();
        var saveB = new object();

        CrewBarracksService.EnsureSessionToken(saveA);
        CrewBarracksService.SetLoadedStateForSession(saveA, "barracks-a", new CrewBarracksState());
        CrewBarracksService.EnsureSessionToken(saveA);
        Assert.True(CrewBarracksService.TryGetState("barracks-a", out _));

        CrewBarracksService.EnsureSessionToken(saveB);
        CrewBarracksService.SetLoadedStateForSession(saveB, "barracks-b", Restored());
        CrewBarracksService.EnsureSessionToken(saveB);

        Assert.False(CrewBarracksService.TryGetState("barracks-a", out _));
        Assert.True(CrewBarracksService.TryGetState("barracks-b", out var b));
        Assert.False(b.PassiveEnabled);
        CrewBarracksService.ClearAllStates();
    }

    [Fact]
    public void RestoreBindsItsSession_EvenIfTheLoadHookSawNoPlayer()
    {
        // Defence in depth: a hook that passes null must not leave the previous save bound, because the
        // restore itself binds the session it is reading for.
        CrewBarracksService.ClearAllStates();
        var previous = new object();
        var incoming = new object();
        CrewBarracksService.EnsureSessionToken(previous);

        CrewBarracksService.EnsureSessionToken(null);
        CrewBarracksService.SetLoadedStateForSession(incoming, "barracks-1", Restored());
        CrewBarracksService.EnsureSessionToken(incoming);

        Assert.True(CrewBarracksService.TryGetState("barracks-1", out var state));
        Assert.False(state.PassiveEnabled);
        CrewBarracksService.ClearAllStates();
    }
}
