using System;
using System.Collections.Generic;
using System.Linq;

namespace EchoEnhanced.CraftPlanner
{
    /// <summary>A previewed plan that Discord's or the dashboard's Start button can confirm once.</summary>
    public sealed class CraftOrderDraft
    {
        public string ForgeGuid;
        public string RecipeId;
        public int Quantity;
        public long TotalFees;
        public DateTime CreatedUtc;
        /// <summary>The loaded save the preview was made in (the <c>GamePlayer</c>).</summary>
        public object Owner;
    }

    /// <summary>
    /// Short-lived, single-use plan previews. Each draft belongs to the save it was previewed in: loading another save
    /// clears them, and a draft is refused if a different save is loaded when it is confirmed (issue #44, M1), so an old
    /// button cannot spend credits in another slot that happens to share the forge GUID. Pure: no game types.
    /// </summary>
    public sealed class CraftOrderDrafts
    {
        public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

        public const string ExpiredMessage = "That plan preview has expired (10 minutes). Plan again, then start it.";
        public const string OtherSaveMessage = "The loaded save changed since that plan preview. Plan again, then start it.";

        private readonly Dictionary<string, CraftOrderDraft> _drafts = new Dictionary<string, CraftOrderDraft>(StringComparer.Ordinal);
        private readonly object _lock = new object();

        public int Count
        {
            get { lock (_lock) return _drafts.Count; }
        }

        public string Add(CraftOrderDraft draft, DateTime nowUtc)
        {
            if (draft == null || draft.Owner == null) return string.Empty;
            lock (_lock)
            {
                foreach (var k in _drafts.Where(d => nowUtc - d.Value.CreatedUtc > Lifetime).Select(d => d.Key).ToList()) _drafts.Remove(k);
                string id = Guid.NewGuid().ToString("N").Substring(0, 12);
                draft.CreatedUtc = nowUtc;
                _drafts[id] = draft;
                return id;
            }
        }

        /// <summary>Removes the draft (used or not) and returns it if it is still valid for <paramref name="currentOwner"/>.</summary>
        public bool TryTake(string id, object currentOwner, DateTime nowUtc, out CraftOrderDraft draft, out string error)
        {
            draft = null;
            error = null;
            CraftOrderDraft found;
            lock (_lock)
            {
                if (string.IsNullOrEmpty(id) || !_drafts.TryGetValue(id, out found) || nowUtc - found.CreatedUtc > Lifetime)
                {
                    error = ExpiredMessage;
                    return false;
                }
                _drafts.Remove(id);
            }
            if (currentOwner == null || !ReferenceEquals(found.Owner, currentOwner))
            {
                error = OtherSaveMessage;
                return false;
            }
            draft = found;
            return true;
        }

        public void Clear()
        {
            lock (_lock) _drafts.Clear();
        }
    }
}
