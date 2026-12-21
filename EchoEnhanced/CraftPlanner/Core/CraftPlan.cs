using System.Collections.Generic;

namespace EchoEnhanced.CraftPlanner
{
    // Plain-data result of one planning run. The plan is advice only: nothing in it has been started, reserved or bought.

    public enum ShortageReason
    {
        /// <summary>No recipe or ore produces it and no reachable stock covers it (mining, buying and recycling are out of scope).</summary>
        RawInputUnavailable = 0,
        /// <summary>Only locked recipes (no blueprint) produce it.</summary>
        LockedRecipe = 1,
        /// <summary>Every producer needs the item itself further down the chain.</summary>
        Cycle = 2,
        /// <summary>The chain is deeper or wider than the planner's expansion bound.</summary>
        ExpansionBound = 3,
        /// <summary>A producer exists but no operational owned site can run it.</summary>
        NoSite = 4,
        /// <summary>Stock exists elsewhere but every Global Depots leg is outside the configured limits.</summary>
        Unreachable = 5
    }

    public sealed class PlanTarget
    {
        public string RecipeId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string ResultName { get; set; } = string.Empty;
        public string Rarity { get; set; } = string.Empty;
        public int Level { get; set; }
        public string Category { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public bool Unlocked { get; set; }
        public bool Custom { get; set; }
        public string ForgeSiteId { get; set; } = string.Empty;
        public string ForgeName { get; set; } = string.Empty;
        public string ForgeSystem { get; set; } = string.Empty;
    }

    /// <summary>Demand and supply for one item across the whole plan.</summary>
    public sealed class PlanLine
    {
        public string ItemId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        /// <summary>Dependency path from the chosen recipe to this item (display names).</summary>
        public List<string> Path { get; set; } = new List<string>();
        public int Depth { get; set; }
        public int Required { get; set; }
        public int FromForgeStock { get; set; }
        public int FromSupplyDepot { get; set; }
        /// <summary>Stock already at the step's own site (e.g. ore sitting at the proposed Refinery).</summary>
        public int FromSiteStock { get; set; }
        public int FromGlobalDepots { get; set; }
        /// <summary>Covered by surplus from another step (co-products, rounding).</summary>
        public int FromSurplus { get; set; }
        public int Produced { get; set; }
        public int Missing { get; set; }
        /// <summary>Planned output left over after all demand (cycle rounding, co-products).</summary>
        public int Leftover { get; set; }
        /// <summary>Copies elsewhere that can't be shipped (move manually); never counted.</summary>
        public int NotShippableElsewhere { get; set; }
        /// <summary>Id of the default producer used (recipe id or ore item id), empty for raw inputs.</summary>
        public string ProducerId { get; set; } = string.Empty;
        public string ProducerName { get; set; } = string.Empty;
        public double ReadySeconds { get; set; }
    }

    public sealed class PlanSiteOption
    {
        public string SiteId { get; set; } = string.Empty;
        public string SiteName { get; set; } = string.Empty;
        public string SystemName { get; set; } = string.Empty;
        public bool Local { get; set; }
        public bool Default { get; set; }
        public double FinishSeconds { get; set; }
        public long Fee { get; set; }
        public string Note { get; set; } = string.Empty;
    }

    public enum PlanStepKind
    {
        Craft = 0,
        Refine = 1,
        Final = 2
    }

    /// <summary>One proposed job: a recipe crafted N cycles, or an ore refined N units.</summary>
    public sealed class PlanStep
    {
        public int Index { get; set; }
        public PlanStepKind Kind { get; set; }
        /// <summary>Recipe id, or ore item id for a refine step.</summary>
        public string ProducerId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int Cycles { get; set; }
        public List<PlanItemQty> Outputs { get; set; } = new List<PlanItemQty>();
        public List<PlanItemQty> Inputs { get; set; } = new List<PlanItemQty>();
        public string SiteId { get; set; } = string.Empty;
        public string SiteName { get; set; } = string.Empty;
        public string SystemName { get; set; } = string.Empty;
        public bool Local { get; set; }
        public long Fee { get; set; }
        public double WaitSeconds { get; set; }
        public double DurationSeconds { get; set; }
        /// <summary>Estimated freight time back to the Forge when the step runs elsewhere.</summary>
        public double TransportSeconds { get; set; }
        public long TransportFee { get; set; }
        public double StartSeconds { get; set; }
        public double FinishSeconds { get; set; }
        /// <summary>All sites that could run the step, with the default marked. The plan never commits to one.</summary>
        public List<PlanSiteOption> SiteOptions { get; set; } = new List<PlanSiteOption>();
        public List<string> Notes { get; set; } = new List<string>();
        /// <summary>
        /// Set when the step is split: one entry per Forge job, all crafting at the same time in the Forge's slots.
        /// Empty when the step runs as one job.
        /// </summary>
        public List<PlanStepPart> Parts { get; set; } = new List<PlanStepPart>();
        /// <summary>How long crafting would take as one job (only set when the step is split).</summary>
        public double UnsplitSeconds { get; set; }

        /// <summary>Number of Forge jobs the step is started as (1 when not split).</summary>
        public int Jobs => Parts.Count > 1 ? Parts.Count : 1;
    }

