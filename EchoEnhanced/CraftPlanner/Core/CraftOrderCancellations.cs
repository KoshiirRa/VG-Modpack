using System;
using System.Collections.Generic;

namespace EchoEnhanced.CraftPlanner
{
    /// <summary>
    /// Jobs and shipments of the active order that the player cancelled through the game's own cancel paths, by job key
    /// (a Forge/Refinery supplyKey or a route name). A key is consumed the first time the scheduler sees it, because a
    /// retried task can reuse the same key: shipments are named by <see cref="CraftOrder.RouteNameFor"/>, which is the
    /// same for every attempt of a task. Pure: no game types.
    /// </summary>
    public sealed class CraftOrderCancellations
    {
        private readonly HashSet<string> _keys = new HashSet<string>(StringComparer.Ordinal);

        public int Count => _keys.Count;
        public IEnumerable<string> Keys => _keys;

        public void Add(string key)
        {
            if (!string.IsNullOrEmpty(key)) _keys.Add(key);
        }

        public bool Contains(string key) => !string.IsNullOrEmpty(key) && _keys.Contains(key);

        /// <summary>True (once) when <paramref name="key"/> was cancelled; the cancel is then retired.</summary>
        public bool TryConsume(string key) => !string.IsNullOrEmpty(key) && _keys.Remove(key);

        public void Remove(string key)
        {
            if (!string.IsNullOrEmpty(key)) _keys.Remove(key);
        }

        public void Clear() => _keys.Clear();
    }
}
