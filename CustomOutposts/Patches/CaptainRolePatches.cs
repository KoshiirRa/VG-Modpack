using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Behaviour.UI;
using Behaviour.UI.FleetCaptains;
using HarmonyLib;
using Source.Personnel;
using Source.Util;

namespace CustomOutposts.Patches;

[HarmonyPatch]
internal static class CaptainRolePatches
{
    private static readonly FieldInfo ProfessionField =
        AccessTools.Field(typeof(OfficerData), nameof(OfficerData.profession));

    private static readonly MethodInfo ProfessionDisplayName =
        AccessTools.Method(typeof(RarityExtensions), nameof(RarityExtensions.GetDisplayName), new[] { typeof(Profession) });

    private static readonly MethodInfo AddProfessionTerms =
        AccessTools.Method(typeof(OfficerSearch), "AddProfessionTerms");

    // CaptainsLocal.OnOfficerSelected appends the rank count to the role label set by UpdateOfficerHeader.
    [HarmonyTargetMethods]
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(OfficerPanelBase), "UpdateOfficerHeader");
        yield return AccessTools.Method(typeof(CrewRowItem), "SetLabels");
        yield return AccessTools.Method(typeof(OfficerPanelBase), "CompareOfficers");
        yield return AccessTools.Method(typeof(OfficerSearch), nameof(OfficerSearch.BuildTerms));
    }

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> ReplaceProfessionReads(
        IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        var (originalCall, replacementName, expectedCount) = original.Name switch
        {
            nameof(OfficerSearch.BuildTerms) => (AddProfessionTerms, nameof(AddRoleTerms), 1),
            "CompareOfficers" => (ProfessionDisplayName, nameof(RoleSortName), 2),
            _ => (ProfessionDisplayName, nameof(RoleDisplayName), 1)
        };
        var codes = new List<CodeInstruction>(instructions);
        var matches = new List<int>();
        for (int i = 0; i < codes.Count - 1; i++)
        {
            if (codes[i].LoadsField(ProfessionField) && codes[i + 1].Calls(originalCall))
                matches.Add(i);
        }

        if (matches.Count != expectedCount)
        {
            Plugin.Log?.LogWarning($"Could not update captain roles in {original.DeclaringType.Name}.{original.Name}.");
            return codes;
        }

        var replacement = AccessTools.Method(typeof(CaptainRolePatches), replacementName);
        foreach (int index in matches)
        {
            // Leave the OfficerData on the stack and preserve instruction labels and exception blocks.
            codes[index].opcode = OpCodes.Nop;
            codes[index].operand = null;
            codes[index + 1].operand = replacement;
        }
        return codes;
    }

    private static string RoleDisplayName(OfficerData officer) =>
        officer.isShipCaptain ? ShipCaptainUi.TypeName(officer) : officer.profession.GetDisplayName();

    private static string RoleSortName(OfficerData officer) =>
        officer.isShipCaptain ? ShipCaptainUi.TreeName(officer.captainTree) : officer.profession.GetDisplayName();

    private static void AddRoleTerms(List<string> terms, OfficerData officer)
    {
        if (officer.isShipCaptain)
        {
            terms.Add(ShipCaptainUi.TypeName(officer));
            if (officer.captainVariant != ShipCaptainVariant.Regular)
                terms.Add(ShipCaptainUi.TreeName(officer.captainTree));
            return;
        }

        OfficerProfessionSearch.AddTerms(terms, officer.profession);
    }

    private static class OfficerProfessionSearch
    {
        internal static readonly Action<List<string>, Profession> AddTerms =
            AccessTools.MethodDelegate<Action<List<string>, Profession>>(AddProfessionTerms);
    }
}
