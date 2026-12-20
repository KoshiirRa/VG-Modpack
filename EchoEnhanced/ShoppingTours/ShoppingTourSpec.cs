using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using EchoEnhanced.AutoBuy;
using LightJson;
using Source.Item;
using Source.SpaceShip;

namespace EchoEnhanced.ShoppingTours
{
    /// <summary>One "buy N of X" line of a shopping tour, already validated against the strict schema.</summary>
    public sealed class ShoppingTourLine
    {
        public int Index { get; set; }
        public string Label { get; set; } = string.Empty;
        public int Quantity { get; set; }
        public List<string> NameContains { get; set; } = new List<string>();
        /// <summary>The matcher, built by the existing Auto-Buy rule parser so tours and Auto-Buy rules match items the same way.</summary>
        public AutoBuyRule Rule { get; set; }
        /// <summary>The sanitized rule JSON (only whitelisted keys), shown in the preview.</summary>
        public JsonObject RuleJson { get; set; } = new JsonObject();
    }

    public sealed class ShoppingTourSpec
    {
        public string Summary { get; set; } = string.Empty;
        public long CreditCap { get; set; }
        /// <summary>
        /// True when neither the request nor the instruction named a budget. The engine then plans against spendable
        /// credits and sets <see cref="CreditCap"/> to the planned cost plus the scouting margin.
        /// </summary>
        public bool CapIsImplicit { get; set; }
        public int MaxJumps { get; set; }
        public List<string> Stations { get; set; } = new List<string>();
        public List<ShoppingTourLine> Lines { get; set; } = new List<ShoppingTourLine>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    /// <summary>Server-side limits the untrusted LLM output is checked against.</summary>
    public sealed class ShoppingTourLimits
    {
        /// <summary>Optional hard ceiling from BepInEx config (0 = none). No tour can spend more than this.</summary>
        public long MaxCreditCap { get; set; }
        /// <summary>Hard ceiling on how far the tour may travel.</summary>
        public int MaxJumps { get; set; } = 5;
        /// <summary>Range used when the request names no jump limit (null = <see cref="MaxJumps"/>).</summary>
        public int? DefaultJumps { get; set; }
        /// <summary>Cap typed into the Web UI / Discord command, if any. Takes precedence over the instruction.</summary>
        public long? RequestedCreditCap { get; set; }
        /// <summary>Jump limit typed into the Web UI / Discord command, if any.</summary>
        public int? RequestedMaxJumps { get; set; }
    }

    /// <summary>
    /// Strict validator for the LLM's shopping-tour JSON. The model output is untrusted: unknown keys, wrong types,
    /// unknown enum values, out-of-range numbers or a cap above the user's cap are rejected instead of ignored.
    /// </summary>
    public static class ShoppingTourSpecParser
    {
        public const int MaxLines = 10;
        public const int MaxQuantityPerLine = 9999;
        public const int MaxStations = 10;
        public const int MaxTextLength = 120;

        private static readonly HashSet<string> RootKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "summary", "creditCap", "maxJumps", "stations", "items"
        };

        private static readonly HashSet<string> ItemKeys = new HashSet<string>(StringComparer.Ordinal)
        {
            "label", "quantity", "nameContains", "nameExcludes", "categories", "sizes",
            "minRarity", "maxRarity", "minItemLevel", "maxItemLevel", "maxUnitPrice", "onlyUnknownBlueprints"
        };

