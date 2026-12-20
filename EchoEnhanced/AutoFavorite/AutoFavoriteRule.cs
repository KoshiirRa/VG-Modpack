using System;
using System.Collections.Generic;
using LightJson;
using Source.Item;
using Source.SpaceShip;

namespace EchoEnhanced.AutoFavorite
{
    public sealed class SubstatRule
    {
        public int MinMatches { get; set; } = 1;
        public List<string> AnyOf { get; set; } = new List<string>();
        public List<string> RequireAll { get; set; } = new List<string>();
    }

    public sealed class AutoFavoriteRule
    {
        public string Name { get; set; } = "Unnamed Rule";
        public bool Enabled { get; set; } = true;
        /// <summary>
        /// Shopping tours set this: name patterns also match when spaces, punctuation and case are ignored, so plain
        /// English ("warp fuel", "mk xx") finds item ids and names ("WarpFuel", "Mk.XX"). Saved rules keep exact matching.
        /// </summary>
        public bool LooseNameMatch { get; set; }
        /// <summary>Shopping tours set this for named lines: with no category filter, match any category, not just equipment.</summary>
        public bool AnyCategoryWhenUnset { get; set; }
        public List<ItemCategory> Categories { get; set; } = new List<ItemCategory>();
        public List<ModuleSize> Sizes { get; set; } = new List<ModuleSize>();
        public List<string> NameContains { get; set; } = new List<string>();
        public List<string> NameExcludes { get; set; } = new List<string>();
        public Rarity? MinRarity { get; set; }
        public Rarity? MaxRarity { get; set; }
        public int? MinItemLevel { get; set; }
        public int? MaxItemLevel { get; set; }
        public bool? HasAspect { get; set; }
        public int? MinAspects { get; set; }
        public int? MaxAspects { get; set; }
        public List<string> AspectContains { get; set; } = new List<string>();
        public SubstatRule Substats { get; set; }

        public bool Matches(ModuleSnapshot mod)
        {
            if (!Enabled || mod == null) return false;

            // Category check: default to equippable categories when omitted
            if (Categories.Count > 0)
            {
                if (!Categories.Contains(mod.Category)) return false;
            }
            else if (!AnyCategoryWhenUnset && !ModuleInspector.IsEquipmentCategory(mod.Category))
            {
                return false;
            }

            // Equipment size filter
            if (Sizes.Count > 0)
            {
                if (!mod.Size.HasValue || !Sizes.Contains(mod.Size.Value)) return false;
            }

            // Rarity bounds
            if (MinRarity.HasValue && mod.Rarity < MinRarity.Value) return false;
            if (MaxRarity.HasValue && mod.Rarity > MaxRarity.Value) return false;

            // Item level bounds
            if (MinItemLevel.HasValue && mod.ItemLevel < MinItemLevel.Value) return false;
            if (MaxItemLevel.HasValue && mod.ItemLevel > MaxItemLevel.Value) return false;

            // Name contains (OR across patterns; matches displayName or identifier)
            if (NameContains.Count > 0)
            {
                bool anyName = false;
                for (int i = 0; i < NameContains.Count; i++)
                {
                    string pat = NameContains[i];
                    if (NameHas(mod.DisplayName, pat) || NameHas(mod.Identifier, pat))
                    {
                        anyName = true;
                        break;
                    }
                }
                if (!anyName) return false;
            }

            // Name excludes (if any matches, reject)
            if (NameExcludes.Count > 0)
            {
                for (int i = 0; i < NameExcludes.Count; i++)
                {
                    string pat = NameExcludes[i];
                    if (NameHas(mod.DisplayName, pat) || NameHas(mod.Identifier, pat))
                    {
                        return false;
                    }
                }
            }

            // Aspect presence & count
            if (HasAspect.HasValue)
            {
                bool has = mod.Aspects.Count > 0;
                if (has != HasAspect.Value) return false;
            }
            if (MinAspects.HasValue && mod.Aspects.Count < MinAspects.Value) return false;
            if (MaxAspects.HasValue && mod.Aspects.Count > MaxAspects.Value) return false;

            // Aspect substring match (OR across patterns against aspect Name or Description)
            if (AspectContains.Count > 0)
            {
                bool anyAspect = false;
                for (int i = 0; i < AspectContains.Count && !anyAspect; i++)
                {
                    string pat = AspectContains[i];
                    for (int j = 0; j < mod.Aspects.Count; j++)
                    {
                        var asp = mod.Aspects[j];
                        if (ContainsIgnoreCase(asp.Name, pat) || ContainsIgnoreCase(asp.Description, pat))
                        {
                            anyAspect = true;
                            break;
                        }
                    }
                }
                if (!anyAspect) return false;
            }

            // Workshop reroll-aware substats ("N of M" + optional RequireAll)
            if (Substats != null)
            {
                if (Substats.RequireAll.Count > 0)
                {
                    for (int i = 0; i < Substats.RequireAll.Count; i++)
                    {
                        if (!HasMatchingSubstat(mod.Substats, Substats.RequireAll[i]))
                        {
                            return false;
                        }
                    }
                }

                if (Substats.AnyOf.Count > 0)
                {
                    int needed = Math.Min(Math.Max(1, Substats.MinMatches), Substats.AnyOf.Count);
                    int matched = 0;
                    for (int i = 0; i < Substats.AnyOf.Count; i++)
                    {
                        if (HasMatchingSubstat(mod.Substats, Substats.AnyOf[i]))
                        {
                            matched++;
                            if (matched >= needed) break;
                        }
                    }
                    if (matched < needed) return false;
                }
            }

            return true;
        }

