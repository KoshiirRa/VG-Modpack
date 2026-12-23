using System;
using LightJson;

namespace EchoEnhanced
{
    /// <summary>
    /// Builds an HTTP response from game state without touching the game on the HTTP worker (issue #44, M3). The JSON
    /// tree is built on Unity's main thread, where stations, skills and unlocks are safe to read even during a scene
    /// change, and only the finished snapshot is serialized on the worker. If the main thread does not answer in time
    /// or the save changes first, the fallback is returned instead.
    /// </summary>
    public static class StatusSnapshot
    {
        public static string Serialize(
            Func<JsonObject> buildOnMainThread,
            Func<Func<JsonObject>, JsonObject> runOnMainThread,
            Func<Exception, JsonObject> fallback)
        {
            JsonObject snapshot;
            try
            {
                snapshot = runOnMainThread(buildOnMainThread);
            }
            catch (Exception ex)
            {
                snapshot = fallback(ex);
            }
            return (snapshot ?? fallback(null)).ToString();
        }
    }
}