        /// <summary>Validates the parsed LLM object. Returns null and fills <paramref name="errors"/> on any violation.</summary>
        public static ShoppingTourSpec Parse(JsonObject root, ShoppingTourLimits limits, List<string> errors, string instruction = null)
        {
            if (errors == null) throw new ArgumentNullException(nameof(errors));
            if (limits == null) throw new ArgumentNullException(nameof(limits));
            if (root == null)
            {
                errors.Add("Tour JSON must be an object.");
                return null;
            }

            var spec = new ShoppingTourSpec();
            RejectUnknownKeys(root, RootKeys, "tour", errors);

            // Optional: small models often drop it, and it is display-only. Derived from the lines when missing.
            spec.Summary = ReadText(root, "summary", "summary", required: false, errors) ?? string.Empty;

            long? llmCap = ReadPositiveLong(root, "creditCap", "creditCap", errors);
            int? llmJumps = ReadInt(root, "maxJumps", "maxJumps", 0, 100, errors);

            ResolveCreditCap(spec, llmCap, limits, errors);
            ResolveMaxJumps(spec, llmJumps, limits);

            JsonValue stations = root["stations"];
            if (!stations.IsNull)
            {
                if (!stations.IsJsonArray)
                {
                    errors.Add("'stations' must be an array of station names.");
                }
                else if (stations.AsJsonArray.Count > MaxStations)
                {
                    errors.Add($"'stations' may list at most {MaxStations} stations.");
                }
                else
                {
                    ReadStringList(stations.AsJsonArray, "stations", spec.Stations, errors);
                }
            }

            JsonValue items = root["items"];
            if (!items.IsJsonArray || items.AsJsonArray.Count == 0)
            {
                errors.Add("'items' must be a non-empty array.");
            }
            else if (items.AsJsonArray.Count > MaxLines)
            {
                errors.Add($"A tour may contain at most {MaxLines} item lines.");
            }
            else
            {
                var arr = items.AsJsonArray;
                for (int i = 0; i < arr.Count; i++)
                {
                    var line = ParseLine(arr[i], i, errors, instruction);
                    if (line != null) spec.Lines.Add(line);
                }
            }

            if (errors.Count == 0 && string.IsNullOrWhiteSpace(spec.Summary))
            {
                var parts = new List<string>();
                foreach (var l in spec.Lines) parts.Add($"{l.Quantity} {l.Label}");
                spec.Summary = "Buy " + string.Join(", ", parts);
            }
            return errors.Count == 0 ? spec : null;
        }

        internal static string ValidateRequestedCreditCap(long cap, long ceiling)
        {
            if (cap <= 0L) return "The credit cap must be greater than zero.";
            if (ceiling > 0L && cap > ceiling)
                return $"The credit cap {Fmt(cap)} is above the configured maximum of {Fmt(ceiling)} (ShoppingTours.CreditCeiling).";
            return null;
        }

        private static void ResolveCreditCap(ShoppingTourSpec spec, long? llmCap, ShoppingTourLimits limits, List<string> errors)
        {
            long ceiling = limits.MaxCreditCap > 0L ? limits.MaxCreditCap : long.MaxValue;
            long? requested = limits.RequestedCreditCap;

            if (requested.HasValue)
            {
                string error = ValidateRequestedCreditCap(requested.Value, ceiling);
                if (error != null)
                {
                    errors.Add(error);
                    return;
                }
                if (llmCap.HasValue && llmCap.Value > requested.Value)
                {
                    errors.Add($"The parsed tour asks for a {Fmt(llmCap.Value)} cap, above the {Fmt(requested.Value)} cap you set. Rejected.");
                    return;
                }
                spec.CreditCap = llmCap.HasValue ? Math.Min(llmCap.Value, requested.Value) : requested.Value;
                return;
            }

            if (llmCap.HasValue)
            {
                if (llmCap.Value > ceiling)
                {
                    errors.Add($"The instruction's credit cap {Fmt(llmCap.Value)} is above the configured maximum of {Fmt(ceiling)} (ShoppingTours.CreditCeiling).");
                    return;
                }
                spec.CreditCap = llmCap.Value;
                return;
            }

            // No budget named: the engine plans against spendable credits, then caps at the planned cost + scouting margin.
            spec.CapIsImplicit = true;
            spec.CreditCap = ceiling == long.MaxValue ? 0L : ceiling;
        }

        private static void ResolveMaxJumps(ShoppingTourSpec spec, int? llmJumps, ShoppingTourLimits limits)
        {
            int ceiling = Math.Max(0, limits.MaxJumps);
            int chosen = limits.RequestedMaxJumps ?? llmJumps ?? Math.Min(ceiling, Math.Max(0, limits.DefaultJumps ?? ceiling));
            if (llmJumps.HasValue && limits.RequestedMaxJumps.HasValue)
            {
                chosen = Math.Min(llmJumps.Value, limits.RequestedMaxJumps.Value);
            }
            if (chosen < 0) chosen = 0;
            if (chosen > ceiling)
            {
                spec.Warnings.Add($"Jump limit {chosen} is above the configured maximum; limited to {ceiling} (ShoppingTours.MaxJumpsLimit).");
                chosen = ceiling;
            }
            spec.MaxJumps = chosen;
        }

