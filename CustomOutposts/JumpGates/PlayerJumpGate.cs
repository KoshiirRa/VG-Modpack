using Source.Galaxy;
using Source.Galaxy.POI;

namespace CustomOutposts.JumpGates;

/// <summary>
/// A jump gate built by a Jump Gate Outpost. It is an ordinary <see cref="JumpGate"/> to the game (travel, the
/// gate scene, map lines and route finding all run on vanilla code; like any gate it reports the system owner as its
/// faction), with two differences:
/// <list type="bullet">
/// <item>It is never written to the save (<see cref="persistent"/> is false), so a save never holds a gate the
/// unmodded game cannot load. Gates are rebuilt from the outposts' <c>jumpGateData</c> when a save loads.</item>
/// <item>NPC route finding may only use it for player and allied traffic (see <c>JumpGatePatches</c>).</item>
/// </list>
/// It deliberately does not derive from <see cref="EmbassyJumpgate"/>: the game's Conquest storyteller finds and
/// re-links or deletes embassy gates in faction systems, which would take over player gates.
/// </summary>
public sealed class PlayerJumpGate : JumpGate
{
    /// <summary>Guid of the Jump Gate Outpost that keeps this gate.</summary>
    public string OwnerStationGuid { get; set; } = string.Empty;

    /// <summary>Guid of the Jump Gate Outpost at the other end of the link.</summary>
    public string PartnerStationGuid { get; set; } = string.Empty;

    /// <summary>
    /// True for the permanent links of the Subspace Frontier ("Subspace Wormhole"). They belong to the Frontier, not to a
    /// Jump Gate Outpost: no outpost keeps them, they never carry NPC traffic, and unlike outpost links they extend
    /// Depot reach into the Frontier sector.
    /// </summary>
    public bool IsFrontierLink { get; set; }

    public override bool persistent => false;

    // Vanilla gates read "@MapPOIJumpGate"; the default would build a key from this class name.
    public override string typeName => IsFrontierLink ? "Subspace Wormhole" : "@MapPOIJumpGate";

    public bool IsOpen => jumpgateOpen;

    /// <summary>Opens or locks this end only (vanilla <c>UnlockJumpgate</c> also fires story mission triggers by system name).</summary>
    public void SetOpen(bool open) => jumpgateOpen = open;
}
