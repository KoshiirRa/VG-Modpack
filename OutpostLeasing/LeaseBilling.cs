using System;

namespace OutpostLeasing
{
    /// <summary>
    /// Pure billing-period arithmetic (issue #44, M6). Time past a bill is carried into the next period instead of being
    /// dropped. One long tick (a hitch, or a time skip) bills at most <see cref="MaxCatchUpPeriods"/> periods; any older
    /// periods are forgiven rather than charged all at once.
    /// </summary>
    public static class LeaseBilling
    {
        public const int MaxCatchUpPeriods = 2;

        /// <summary>
        /// Takes the whole periods out of <paramref name="elapsed"/> (seconds), leaving the remainder, and returns how
        /// many to bill now. <paramref name="forgiven"/> is how many more were due but are beyond the catch-up limit.
        /// </summary>
        public static int TakeDuePeriods(ref float elapsed, float interval, int maxCatchUp, out int forgiven)
        {
            forgiven = 0;
            if (float.IsNaN(elapsed) || float.IsInfinity(elapsed) || elapsed < 0f) elapsed = 0f;
            if (interval <= 0f || elapsed < interval) return 0;

            double periods = Math.Floor(elapsed / (double)interval);
            elapsed = (float)(elapsed - periods * interval);
            if (elapsed < 0f) elapsed = 0f;

            int due = (int)Math.Min(periods, Math.Max(1, maxCatchUp));
            forgiven = (int)Math.Min(int.MaxValue, periods - due);
            return due;
        }

        /// <summary>A saved timer value made safe to use: finite and not negative.</summary>
        public static float SanitizeSaved(double value)
            => double.IsNaN(value) || double.IsInfinity(value) || value < 0 ? 0f : (float)Math.Min(value, float.MaxValue);
    }

    /// <summary>
    /// Holds one value per loaded save: a different session (the <c>GamePlayer</c>) gets a fresh value, so lease timers,
    /// suspensions and turnkey markers never leak from one save into another loaded in the same game run (M6). A null
    /// session (main menu) keeps the current value.
    /// </summary>
    public sealed class PerSession<T> where T : class
    {
        private readonly Func<T> _create;
        private object _session;
        private T _value;

        public PerSession(Func<T> create)
        {
            _create = create;
            _value = create();
        }

        public T For(object session)
        {
            if (session != null && !ReferenceEquals(session, _session))
            {
                _session = session;
                _value = _create();
            }
            return _value;
        }
    }
}
