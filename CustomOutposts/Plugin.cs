using BepInEx;
using BepInEx.Logging;
using CustomOutposts.Academy;
using CustomOutposts.AnomalyGenerator;
using CustomOutposts.Barracks;
using CustomOutposts.CommsBeacon;
using CustomOutposts.Core;
using CustomOutposts.Depot;
using CustomOutposts.JumpGates;
using CustomOutposts.Recycler;
using CustomOutposts.SubspaceFrontier;
using HarmonyLib;

namespace CustomOutposts;

[BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
// Soft: load after OutpostLeasing when it is installed, so outpost types can be kept out of allied leased space.
[BepInDependency(LeasingExclusion.LeasingPluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BaseUnityPlugin
{
    internal static ManualLogSource Log { get; private set; }
    internal static DepotOutpostConfig DepotConfig { get; private set; }
    internal static DepotOutpostDefinition DepotDefinition { get; private set; }
    internal static OfficerAcademyConfig AcademyConfig { get; private set; }
    internal static OfficerAcademyDefinition AcademyDefinition { get; private set; }
    internal static CrewBarracksConfig BarracksConfig { get; private set; }
    internal static CrewBarracksDefinition BarracksDefinition { get; private set; }
    internal static RecyclerConfig RecyclerConfig { get; private set; }
    internal static RecyclerDefinition RecyclerDefinition { get; private set; }
    internal static AnomalyGeneratorConfig AnomalyConfig { get; private set; }
    internal static AnomalyGeneratorDefinition AnomalyDefinition { get; private set; }
    internal static JumpGateConfig JumpGateConfig { get; private set; }
    internal static JumpGateDefinition JumpGateDefinition { get; private set; }
    internal static SubspaceFrontierConfig FrontierConfig { get; private set; }
    internal static CommsBeaconConfig CommsBeaconConfig { get; private set; }
    internal static CommsBeaconDefinition CommsBeaconDefinition { get; private set; }

    private Harmony _harmony;

    private void Awake()
    {
        Log = Logger;
        DepotConfig = new DepotOutpostConfig(Config);
        DepotDefinition = new DepotOutpostDefinition(DepotConfig);
        AcademyConfig = new OfficerAcademyConfig(Config);
        AcademyDefinition = new OfficerAcademyDefinition(AcademyConfig);
        BarracksConfig = new CrewBarracksConfig(Config);
        BarracksDefinition = new CrewBarracksDefinition(BarracksConfig);
        RecyclerConfig = new RecyclerConfig(Config);
        RecyclerDefinition = new RecyclerDefinition(RecyclerConfig);
        AnomalyConfig = new AnomalyGeneratorConfig(Config);
        AnomalyDefinition = new AnomalyGeneratorDefinition(AnomalyConfig);
        JumpGateConfig = new JumpGateConfig(Config);
        JumpGateDefinition = new JumpGateDefinition(JumpGateConfig);
        FrontierConfig = new SubspaceFrontierConfig(Config);
        CommsBeaconConfig = new CommsBeaconConfig(Config);
        CommsBeaconDefinition = new CommsBeaconDefinition(CommsBeaconConfig);

        CustomOutpostRegistry.Register(DepotDefinition);
        CustomOutpostRegistry.Register(AcademyDefinition);
        CustomOutpostRegistry.Register(BarracksDefinition);
        CustomOutpostRegistry.Register(RecyclerDefinition);
        CustomOutpostRegistry.Register(AnomalyDefinition);
        CustomOutpostRegistry.Register(JumpGateDefinition);
        CustomOutpostRegistry.Register(CommsBeaconDefinition);

        if (LeasingExclusion.TryRegisterDisallowedType(AnomalyDefinition.StationType, AnomalyGeneratorDefinition.LeasingRefusal))
            Log.LogInfo("Anomaly Generator excluded from allied-space leasing (OutpostLeasing).");

        _harmony = new Harmony(MyPluginInfo.PLUGIN_GUID);
        _harmony.PatchAll();

        Log.LogInfo($"Plugin {MyPluginInfo.PLUGIN_GUID} v{MyPluginInfo.PLUGIN_VERSION} loaded ({CustomOutpostRegistry.All.Count} custom outpost type(s) registered).");
    }

    private void OnDestroy()
    {
        _harmony?.UnpatchSelf();
    }
}
