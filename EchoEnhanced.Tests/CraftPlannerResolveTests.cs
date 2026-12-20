using System.Collections.Generic;
using EchoEnhanced.CraftPlanner.Game;
using Xunit;

namespace EchoEnhanced.Tests;

/// <summary>Name/ID resolution used by the HTTP and Discord surfaces: strict, never picks a rarity or Forge silently.</summary>
public sealed class CraftPlannerResolveTests
{
    private static CraftPlannerCatalog Catalog() => new()
    {
        Ok = true,
        Forges = new List<CraftForgeInfo>
        {
            new() { Guid = "g-halden", Name = "Halden Base", SystemName = "Fissure 4S" },
            new() { Guid = "g-meris", Name = "Meris Station", SystemName = "Glass Fumarole" },
        },
        Recipes = new List<CraftRecipeGroupInfo>
        {
            new()
            {
                // The parent recipe is also its own (Standard) variant, as in the game's subRecipes list.
                ParentId = "laserL", Name = "Mining Laser [Large]", Category = "Turret",
                Variants = new List<CraftRecipeVariantInfo>
                {
                    new() { Id = "laserL", Rarity = "Standard", Unlocked = true },
                    new() { Id = "laserL_SubRecipe_HighGrade", Rarity = "HighGrade", Unlocked = true },
                },
            },
            new()
            {
                ParentId = "plate", Name = "Titanium Plate", Category = "Material",
                Variants = new List<CraftRecipeVariantInfo> { new() { Id = "plate", Rarity = "Standard", Unlocked = true } },
            },
        },
    };

    [Fact]
    public void ParentId_WithRarity_PicksThatVariant()
    {
        Assert.True(CraftPlannerEngine.ResolveRecipe(Catalog(), "", "laserL", "HighGrade", out var id, out _));
        Assert.Equal("laserL_SubRecipe_HighGrade", id);
    }

    [Fact]
    public void ParentId_WithoutRarity_AsksInsteadOfPickingTheParentVariant()
    {
        Assert.False(CraftPlannerEngine.ResolveRecipe(Catalog(), "", "laserL", "", out _, out var error));
        Assert.Contains("Pick a rarity", error);
    }

    [Fact]
    public void SingleVariantRecipe_NeedsNoRarity()
    {
        Assert.True(CraftPlannerEngine.ResolveRecipe(Catalog(), "", "Titanium Plate", "", out var id, out _));
        Assert.Equal("plate", id);
    }

    [Fact]
    public void SubRecipeId_WithMismatchedRarity_IsRejected()
    {
        Assert.False(CraftPlannerEngine.ResolveRecipe(Catalog(), "", "laserL_SubRecipe_HighGrade", "Exotic", out _, out var error));
        Assert.Contains("HighGrade", error);
    }

    [Fact]
    public void Forge_ByGuidInTheNameField_Resolves()
    {
        Assert.True(CraftPlannerEngine.ResolveForge(Catalog(), "", "g-meris", out var guid, out _));
        Assert.Equal("g-meris", guid);
    }

    [Theory]
    [InlineData("Halden Base (Fissure 4S, T5)")]
    [InlineData("Halden Base (Fissure 4S, T5) · docked")]
    public void Forge_ByChoiceLabel_Resolves(string label)
    {
        Assert.True(CraftPlannerEngine.ResolveForge(Catalog(), "", label, out var guid, out var error), error);
        Assert.Equal("g-halden", guid);
    }

    [Fact]
    public void Recipe_ByChoiceLabel_StillAsksForRarity()
    {
        Assert.False(CraftPlannerEngine.ResolveRecipe(Catalog(), "", "Mining Laser [Large] · Turret (unlocked: Std/HG)", "", out _, out var error));
        Assert.Contains("Pick a rarity", error);
        Assert.True(CraftPlannerEngine.ResolveRecipe(Catalog(), "", "Mining Laser [Large] · Turret (unlocked: Std/HG)", "HighGrade", out var id, out _));
        Assert.Equal("laserL_SubRecipe_HighGrade", id);
    }

    [Fact]
    public void Forge_Missing_WithSeveralForges_ListsThem()
    {
        Assert.False(CraftPlannerEngine.ResolveForge(Catalog(), "", "", out _, out var error));
        Assert.Contains("Halden Base", error);
        Assert.Contains("Meris Station", error);
    }
}
