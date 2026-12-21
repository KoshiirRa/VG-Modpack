using System;
using System.Collections.Generic;

namespace EchoEnhanced.CraftPlanner
{
    // Plain-data inputs for the craft planner. Nothing in this folder references game or Unity types, so the planner
    // can be unit-tested with fixtures. The game adapter (CraftPlannerAdapter) fills these on the main thread.

    /// <summary>One item the plan may need: an ingredient, a refined canister or an ore.</summary>
    public sealed class PlanItem
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        /// <summary>Volume of one unit in m³ (used for freight quotes).</summary>
        public double M3 { get; set; }
        /// <summary>True for refined-material canisters (recipes ask for a per-unit amount, rounded up per batch).</summary>
        public bool IsCanister { get; set; }
        /// <summary>False when Global Depots can never ship it (mission items, anything failing CargoRunEntry.CanShip).</summary>
        public bool Shippable { get; set; } = true;
        /// <summary>True when a crafted copy is delivered to the global Armory, which the Forge can't consume from.</summary>
        public bool LandsInArmory { get; set; }
    }

    public sealed class PlanItemQty
    {
        public string ItemId { get; set; } = string.Empty;
        public int Count { get; set; }

        public PlanItemQty() { }
        public PlanItemQty(string itemId, int count) { ItemId = itemId; Count = count; }
    }

    /// <summary>A refined-material ingredient: an amount per crafted unit, paid in whole canisters per batch.</summary>
    public sealed class PlanMaterialInput
    {
        public string CanisterItemId { get; set; } = string.Empty;
        public double AmountPerUnit { get; set; }

        public PlanMaterialInput() { }
        public PlanMaterialInput(string canisterItemId, double amountPerUnit) { CanisterItemId = canisterItemId; AmountPerUnit = amountPerUnit; }
    }

    /// <summary>One exact recipe variant (sub-recipe), with amounts already resolved at its adjusted output level.</summary>
    public sealed class PlanRecipe
    {
        public string Id { get; set; } = string.Empty;
        public string ParentId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        /// <summary>Display name of what one craft produces (e.g. "Railgun [Large]").</summary>
        public string ResultName { get; set; } = string.Empty;
        public string Rarity { get; set; } = string.Empty;
        /// <summary>Adjusted output level the Forge would use right now.</summary>
        public int Level { get; set; }
        public string Category { get; set; } = string.Empty;
        /// <summary>True when the recipe is in the player's normal recipe list (starter, skill, blueprint or mission).</summary>
        public bool Unlocked { get; set; }
        /// <summary>True for recipes added by another mod (e.g. CustomEquipment). These are not validated by the planner yet.</summary>
        public bool Custom { get; set; }
        /// <summary>Recipe crafting time per unit before the site's crafting speed.</summary>
        public double CraftSeconds { get; set; }
        /// <summary>Recipe crafting cost per unit before the site's fee share.</summary>
        public long CraftCost { get; set; }
        /// <summary>Stackable template items one craft yields. Rolled equipment results are not listed (they can't be ingredients).</summary>
        public List<PlanItemQty> Outputs { get; set; } = new List<PlanItemQty>();
        /// <summary>Item ingredients per craft.</summary>
        public List<PlanItemQty> ItemInputs { get; set; } = new List<PlanItemQty>();
        /// <summary>Refined-material ingredients per craft.</summary>
        public List<PlanMaterialInput> MaterialInputs { get; set; } = new List<PlanMaterialInput>();
    }

    public sealed class PlanOreProduct
    {
        public string ItemId { get; set; } = string.Empty;
        /// <summary>Base yield per ore unit before the refinery's yield bonus. No critical refines are assumed.</summary>
        public double YieldPerUnit { get; set; }

        public PlanOreProduct() { }
        public PlanOreProduct(string itemId, double yieldPerUnit) { ItemId = itemId; YieldPerUnit = yieldPerUnit; }
    }

    /// <summary>An ore a Refinery can turn into canisters (or 1:1 into an item).</summary>
    public sealed class PlanOre
    {
        public string ItemId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        /// <summary>Seconds per ore unit before the site's refinery speed.</summary>
        public double RefineSeconds { get; set; }
        /// <summary>Refining cost per ore unit before the site's fee share.</summary>
        public long RefineCost { get; set; }
        public List<PlanOreProduct> Products { get; set; } = new List<PlanOreProduct>();
        /// <summary>Set when the ore refines 1:1 into an item instead of canisters.</summary>
        public string RefinesIntoItemId { get; set; } = string.Empty;
    }

    public enum PlanSiteKind
    {
        SelectedForge = 0,
        Forge = 1,
        Refinery = 2,
        Outpost = 3,
        Depot = 4,
        NpcStation = 5
    }

    /// <summary>A station that holds stock or could run a step.</summary>
    public sealed class PlanSite
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string SystemName { get; set; } = string.Empty;
        public PlanSiteKind Kind { get; set; }
        public int Tier { get; set; }
        /// <summary>False while raided, under construction, upgrading or with a suspended lease. Such sites run no steps.</summary>
        public bool Operational { get; set; } = true;
        public string NotOperationalReason { get; set; } = string.Empty;
        /// <summary>Forge crafting speed multiplier (Forge.craftingSpeed). Zero when the site has no Forge.</summary>
        public double CraftSpeed { get; set; }
        /// <summary>Refinery job speed multiplier. Zero when the site has no Refinery.</summary>
        public double RefineSpeed { get; set; }
        /// <summary>Refinery yield multiplier (1 + tier bonus).</summary>
        public double RefineYield { get; set; } = 1.0;
        /// <summary>Share of the recipe/refine cost charged here (PlayerStation.GetJobFeeShare).</summary>
        public double FeeShare { get; set; } = 1.0;
        public int FreeJobSlots { get; set; }
        /// <summary>When no slot is free: seconds until the earliest running job ends (estimate).</summary>
        public double SlotWaitSeconds { get; set; }
        /// <summary>Fractional refined material already pending at this refinery, by canister item id.</summary>
        public Dictionary<string, double> PendingYield { get; set; } = new Dictionary<string, double>(StringComparer.Ordinal);

        public bool HasForge => CraftSpeed > 0.0;
        public bool HasRefinery => RefineSpeed > 0.0;
    }

    public enum PlanStockKind
    {
        /// <summary>Usable by the selected Forge now: its storage, docked holds, data inventory.</summary>
        AtForge = 0,
        /// <summary>In the Forge's drawable supply-network depot: vanilla pulls it at job start with no fee.</summary>
        SupplyDepot = 1,
        /// <summary>Station storage elsewhere that Global Depots can ship (above the outpost's keep amount).</summary>
        Remote = 2,
        /// <summary>Present but not shippable: docked holds elsewhere, data items, Armory, mission items, kept stock.</summary>
        NotShippable = 3
    }

    /// <summary>A count of one item in one physical inventory. Each lot is consumed at most once.</summary>
    public sealed class PlanStockLot
    {
        public string SiteId { get; set; } = string.Empty;
        /// <summary>Where the lot is, for display ("Station storage", "Docked hold", "Data inventory", "Armory").</summary>
        public string Location { get; set; } = string.Empty;
        public string ItemId { get; set; } = string.Empty;
        public int Count { get; set; }
        public PlanStockKind Kind { get; set; }
        /// <summary>Why a <see cref="PlanStockKind.NotShippable"/> lot can't move.</summary>
        public string Reason { get; set; } = string.Empty;
        /// <summary>Estimated seconds until a supply-depot lot reaches the Forge.</summary>
        public double ReadySeconds { get; set; }
    }

    /// <summary>A dry-run freight quote for one leg (source to destination, total m³).</summary>
    public sealed class PlanTransportQuote
    {
        public bool Ok { get; set; }
        public int Jumps { get; set; }
        public long Fee { get; set; }
        public double Seconds { get; set; }
        public string Reason { get; set; } = string.Empty;

        public static PlanTransportQuote Fail(string reason) => new PlanTransportQuote { Ok = false, Jumps = -1, Reason = reason ?? string.Empty };
    }

    public sealed class PlanLimits
    {
        /// <summary>Most jumps for a Global Depots leg (0 = unlimited).</summary>
        public int MaxJumps { get; set; }
        /// <summary>Most credits for one Global Depots leg (0 = no cap).</summary>
        public long MaxFeePerLeg { get; set; }
        /// <summary>Freight quotes may not take credits below this.</summary>
        public long CreditReserve { get; set; }
        public long Credits { get; set; }
        /// <summary>Deepest ingredient chain expanded below the chosen recipe.</summary>
        public int MaxDepth { get; set; } = 8;
        /// <summary>Most distinct items expanded in one plan.</summary>
        public int MaxNodes { get; set; } = 200;
        /// <summary>Largest quantity one plan may request.</summary>
        public int MaxQuantity { get; set; } = 10000;
        /// <summary>
        /// Shortest Forge job a split may create, in seconds. A craft step that would take longer than twice this is
        /// started as several jobs in the selected Forge's free slots. 0 = never split.
        /// </summary>
        public double SplitMinJobSeconds { get; set; }
    }

    public sealed class CraftPlanInput
    {
        public string TargetRecipeId { get; set; } = string.Empty;
        public int Quantity { get; set; } = 1;
        public string ForgeSiteId { get; set; } = string.Empty;

        public Dictionary<string, PlanItem> Items { get; set; } = new Dictionary<string, PlanItem>(StringComparer.Ordinal);
        public List<PlanRecipe> Recipes { get; set; } = new List<PlanRecipe>();
        public List<PlanOre> Ores { get; set; } = new List<PlanOre>();
        public List<PlanSite> Sites { get; set; } = new List<PlanSite>();
        public List<PlanStockLot> Stock { get; set; } = new List<PlanStockLot>();
        public PlanLimits Limits { get; set; } = new PlanLimits();

        /// <summary>Dry-run freight quote: (sourceSiteId, destinationSiteId, m³). Never creates a route or spends credits.</summary>
        public Func<string, string, double, PlanTransportQuote> Quote { get; set; }

        /// <summary>Notes from the adapter, copied into the plan (e.g. what it could not read).</summary>
        public List<string> Notes { get; set; } = new List<string>();
    }
}