        private static bool HasMatchingSubstat(List<string> substats, string pattern)
        {
            for (int i = 0; i < substats.Count; i++)
            {
                if (ContainsIgnoreCase(substats[i], pattern)) return true;
            }
            return false;
        }

        private bool NameHas(string source, string value)
            => LooseNameMatch ? LooseContains(source, value) : ContainsIgnoreCase(source, value);

        /// <summary>Case-insensitive containment that also ignores spaces and punctuation ("Warp Fuel" in "WarpFuel").</summary>
        public static bool LooseContains(string source, string value)
        {
            if (ContainsIgnoreCase(source, value)) return true;
            string a = Squash(source), b = Squash(value);
            return a.Length > 0 && b.Length > 0 && a.IndexOf(b, StringComparison.Ordinal) >= 0;
        }

        private static string Squash(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new System.Text.StringBuilder(s.Length);
            foreach (char c in s) if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            return sb.ToString();
        }

        private static bool ContainsIgnoreCase(string source, string value)
        {
            if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(value)) return false;
            return source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static List<AutoFavoriteRule> ParseRulesJson(string jsonText)
        {
            var result = new List<AutoFavoriteRule>();
            if (string.IsNullOrWhiteSpace(jsonText)) return result;

            JsonValue root = JsonValue.Parse(jsonText);
            JsonArray arr = null;
            if (root.IsJsonArray)
            {
                arr = root.AsJsonArray;
            }
            else if (root.IsJsonObject && root.AsJsonObject["rules"].IsJsonArray)
            {
                arr = root.AsJsonObject["rules"].AsJsonArray;
            }

            if (arr == null) return result;

            for (int i = 0; i < arr.Count; i++)
            {
                if (!arr[i].IsJsonObject) continue;
                result.Add(ParseSingleRule(arr[i].AsJsonObject, i));
            }

            return result;
        }

        public static AutoFavoriteRule ParseSingleRule(JsonObject obj, int index = 0)
        {
            var rule = new AutoFavoriteRule
            {
                Name = obj["name"].IsString ? obj["name"].AsString : $"Rule #{index + 1}",
                Enabled = !obj["enabled"].IsBoolean || obj["enabled"].AsBoolean
            };

            if (obj["categories"].IsJsonArray)
            {
                foreach (var v in obj["categories"].AsJsonArray)
                {
                    if (v.IsString && Enum.TryParse(v.AsString, true, out ItemCategory cat))
                        rule.Categories.Add(cat);
                }
            }

            if (obj["sizes"].IsJsonArray)
            {
                foreach (var v in obj["sizes"].AsJsonArray)
                {
                    if (v.IsString && Enum.TryParse(v.AsString, true, out ModuleSize sz))
                        rule.Sizes.Add(sz);
                }
            }

            ReadStringArray(obj["nameContains"], rule.NameContains);
            ReadStringArray(obj["nameExcludes"], rule.NameExcludes);
            ReadStringArray(obj["aspectContains"], rule.AspectContains);

            if (obj["minRarity"].IsString && Enum.TryParse(obj["minRarity"].AsString, true, out Rarity minR))
                rule.MinRarity = minR;
            if (obj["maxRarity"].IsString && Enum.TryParse(obj["maxRarity"].AsString, true, out Rarity maxR))
                rule.MaxRarity = maxR;

            if (obj["minItemLevel"].IsNumber) rule.MinItemLevel = obj["minItemLevel"].AsInteger;
            if (obj["maxItemLevel"].IsNumber) rule.MaxItemLevel = obj["maxItemLevel"].AsInteger;
            if (obj["hasAspect"].IsBoolean) rule.HasAspect = obj["hasAspect"].AsBoolean;
            if (obj["minAspects"].IsNumber) rule.MinAspects = obj["minAspects"].AsInteger;
            if (obj["maxAspects"].IsNumber) rule.MaxAspects = obj["maxAspects"].AsInteger;

            if (obj["substats"].IsJsonObject)
            {
                var subObj = obj["substats"].AsJsonObject;
                var sr = new SubstatRule();
                if (subObj["minMatches"].IsNumber) sr.MinMatches = subObj["minMatches"].AsInteger;
                ReadStringArray(subObj["anyOf"], sr.AnyOf);
                ReadStringArray(subObj["requireAll"], sr.RequireAll);
                rule.Substats = sr;
            }

            return rule;
        }

        private static void ReadStringArray(JsonValue val, List<string> target)
        {
            if (!val.IsJsonArray) return;
            foreach (var item in val.AsJsonArray)
            {
                if (item.IsString && !string.IsNullOrWhiteSpace(item.AsString))
                {
                    target.Add(item.AsString.Trim());
                }
            }
        }
    }
}
