using System;
using CustomOutposts.Core;
using Source.Galaxy.POI;
using UnityEngine;
using Xunit;

namespace CustomOutposts.Tests;

/// <summary>
/// Issue #44, L3: replacing a definition by enum left the old id mapped, and a duplicate id could take over the
/// reverse lookup of another enum, so a save could restore the wrong outpost type.
/// </summary>
public sealed class RegistryCollisionTests
{
    private sealed class Def : CustomOutpostDefinition
    {
        private readonly string _id;
        private readonly PlayerStationType _type;
        public Def(string id, int type) { _id = id; _type = (PlayerStationType)type; }
        public override string Id => _id;
        public override PlayerStationType StationType => _type;
        public override string DisplayName => _id;
        public override string BuildDescription => _id;
        public override Color AccentColor => default;
        public override string SignaturePart => "Signal Array";
        public override float? GetMaterialCapacityAtTier(int tier) => null;
    }

    [Fact]
    public void SameTypeWithAnotherId_IsRefused_AndChangesNothing()
    {
        var first = new Def("l3_type_owner", 190);
        CustomOutpostRegistry.Register(first);

        Assert.Throws<ArgumentException>(() => CustomOutpostRegistry.Register(new Def("l3_type_intruder", 190)));

        Assert.True(CustomOutpostRegistry.TryGet((PlayerStationType)190, out var byType));
        Assert.Same(first, byType);
        Assert.False(CustomOutpostRegistry.TryGetById("l3_type_intruder", out _));
    }

    [Fact]
    public void SameIdWithAnotherType_IsRefused_AndChangesNothing()
    {
        var first = new Def("l3_id_owner", 191);
        CustomOutpostRegistry.Register(first);

        Assert.Throws<ArgumentException>(() => CustomOutpostRegistry.Register(new Def("L3_ID_OWNER", 192)));

        Assert.True(CustomOutpostRegistry.TryGetById("l3_id_owner", out var byId));
        Assert.Same(first, byId);
        Assert.False(CustomOutpostRegistry.IsCustom((PlayerStationType)192));
    }

    [Fact]
    public void SamePair_ReplacesTheDefinitionInBothLookups()
    {
        CustomOutpostRegistry.Register(new Def("l3_pair", 193));
        var second = new Def("l3_pair", 193);
        CustomOutpostRegistry.Register(second);

        Assert.True(CustomOutpostRegistry.TryGet((PlayerStationType)193, out var byType));
        Assert.True(CustomOutpostRegistry.TryGetById("l3_pair", out var byId));
        Assert.Same(second, byType);
        Assert.Same(second, byId);
        Assert.Single(CustomOutpostRegistry.All, d => d.Id == "l3_pair");
    }
}
