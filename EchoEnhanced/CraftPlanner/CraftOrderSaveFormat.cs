using System;
using LightJson;

namespace EchoEnhanced.CraftPlanner.Game
{
    /// <summary>
    /// Decides whether this build can safely run a saved craft-order block (issue #44, M8). A newer format version, or an
    /// order, task or queue state this build does not know, means the block came from a newer ECHO Enhanced. Reading it
    /// anyway would default unknown task states to Pending and start (and pay for) work twice, so such a block is kept
    /// unchanged and craft orders stay off for that save. No game state (LightJson only).
    /// </summary>
    public static class CraftOrderSaveFormat
    {
        public const int Version = 1;

        public static bool IsSupported(JsonValue saved, out string reason)
        {
            reason = string.Empty;
            if (!saved.IsJsonObject) return true;
            var o = saved.AsJsonObject;
            if (o["version"].IsNumber && o["version"].AsNumber > Version)
            {
                reason = $"saved by a newer ECHO Enhanced (craft order format {o["version"].AsNumber}, this build reads {Version})";
                return false;
            }
            if (o["active"].IsJsonObject && !OrderSupported(o["active"].AsJsonObject, out reason)) return false;
            if (o["history"].IsJsonArray)
            {
                foreach (var h in o["history"].AsJsonArray)
                    if (h.IsJsonObject && !OrderSupported(h.AsJsonObject, out reason)) return false;
            }
            if (o["queue"].IsJsonObject && !Known<CraftQueueHold>(o["queue"]["hold"]))
            {
                reason = $"unknown queue state '{o["queue"]["hold"].AsString}'";
                return false;
            }
            return true;
        }

        private static bool OrderSupported(JsonObject order, out string reason)
        {
            reason = string.Empty;
            if (!Known<CraftOrderState>(order["state"]))
            {
                reason = $"unknown order state '{order["state"].AsString}'";
                return false;
            }
            if (!order["tasks"].IsJsonArray) return true;
            foreach (var t in order["tasks"].AsJsonArray)
            {
                if (!t.IsJsonObject) continue;
                if (!Known<CraftOrderTaskState>(t["state"]))
                {
                    reason = $"unknown task state '{t["state"].AsString}'";
                    return false;
                }
                if (!Known<CraftOrderTaskKind>(t["kind"]))
                {
                    reason = $"unknown task kind '{t["kind"].AsString}'";
                    return false;
                }
            }
            return true;
        }

        /// <summary>A missing value is fine (the reader has a default); a string must name a value of <typeparamref name="T"/>.</summary>
        private static bool Known<T>(JsonValue value) where T : struct
            => !value.IsString || (Enum.TryParse(value.AsString, out T parsed) && Enum.IsDefined(typeof(T), parsed));
    }
}
