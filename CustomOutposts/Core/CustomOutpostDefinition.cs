using System;
using System.Collections.Generic;
using Behaviour.UI.Spacestation.Location.StationWindow;
using LightJson;
using Source.Galaxy;
using Source.Galaxy.POI;
using Source.UI.Tooltip;
using UnityEngine;

namespace CustomOutposts.Core;

/// <summary>
/// Declarative descriptor for a custom player outpost type.
/// Register instances with <see cref="CustomOutpostRegistry"/> to integrate a new
/// outpost type across build UI, costs, storage, tooltips, tier upgrades, and save persistence.
/// </summary>
public abstract class CustomOutpostDefinition
{
    /// <summary>
    /// Stable string identifier persisted in save JSON under "customOutpostType" (e.g. "depot").
    /// </summary>
    public abstract string Id { get; }

    /// <summary>
    /// High non-colliding enum value (100+) used in-memory as a <see cref="PlayerStationType"/>.
    /// </summary>
    public abstract PlayerStationType StationType { get; }

    /// <summary>
    /// Vanilla <see cref="PlayerStationType"/> written into the standard "stationType" JSON field
    /// so uninstalling the mod never crashes <c>Enum.Parse&lt;PlayerStationType&gt;</c> or loses storage.
    /// </summary>
    public virtual PlayerStationType VanillaSaveFallback => PlayerStationType.ConstructionYard;

    /// <summary>
    /// Vanilla <see cref="PlayerStationType"/> whose icon sprite is reused in StationIconSet / PoiIconLibrary
    /// when <see cref="CustomIconKey"/> is null.
    /// </summary>
    public virtual PlayerStationType IconFallbackType => PlayerStationType.Trading;

    /// <summary>
    /// Optional <c>PoiIconLibrary</c> key (e.g. <c>"SystemHexagon"</c>) to use directly as this outpost's icon
    /// across Build Popup, Empire tabs, Station Management, and tooltips.
    /// </summary>
    public virtual string CustomIconKey => null;

    /// <summary>
    /// Display name used in build menus, map search, and station headers (e.g. "Depot").
    /// </summary>
    public abstract string DisplayName { get; }

    /// <summary>
    /// Build popup card title (e.g. "Depot Outpost").
    /// </summary>
    public virtual string BuildTitle => DisplayName + " Outpost";

    /// <summary>
    /// Build popup description explaining what the outpost does across tiers.
    /// </summary>
    public abstract string BuildDescription { get; }

    /// <summary>
    /// Accent color used in cards, icons, and badges.
    /// </summary>
    public abstract Color AccentColor { get; }

    /// <summary>
    /// Signature material part (10% of build/upgrade material value) for <c>StationCostCalculator</c>.
    /// </summary>
    public abstract string SignaturePart { get; }

    /// <summary>
    /// Maximum number of this custom outpost type allowed per star system (0 or less = no special per-type cap).
    /// </summary>
    public virtual int MaxPerSystem => 1;

    /// <summary>
    /// Maximum tier for this outpost type (defaults to <see cref="PlayerStation.MaxTier"/> = 5).
    /// </summary>
    public virtual int MaxTier => PlayerStation.MaxTier;

    /// <summary>
    /// Set to true if your outpost registers its own dedicated <c>StationOperationsSection</c>
    /// inside <c>StationOptionsWindow</c>, so the default <c>CustomOutpostOperationsSection</c> yields to it.
    /// </summary>
    public virtual bool HasDedicatedOperationsSection => false;

    /// <summary>
    /// Optional override for material storage capacity (m³) at the given tier (1..MaxTier).
    /// </summary>
    public abstract float? GetMaterialCapacityAtTier(int tier);

    /// <summary>
    /// Optional custom refusal message (already localized text) if this outpost type cannot be built in <paramref name="system"/>.
    /// Return null when allowed.
    /// </summary>
    public virtual string GetPlacementRefusal(SystemMapData system) => null;

    /// <summary>
    /// Populate tier upgrade comparison rows shown in the Station Window upgrade preview.
    /// </summary>
    public virtual void AddTierChangeRows(List<StationTierChangeRow> rows, int currentTier, int nextTier)
    {
    }

    /// <summary>
    /// Populate extra tooltip rows when hovering this outpost on the galaxy map or empire list.
    /// </summary>
    public virtual void AddTooltipRows(PlayerStation station, TooltipCard card)
    {
    }

    /// <summary>
    /// Evaluate the operational <see cref="PlayerStationState"/> for this custom outpost type.
    /// Return null to fall back to vanilla status evaluation.
    /// </summary>
    public virtual PlayerStationState? EvaluateStatus(PlayerStation station) => null;

    /// <summary>
    /// Called when an outpost of this type is dismantled or destroyed so the definition can clean up or redirect routes.
    /// </summary>
    public virtual void OnStationRemoved(PlayerStation station)
    {
    }

    /// <summary>
    /// Additional localization key-value pairs to inject into <c>Translation</c>.
    /// </summary>
    public virtual IEnumerable<KeyValuePair<string, string>> GetLocalizationEntries()
    {
        yield break;
    }

    /// <summary>
    /// Optional hook to serialize custom per-station state into <paramref name="data"/>
    /// (written under an outpost-specific JSON key ignored by vanilla if uninstalled).
    /// </summary>
    public virtual void WriteCustomData(PlayerStation station, JsonObject data)
    {
    }

    /// <summary>
    /// Optional hook to restore custom per-station state from <paramref name="data"/>.
    /// </summary>
    public virtual void ReadCustomData(PlayerStation station, JsonObject data)
    {
    }
}