        private static ShoppingTourLine ParseLine(JsonValue value, int index, List<string> errors, string instruction)
        {
            string where = $"items[{index}]";
            if (!value.IsJsonObject)
            {
                errors.Add($"{where} must be an object.");
                return null;
            }

            var obj = value.AsJsonObject;
            int before = errors.Count;
            RejectUnknownKeys(obj, ItemKeys, where, errors);

            var line = new ShoppingTourLine { Index = index };
            line.Label = ReadText(obj, "label", where + ".label", required: true, errors) ?? string.Empty;

            int? qty = ReadInt(obj, "quantity", where + ".quantity", 1, MaxQuantityPerLine, errors);
            if (!qty.HasValue && !obj.ContainsKey("quantity"))
            {
                errors.Add($"{where}.quantity is required.");
            }
            line.Quantity = qty ?? 0;

            var rule = new JsonObject
            {
                { "name", string.IsNullOrEmpty(line.Label) ? $"Tour line {index + 1}" : line.Label },
                { "enabled", true }
            };

            var nameContains = ReadOptionalStringArray(obj, "nameContains", where, errors);
            var nameExcludes = ReadOptionalStringArray(obj, "nameExcludes", where, errors);
            var categories = ReadEnumArray<ItemCategory>(obj, "categories", where, errors);
            var sizes = ReadEnumArray<ModuleSize>(obj, "sizes", where, errors);

            if (nameContains.Count == 0 && categories.Count == 0)
            {
                errors.Add($"{where} must name the item (nameContains) or a category (categories).");
            }

            if (instruction != null)
            {
                // The catalog proves an item exists, but only the player's instruction authorizes choosing it.
                if (nameContains.Count > 0)
                {
                    for (int t = 0; t < nameContains.Count; t++)
                    {
                        string term = nameContains[t];
                        if (MatchesRequestedTerm(instruction, term, allowShopMark: true)) continue;
                        // The model padded the player's words ("Warp Fuel" -> "Warp Fuel Cell"): keep only the words the
                        // player wrote. Two words minimum, so a padded name never collapses into a broad single word.
                        string narrowed = RequestedSubPhrase(instruction, term);
                        if (narrowed != null)
                        {
                            nameContains[t] = narrowed;
                            continue;
                        }
                        errors.Add($"{where} selected '{term}', which you did not request. Use the item's shop name and try again.");
                    }
                }
                else
                {
                    foreach (string term in categories)
                    {
                        if (!MatchesRequestedTerm(instruction, term, allowShopMark: false))
                            errors.Add($"{where} selected '{term}', which you did not request. Use the item's shop name and try again.");
                    }
                }
            }

            if (nameContains.Count > 0) { rule["nameContains"] = ToArray(nameContains); line.NameContains = nameContains; }
            if (nameExcludes.Count > 0) rule["nameExcludes"] = ToArray(nameExcludes);
            if (categories.Count > 0) rule["categories"] = ToArray(categories);
            if (sizes.Count > 0) rule["sizes"] = ToArray(sizes);

            string minRarity = ReadEnum<Rarity>(obj, "minRarity", where, errors);
            string maxRarity = ReadEnum<Rarity>(obj, "maxRarity", where, errors);
            if (minRarity != null) rule["minRarity"] = minRarity;
            if (maxRarity != null) rule["maxRarity"] = maxRarity;
            if (minRarity != null && maxRarity != null
                && Enum.TryParse(minRarity, out Rarity minR) && Enum.TryParse(maxRarity, out Rarity maxR) && minR > maxR)
            {
                errors.Add($"{where}: minRarity is above maxRarity.");
            }

            int? minLvl = ReadInt(obj, "minItemLevel", where + ".minItemLevel", 1, 1000, errors);
            int? maxLvl = ReadInt(obj, "maxItemLevel", where + ".maxItemLevel", 1, 1000, errors);
            if (minLvl.HasValue) rule["minItemLevel"] = minLvl.Value;
            if (maxLvl.HasValue) rule["maxItemLevel"] = maxLvl.Value;
            if (minLvl.HasValue && maxLvl.HasValue && minLvl.Value > maxLvl.Value)
            {
                errors.Add($"{where}: minItemLevel is above maxItemLevel.");
            }

            long? maxUnitPrice = ReadPositiveLong(obj, "maxUnitPrice", where + ".maxUnitPrice", errors);
            if (maxUnitPrice.HasValue) rule["maxPrice"] = maxUnitPrice.Value;

            JsonValue unknownBp = obj["onlyUnknownBlueprints"];
            bool onlyUnknown = false;
            if (!unknownBp.IsNull)
            {
                if (!unknownBp.IsBoolean) errors.Add($"{where}.onlyUnknownBlueprints must be true or false.");
                else onlyUnknown = unknownBp.AsBoolean;
            }
            // Auto-Buy defaults this to true when absent; a tour only skips known blueprints when asked to.
            rule["onlyUnknownBlueprints"] = onlyUnknown;

            if (errors.Count != before) return null;

            line.RuleJson = rule;

            // The shared rule matcher limits a rule with no categories to equipment. A tour line that names an
            // item without a category ("20 warp fuel cells") must match consumables too, so spell out every category.
            var matcherJson = JsonValue.Parse(rule.ToString()).AsJsonObject;
            if (categories.Count == 0)
            {
                matcherJson["categories"] = ToArray(new List<string>(Enum.GetNames(typeof(ItemCategory))));
            }
            line.Rule = AutoBuyRule.ParseSingleRule(matcherJson, index);
            // Plain-English names: "warp fuel" must also find the item id "WarpFuel".
            line.Rule.BaseRule.LooseNameMatch = true;
            // A named line ("warp fuel", "mining claim") may be any category; category-only lines keep their filter.
            line.Rule.BaseRule.AnyCategoryWhenUnset = line.NameContains.Count > 0;
            line.Rule.Enabled = true;
            return line;
        }

