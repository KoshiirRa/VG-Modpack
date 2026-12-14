using BepInEx.Configuration;

namespace CustomEquipment
{
    public sealed class CustomEquipmentConfig
    {
        public ConfigEntry<bool> EnableLargeMicrocellSwarm { get; }
        public ConfigEntry<float> LargeSwarmPowerMultiplier { get; }
        public ConfigEntry<float> LargeSwarmBurstMultiplier { get; }
        public ConfigEntry<float> LargeSwarmMagMultiplier { get; }
        public ConfigEntry<float> LargeSwarmRangeMultiplier { get; }
        public ConfigEntry<float> LargeSwarmReloadMultiplier { get; }
        public ConfigEntry<float> LargeSwarmVisualScale { get; }
        public ConfigEntry<float> LargeSwarmRecipeMaterialMultiplier { get; }

        public CustomEquipmentConfig(ConfigFile config)
        {
            EnableLargeMicrocellSwarm = config.Bind(
                "LargeMicrocellSwarm",
                "Enabled",
                true,
                "Enable the Size 3 (Large) Microcell Swarm Launcher turret, loot/shop spawns, and craftable blueprint.");

            LargeSwarmPowerMultiplier = config.Bind(
                "LargeMicrocellSwarm",
                "PowerScaleMultiplier",
                1.5f,
                "Main CombatPower multiplier relative to Medium Microcell Swarm (1.5 matches vanilla Medium->Large 2.0->3.0 turretEquivalentRating).");

            LargeSwarmBurstMultiplier = config.Bind(
                "LargeMicrocellSwarm",
                "BurstAmountMultiplier",
                1.5f,
                "Salvo burst count multiplier relative to Medium Microcell Swarm (minimum 25 missiles per salvo).");

            LargeSwarmMagMultiplier = config.Bind(
                "LargeMicrocellSwarm",
                "MagSizeMultiplier",
                1.5f,
                "Magazine capacity multiplier relative to Medium Microcell Swarm (minimum 150 rounds).");

            LargeSwarmRangeMultiplier = config.Bind(
                "LargeMicrocellSwarm",
                "RangeMultiplier",
                1.15f,
                "Weapon range multiplier relative to Medium Microcell Swarm.");

            LargeSwarmReloadMultiplier = config.Bind(
                "LargeMicrocellSwarm",
                "ReloadDelayMultiplier",
                1.15f,
                "Reload delay multiplier relative to Medium Microcell Swarm for salvo balance.");

            LargeSwarmVisualScale = config.Bind(
                "LargeMicrocellSwarm",
                "VisualScaleMultiplier",
                1.25f,
                "Visual sprite/pod localScale multiplier relative to Medium Microcell Swarm.");

            LargeSwarmRecipeMaterialMultiplier = config.Bind(
                "LargeMicrocellSwarm",
                "RecipeMaterialMultiplier",
                1.5f,
                "Crafting material amount multiplier relative to RecipeMediumMicrocellSwarm.");
        }
    }
}
