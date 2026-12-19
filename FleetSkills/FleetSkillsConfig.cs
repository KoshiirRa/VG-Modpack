using BepInEx.Configuration;
using FleetSkills.Doctrine;

namespace FleetSkills;

public sealed class FleetSkillsConfig
{
    public ConfigEntry<bool> EnableEmpireDoctrine { get; }
    public ConfigEntry<float> GlobalScaleMultiplier { get; }
    public ConfigEntry<float> DoctrineRespecCostMultiplier { get; }
    public ConfigEntry<bool> DebugLogging { get; }

    public FleetSkillsConfig(ConfigFile config)
    {
        EnableEmpireDoctrine = config.Bind("EmpireDoctrine", "EnableEmpireDoctrine", true,
            "Show the Empire Doctrine tab in the Empire window and apply its effects. When false, the tab and every effect are off, but saved ranks are kept in the save.");

        GlobalScaleMultiplier = config.Bind("General", "GlobalScaleMultiplier", 1.0f,
            new ConfigDescription(
                "Multiplies every numeric Empire Doctrine effect. Slot, hop and captain bonuses round to whole numbers. Reductions clamp so no cost, interval or damage reaches zero.",
                new AcceptableValueRange<float>(DoctrineEffects.MinScale, DoctrineEffects.MaxScale)));

        DoctrineRespecCostMultiplier = config.Bind("EmpireDoctrine", "DoctrineRespecCostMultiplier", 1.0f,
            new ConfigDescription(
                "Scales the credit cost of an Empire Doctrine respec. 0 makes respec free (no credits and no Vanguard Marks).",
                new AcceptableValueRange<float>(0f, 100f)));

        DebugLogging = config.Bind("General", "DebugLogging", false,
            "Log doctrine purchases, respecs, save/load and effect hooks.");
    }

    public float Scale => DoctrineEffects.ClampScale(GlobalScaleMultiplier.Value);
}