        /// <summary>Longest run of 2+ consecutive words of <paramref name="term"/> that the instruction contains, or null.</summary>
        internal static string RequestedSubPhrase(string instruction, string term)
        {
            // Marks are exact (Mk.XIX is not Mk.XX); a marked name is never narrowed to its family.
            if (Regex.IsMatch(term, @"(?<![\p{L}\p{N}])Mk\.?\s*(?:[IVXLCDM]+|[0-9]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return null;
            var words = term.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            for (int len = words.Length - 1; len >= 2; len--)
            {
                for (int start = 0; start + len <= words.Length; start++)
                {
                    string phrase = string.Join(" ", words, start, len);
                    if (MatchesRequestedTerm(instruction, phrase, allowShopMark: false)) return phrase;
                }
            }
            return null;
        }

        private static bool MatchesRequestedTerm(string instruction, string term, bool allowShopMark)
        {
            const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
            const string markSuffix = @"\s+Mk\.?\s*(?:[IVXLCDM]+|[0-9]+)";
            const string wordStart = @"(?<![\p{L}\p{N}])";
            const string wordEnd = @"(?:s|es)?(?![\p{L}\p{N}])";

            if (Regex.IsMatch(instruction, wordStart + Regex.Escape(term) + wordEnd, options))
                return true;
            if (!allowShopMark) return false;

            string family = Regex.Replace(term, markSuffix + "$", string.Empty, options);
            // A family request can match a stocked mark. An explicitly requested mark must match as written.
            return family.Length > 0 && family != term
                && Regex.IsMatch(instruction, wordStart + Regex.Escape(family) + wordEnd + "(?!" + markSuffix + ")", options);
        }

        // ------------------------------------------------------------------ strict readers

        private static void RejectUnknownKeys(JsonObject obj, HashSet<string> allowed, string where, List<string> errors)
        {
            foreach (var kv in obj)
            {
                if (!allowed.Contains(kv.Key))
                {
                    errors.Add($"Unknown field '{kv.Key}' in {where}.");
                }
            }
        }

        private static string ReadText(JsonObject obj, string key, string where, bool required, List<string> errors)
        {
            JsonValue v = obj[key];
            if (v.IsNull)
            {
                if (required) errors.Add($"{where} is required.");
                return null;
            }
            if (!v.IsString)
            {
                errors.Add($"{where} must be a string.");
                return null;
            }
            string s = v.AsString.Trim();
            if (required && s.Length == 0)
            {
                errors.Add($"{where} must not be empty.");
                return null;
            }
            if (s.Length > (key == "summary" ? 300 : MaxTextLength))
            {
                errors.Add($"{where} is too long.");
                return null;
            }
            return s;
        }

        private static bool IsWholeFinite(double d) => !double.IsNaN(d) && !double.IsInfinity(d) && Math.Floor(d) == d;

        private static int? ReadInt(JsonObject obj, string key, string where, int min, int max, List<string> errors)
        {
            JsonValue v = obj[key];
            if (v.IsNull) return null;
            if (!v.IsNumber || !IsWholeFinite(v.AsNumber))
            {
                errors.Add($"{where} must be a whole number.");
                return null;
            }
            double d = v.AsNumber;
            if (d < min || d > max)
            {
                errors.Add($"{where} must be between {min} and {max}.");
                return null;
            }
            return (int)d;
        }

        private static long? ReadPositiveLong(JsonObject obj, string key, string where, List<string> errors)
        {
            JsonValue v = obj[key];
            if (v.IsNull) return null;
            if (!v.IsNumber || !IsWholeFinite(v.AsNumber))
            {
                errors.Add($"{where} must be a whole number of credits.");
                return null;
            }
            double d = v.AsNumber;
            if (d <= 0 || d > 1e15)
            {
                errors.Add($"{where} must be greater than zero.");
                return null;
            }
            return (long)d;
        }

        private static List<string> ReadOptionalStringArray(JsonObject obj, string key, string where, List<string> errors)
        {
            var list = new List<string>();
            JsonValue v = obj[key];
            if (v.IsNull) return list;
            if (!v.IsJsonArray)
            {
                errors.Add($"{where}.{key} must be an array of strings.");
                return list;
            }
            if (v.AsJsonArray.Count > 10)
            {
                errors.Add($"{where}.{key} may hold at most 10 entries.");
                return list;
            }
            ReadStringList(v.AsJsonArray, $"{where}.{key}", list, errors);
            return list;
        }

        private static void ReadStringList(JsonArray arr, string where, List<string> target, List<string> errors)
        {
            for (int i = 0; i < arr.Count; i++)
            {
                var item = arr[i];
                if (!item.IsString || string.IsNullOrWhiteSpace(item.AsString))
                {
                    errors.Add($"{where}[{i}] must be a non-empty string.");
                    continue;
                }
                string s = item.AsString.Trim();
                if (s.Length > MaxTextLength)
                {
                    errors.Add($"{where}[{i}] is too long.");
                    continue;
                }
                target.Add(s);
            }
        }

        private static List<string> ReadEnumArray<T>(JsonObject obj, string key, string where, List<string> errors) where T : struct, Enum
        {
            var list = new List<string>();
            JsonValue v = obj[key];
            if (v.IsNull) return list;
            if (!v.IsJsonArray)
            {
                errors.Add($"{where}.{key} must be an array.");
                return list;
            }
            var arr = v.AsJsonArray;
            for (int i = 0; i < arr.Count; i++)
            {
                string name = arr[i].IsString ? MatchEnumName<T>(arr[i].AsString) : null;
                if (name == null)
                {
                    errors.Add($"{where}.{key}[{i}] is not a known {typeof(T).Name}.");
                    continue;
                }
                if (!list.Contains(name)) list.Add(name);
            }
            return list;
        }

        private static string ReadEnum<T>(JsonObject obj, string key, string where, List<string> errors) where T : struct, Enum
        {
            JsonValue v = obj[key];
            if (v.IsNull) return null;
            string name = v.IsString ? MatchEnumName<T>(v.AsString) : null;
            if (name == null) errors.Add($"{where}.{key} is not a known {typeof(T).Name}.");
            return name;
        }

        /// <summary>Exact (case-insensitive) enum name match. Numeric strings and unknown names are rejected.</summary>
        private static string MatchEnumName<T>(string raw) where T : struct, Enum
        {
            if (string.IsNullOrWhiteSpace(raw)) return null;
            string s = raw.Trim();
            foreach (string name in Enum.GetNames(typeof(T)))
            {
                if (string.Equals(name, s, StringComparison.OrdinalIgnoreCase)) return name;
            }
            return null;
        }

        private static JsonArray ToArray(List<string> values)
        {
            var arr = new JsonArray();
            for (int i = 0; i < values.Count; i++) arr.Add(values[i]);
            return arr;
        }

        internal static string Fmt(long credits) => credits.ToString("N0", CultureInfo.InvariantCulture) + " cr";
    }
}
