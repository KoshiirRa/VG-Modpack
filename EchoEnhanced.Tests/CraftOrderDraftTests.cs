using System;
using EchoEnhanced.CraftPlanner;
using Xunit;

namespace EchoEnhanced.Tests;

/// <summary>
/// Issue #44, M1: a craft preview made in one save must not start an order after another save is loaded, even when
/// the new slot has the same forge GUID and the fee still fits.
/// </summary>
public sealed class CraftOrderDraftTests
{
    private static readonly DateTime Now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);

    private static CraftOrderDraft Draft(object owner) => new CraftOrderDraft
    {
        ForgeGuid = "forge-1", RecipeId = "recipe-1", Quantity = 2, TotalFees = 500, Owner = owner
    };

    [Fact]
    public void SameSave_StartsOnce()
    {
        var drafts = new CraftOrderDrafts();
        var save = new object();
        string id = drafts.Add(Draft(save), Now);

        Assert.True(drafts.TryTake(id, save, Now.AddMinutes(1), out var draft, out _));
        Assert.Equal("forge-1", draft.ForgeGuid);
        Assert.False(drafts.TryTake(id, save, Now.AddMinutes(1), out _, out string again));
        Assert.Equal(CraftOrderDrafts.ExpiredMessage, again);
    }

    [Fact]
    public void AnotherSaveLoaded_RefusesAndDiscardsTheDraft()
    {
        var drafts = new CraftOrderDrafts();
        var oldSave = new object();
        var newSave = new object();
        string id = drafts.Add(Draft(oldSave), Now);

        Assert.False(drafts.TryTake(id, newSave, Now.AddMinutes(1), out var draft, out string error));
        Assert.Null(draft);
        Assert.Equal(CraftOrderDrafts.OtherSaveMessage, error);
        Assert.Equal(0, drafts.Count);
    }

    [Fact]
    public void NoSaveLoaded_Refuses()
    {
        var drafts = new CraftOrderDrafts();
        string id = drafts.Add(Draft(new object()), Now);
        Assert.False(drafts.TryTake(id, null, Now, out _, out string error));
        Assert.Equal(CraftOrderDrafts.OtherSaveMessage, error);
    }

    [Fact]
    public void Clear_OnLoad_DropsEveryDraft()
    {
        var drafts = new CraftOrderDrafts();
        var save = new object();
        string id = drafts.Add(Draft(save), Now);
        drafts.Clear();
        Assert.False(drafts.TryTake(id, save, Now, out _, out _));
    }

    [Fact]
    public void Expired_Refuses_AndNoOwnerIsNeverIssued()
    {
        var drafts = new CraftOrderDrafts();
        var save = new object();
        string id = drafts.Add(Draft(save), Now);
        Assert.False(drafts.TryTake(id, save, Now + CraftOrderDrafts.Lifetime + TimeSpan.FromSeconds(1), out _, out string error));
        Assert.Equal(CraftOrderDrafts.ExpiredMessage, error);
        Assert.Equal(string.Empty, drafts.Add(Draft(null), Now));
    }
}