    /// <summary>One job of a split step. The parts add up to the step, except that canisters are rounded up per job.</summary>
    public sealed class PlanStepPart
    {
        public int Cycles { get; set; }
        public List<PlanItemQty> Inputs { get; set; } = new List<PlanItemQty>();
        public List<PlanItemQty> Outputs { get; set; } = new List<PlanItemQty>();
        public long Fee { get; set; }
    }

    public sealed class PlanPullItem
    {
        public string ItemId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int Count { get; set; }
        public double M3 { get; set; }
    }

    /// <summary>A Global Depots quote: one source to one destination. Quote only, no route is created.</summary>
    public sealed class PlanPullLeg
    {
        public string SourceSiteId { get; set; } = string.Empty;
        public string SourceName { get; set; } = string.Empty;
        public string SourceSystem { get; set; } = string.Empty;
        public string SourceKind { get; set; } = string.Empty;
        public string DestinationSiteId { get; set; } = string.Empty;
        public string DestinationName { get; set; } = string.Empty;
        public int Jumps { get; set; }
        public List<PlanPullItem> Items { get; set; } = new List<PlanPullItem>();
        public double M3 { get; set; }
        public long Fee { get; set; }
        public double TransitSeconds { get; set; }
    }

    /// <summary>Stock skipped for a Global Depots leg because of the configured limits.</summary>
    public sealed class PlanRejectedSource
    {
        public string ItemId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string SourceSiteId { get; set; } = string.Empty;
        public string SourceName { get; set; } = string.Empty;
        public int Count { get; set; }
        public string Reason { get; set; } = string.Empty;
    }

    /// <summary>"Present but not shippable (move manually)".</summary>
    public sealed class PlanNotShippable
    {
        public string ItemId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string SiteId { get; set; } = string.Empty;
        public string SiteName { get; set; } = string.Empty;
        public string Location { get; set; } = string.Empty;
        public int Count { get; set; }
        public string Reason { get; set; } = string.Empty;
    }

    public sealed class PlanShortage
    {
        public string ItemId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public int Missing { get; set; }
        public ShortageReason Reason { get; set; }
        public List<string> Path { get; set; } = new List<string>();
        public string Detail { get; set; } = string.Empty;
    }

    public sealed class PlanProducerOption
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        /// <summary>"recipe" or "ore".</summary>
        public string Kind { get; set; } = string.Empty;
        public bool Locked { get; set; }
        public bool Custom { get; set; }
        public bool Cyclic { get; set; }
        public bool Default { get; set; }
        public string Note { get; set; } = string.Empty;
    }

    /// <summary>An item more than one recipe or ore can produce. The default is marked; nothing is chosen for later.</summary>
    public sealed class PlanAmbiguity
    {
        public string ItemId { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public List<string> Path { get; set; } = new List<string>();
        public List<PlanProducerOption> Candidates { get; set; } = new List<PlanProducerOption>();
    }

    public sealed class PlanTotals
    {
        public long CraftFees { get; set; }
        public long RefineFees { get; set; }
        public long FreightFees { get; set; }
        public long TotalFees => CraftFees + RefineFees + FreightFees;
        public long Credits { get; set; }
        public long CreditReserve { get; set; }
        public bool WithinReserve => Credits - TotalFees >= CreditReserve;
        public double FinishSeconds { get; set; }
        /// <summary>When steps were split: the finish time the same plan would have as one job per step. 0 otherwise.</summary>
        public double UnsplitFinishSeconds { get; set; }
        /// <summary>Steps started as more than one Forge job.</summary>
        public int SplitSteps { get; set; }
        public int CraftSteps { get; set; }
        public int RefineSteps { get; set; }
        public int PullLegs { get; set; }
        public int ShortageCount { get; set; }
        public int MissingUnits { get; set; }
    }

    public sealed class CraftPlan
    {
        /// <summary>False when no plan could be built at all (see <see cref="Message"/>).</summary>
        public bool Ok { get; set; }
        /// <summary>True when the plan has no shortages: every input is in stock, craftable or pullable within limits.</summary>
        public bool Feasible { get; set; }
        public string Message { get; set; } = string.Empty;
        public PlanTarget Target { get; set; } = new PlanTarget();
        public List<PlanLine> Lines { get; set; } = new List<PlanLine>();
        public List<PlanStep> Steps { get; set; } = new List<PlanStep>();
        public List<PlanPullLeg> Pulls { get; set; } = new List<PlanPullLeg>();
        public List<PlanRejectedSource> RejectedSources { get; set; } = new List<PlanRejectedSource>();
        public List<PlanNotShippable> NotShippable { get; set; } = new List<PlanNotShippable>();
        public List<PlanShortage> Shortages { get; set; } = new List<PlanShortage>();
        public List<PlanAmbiguity> Ambiguities { get; set; } = new List<PlanAmbiguity>();
        /// <summary>Things the planner cannot tell from static data; check them in game.</summary>
        public List<string> Unknowns { get; set; } = new List<string>();
        public List<string> Warnings { get; set; } = new List<string>();
        public PlanTotals Totals { get; set; } = new PlanTotals();

        public static CraftPlan Failure(string message) => new CraftPlan { Ok = false, Feasible = false, Message = message ?? "Plan failed." };
    }
}
