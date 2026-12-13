using System.Collections.Generic;
using System.Linq;
using Behavior.UI.GalaxyMap;
using Behaviour.UI.Shared;
using Behaviour.UI.Spacestation.Location.StationWindow;
using CustomOutposts.Academy;
using CustomOutposts.Barracks;
using CustomOutposts.Core;
using CustomOutposts.Depot;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.Util;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace CustomOutposts.UI;

/// <summary>
/// Operations section hosted inside <c>StationOptionsWindow.operationsAnchor</c> for all registered custom outpost types.
/// Prevents StationOptionsWindow.ShowOperationsSection from throwing when opening a custom outpost and renders
/// live operational telemetry (for Depot Outposts: status, storage, hop reach, connected sectors, and linked depots).
/// </summary>
public sealed class CustomOutpostOperationsSection : StationOperationsSection
{
    private TMP_Text _statusLine;
    private TMP_Text _reachLine;
    private TMP_Text _sectorsLine;
    private TMP_Text _depotsLine;
    private bool _built;

    public override bool AppliesTo(PlayerStation candidate)
    {
        return candidate != null
            && CustomOutpostRegistry.IsCustom(candidate.stationType)
            && !OfficerAcademyService.IsAcademy(candidate)
            && !CrewBarracksService.IsBarracks(candidate);
    }

    public override string GetTitle(PlayerStation candidate)
    {
        if (candidate != null && CustomOutpostRegistry.TryGet(candidate.stationType, out var def))
            return def.BuildTitle + " Operations";
        return "Outpost Operations";
    }

    public override string GetTitleMeta(PlayerStation candidate)
    {
        if (candidate == null || !DepotOutpostService.IsDepotOutpost(candidate))
            return null;

        int hops = Plugin.DepotConfig.GetSectorHops(candidate.tier);
        return DepotOutpostDefinition.FormatHopReach(hops);
    }

    private void EnsureUi()
    {
        if (_built) return;
        _built = true;

        var rect = transform as RectTransform ?? gameObject.AddComponent<RectTransform>();
        var vlg = gameObject.GetComponent<VerticalLayoutGroup>() ?? gameObject.AddComponent<VerticalLayoutGroup>();
        vlg.spacing = 6f;
        vlg.padding = new RectOffset(4, 4, 4, 4);
        vlg.childControlWidth = true;
        vlg.childControlHeight = true;
        vlg.childForceExpandWidth = true;
        vlg.childForceExpandHeight = false;

        _statusLine = FleetBarParts.AddLine(rect, "", 13f, ColorHelper.offWhite, (TextAlignmentOptions)4097);
        _reachLine = FleetBarParts.AddLine(rect, "", 13f, ColorHelper.supplyDepot, (TextAlignmentOptions)4097);
        _sectorsLine = FleetBarParts.AddLine(rect, "", 12f, ColorHelper.poiTooltipMuted, (TextAlignmentOptions)4097);
        _sectorsLine.enableWordWrapping = true;
        _depotsLine = FleetBarParts.AddLine(rect, "", 12f, ColorHelper.poiTooltipMuted, (TextAlignmentOptions)4097);
        _depotsLine.enableWordWrapping = true;
    }

    protected override void Refresh()
    {
        if (station == null) return;
        EnsureUi();

        if (!DepotOutpostService.IsDepotOutpost(station))
        {
            _statusLine.text = CustomOutpostRegistry.TryGet(station.stationType, out var def)
                ? def.BuildDescription
                : "Operational";
            _reachLine.gameObject.SetActive(false);
            _sectorsLine.gameObject.SetActive(false);
            _depotsLine.gameObject.SetActive(false);
            return;
        }

        _reachLine.gameObject.SetActive(true);
        _sectorsLine.gameObject.SetActive(true);
        _depotsLine.gameObject.SetActive(true);

        bool active = DepotOutpostService.IsActiveDepotOutpost(station);
        if (DepotOutpostService.IsRaided(station))
        {
            _statusLine.text = "Status: Paused (Under Raid)";
            _statusLine.color = ColorHelper.red90;
        }
        else if (!station.useDepot)
        {
            _statusLine.text = "Status: Disabled (toggle Use Supply Depot below to re-enable)";
            _statusLine.color = ColorHelper.boringGrey;
        }
        else if (!active)
        {
            _statusLine.text = "Status: Sector Supply Network is turned off";
            _statusLine.color = ColorHelper.boringGrey;
        }
        else if (station.isUpgrading)
        {
            _statusLine.text = $"Status: Active at Tier {station.tier} (Upgrading to Tier {station.tier + 1})";
            _statusLine.color = ColorHelper.greenish;
        }
        else
        {
            _statusLine.text = "Status: Active — serving nearest-first exports and supply pulls";
            _statusLine.color = ColorHelper.greenish;
        }

        int hops = Plugin.DepotConfig.GetSectorHops(station.tier);
        string hopDesc = hops <= 0
            ? "Home sector only (upgrade to Tier 4 for +1 neighbor sector, Tier 5 for +2)"
            : $"{DepotOutpostDefinition.FormatHopReach(hops)} (transitive bridging {(Plugin.DepotConfig.EnableTransitiveBridging.Value ? "ON" : "OFF")})";
        _reachLine.text = $"Network Reach: {hopDesc}";

        var sector = station.system?.sector;
        if (sector != null)
        {
            var clusterGuids = DepotNetworkGraph.GetConnectedSectorCluster(sector);
            var sectorNames = clusterGuids
                .Select(DepotNetworkGraph.GetSectorByGuid)
                .Where(s => s != null)
                .Select(s => s.name)
                .OrderBy(n => n)
                .ToList();

            string preview = sectorNames.Count <= 8
                ? string.Join(", ", sectorNames)
                : string.Join(", ", sectorNames.Take(8)) + $" (+{sectorNames.Count - 8} more)";
            _sectorsLine.text = $"Connected Sectors ({sectorNames.Count}): {preview}";

            var linkedDepots = DepotNetworkGraph.GetReachableDepotsNearestFirst(station.system, excludeStation: station);
            if (linkedDepots.Count == 0)
            {
                _depotsLine.text = "Linked Depots: None (sole active depot in this cluster)";
            }
            else
            {
                var names = linkedDepots.Take(6).Select(d => d.name).ToList();
                string depotPreview = linkedDepots.Count <= 6
                    ? string.Join(", ", names)
                    : string.Join(", ", names) + $" (+{linkedDepots.Count - 6} more)";
                _depotsLine.text = $"Linked Depots ({linkedDepots.Count}): {depotPreview}";
            }
        }
        else
        {
            _sectorsLine.text = "Connected Sectors: Unknown";
            _depotsLine.text = "";
        }
    }
}
