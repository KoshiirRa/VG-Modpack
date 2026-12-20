using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace EchoEnhanced.CraftPlanner.Game
{
    /// <summary>
    /// Cheap timing for the craft planner's main-thread work. Quiet unless something is slow: every 10 seconds it logs
    /// the sections whose slowest call took at least <see cref="SlowMs"/> ms (or that used 50 ms in total), with call
    /// counts, so stutter reports can be matched to the code that caused them.
    /// </summary>
    public static class CraftPerf
    {
        public const double SlowMs = 8.0;
        private const double ReportSeconds = 10.0;

        private sealed class Stat
        {
            public int Calls;
            public double TotalMs;
            public double MaxMs;
        }

        private static readonly Dictionary<string, Stat> Stats = new Dictionary<string, Stat>(StringComparer.Ordinal);
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static double _nextReport = ReportSeconds;

        public static bool Enabled { get; set; } = true;

        public readonly struct Scope : IDisposable
        {
            private readonly string _key;
            private readonly long _start;

            internal Scope(string key)
            {
                _key = key;
                _start = key != null ? Clock.ElapsedTicks : 0L;
            }

            public void Dispose()
            {
                if (_key == null) return;
                double ms = (Clock.ElapsedTicks - _start) * 1000.0 / Stopwatch.Frequency;
                if (!Stats.TryGetValue(_key, out var s)) Stats[_key] = s = new Stat();
                s.Calls++;
                s.TotalMs += ms;
                if (ms > s.MaxMs) s.MaxMs = ms;
            }
        }

        /// <summary>Main thread only: <c>using (CraftPerf.Measure("orders.tick")) { ... }</c></summary>
        public static Scope Measure(string key) => new Scope(Enabled ? key : null);

        /// <summary>Called once per frame from the plugin's Update.</summary>
        public static void Report()
        {
            if (!Enabled) return;
            double now = Clock.Elapsed.TotalSeconds;
            if (now < _nextReport) return;
            double window = now - (_nextReport - ReportSeconds);
            _nextReport = now + ReportSeconds;
            var slow = Stats.Where(kv => kv.Value.MaxMs >= SlowMs || kv.Value.TotalMs >= 50.0)
                .OrderByDescending(kv => kv.Value.TotalMs)
                .Select(kv => $"{kv.Key}: {kv.Value.Calls} call(s), avg {kv.Value.TotalMs / Math.Max(1, kv.Value.Calls):0.0} ms, max {kv.Value.MaxMs:0.0} ms, total {kv.Value.TotalMs:0} ms")
                .ToList();
            Stats.Clear();
            if (slow.Count > 0) Plugin.Log?.LogInfo($"[CraftPerf] Last {window:0}s: " + string.Join(" | ", slow));
        }
    }
}
