using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MainMenuMods
{
    internal enum FailureKind { Skipped, Failed }

    internal sealed class StartupFailure : IEquatable<StartupFailure>
    {
        public FailureKind Kind { get; }
        public string Plugin { get; }
        public string Reason { get; }

        public StartupFailure(FailureKind kind, string plugin, string reason)
        {
            Kind = kind;
            Plugin = plugin;
            Reason = reason;
        }

        public bool Equals(StartupFailure other) =>
            other != null && Kind == other.Kind && Plugin == other.Plugin && Reason == other.Reason;

        public override bool Equals(object obj) => Equals(obj as StartupFailure);
        public override int GetHashCode() => HashCode.Combine(Kind, Plugin, Reason);
    }

    internal sealed class LoadedMod
    {
        public string Guid { get; }
        public string Name { get; }
        public Version Version { get; }

        public LoadedMod(string guid, string name, Version version)
        {
            Guid = guid;
            Name = name;
            Version = version;
        }
    }

    internal sealed class StartupReport
    {
        // The message patterns follow the BepInEx 5 chainloader. In particular, a
        // wrong-version warning can refer to a plugin that still loaded.
        private static readonly Regex FailurePattern = new Regex(
            @"^(?<action>Error loading|Could not load|Skipping) \[(?<plugin>.+?)\](?: : | because )(?<reason>.+)$");
        private static readonly Regex LogHeader = new Regex(
            @"^\[(?<level>\w+)\s*:\s*(?<source>[^\]]+?)\s*\] (?<message>.*)$");

        public const string StartMessage = "Chainloader started";
        public const string EndMessage = "Chainloader startup complete";

        public LoadedMod[] Loaded { get; }
        public StartupFailure[] Failures { get; }
        public bool Complete { get; }

        public StartupReport(IEnumerable<LoadedMod> loaded, IEnumerable<string> dependencies,
            IEnumerable<StartupFailure> loggedFailures, bool complete)
        {
            Loaded = loaded.OrderBy(mod => mod.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(mod => mod.Guid, StringComparer.Ordinal).ToArray();
            Failures = dependencies.Select(ParseFailure).Where(failure => failure != null)
                .Concat(loggedFailures).Distinct()
                .OrderBy(failure => failure.Plugin, StringComparer.OrdinalIgnoreCase)
                .ThenBy(failure => failure.Kind).ThenBy(failure => failure.Reason, StringComparer.Ordinal)
                .ToArray();
            Complete = complete;
        }

        public static StartupFailure ParseFailure(string message)
        {
            var match = FailurePattern.Match(message);
            if (!match.Success)
                return null;

            var kind = match.Groups["action"].Value == "Error loading" ? FailureKind.Failed : FailureKind.Skipped;
            return new StartupFailure(kind, match.Groups["plugin"].Value, match.Groups["reason"].Value.Trim());
        }

        public static (StartupFailure[] Failures, bool Complete) ReadLaunch(
            TextReader reader, string marker, string markerSource)
        {
            var failures = new List<StartupFailure>();
            bool started = false, marked = false, aborted = false;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                var header = LogHeader.Match(line);
                if (!header.Success)
                    continue;

                var source = header.Groups["source"].Value;
                var level = header.Groups["level"].Value;
                var message = header.Groups["message"].Value;

                if (source == markerSource && level == "Message" && message == marker && started)
                    marked = true;

                if (source != "BepInEx")
                    continue;

                if (level == "Message" && message == StartMessage)
                {
                    if (marked)
                        break;
                    failures.Clear();
                    started = true;
                    aborted = false;
                }
                else if (started)
                {
                    if (level == "Message" && message == EndMessage)
                    {
                        if (marked)
                            return (failures.ToArray(), !aborted);
                        // A marker must be emitted from inside the chainloader run.
                        started = false;
                        failures.Clear();
                    }
                    else if (level == "Fatal" && message == "Error occurred starting the game")
                        aborted = true;
                    else if (level == "Error" || level == "Warning")
                    {
                        var failure = ParseFailure(message);
                        if (failure != null)
                            failures.Add(failure);
                    }
                }
            }

            return (marked ? failures.ToArray() : Array.Empty<StartupFailure>(), false);
        }
    }
}
