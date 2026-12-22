using System.Runtime.CompilerServices;
using Source.Player;

namespace FleetSkills.Doctrine;

/// <summary>
/// Binds a <see cref="DoctrineState"/> to each vanilla <see cref="EmpireLevel"/> instance. A new game
/// creates a fresh <c>EmpireLevel</c>, so it starts with empty ranks without a separate reset hook; a
/// load replaces the instance via <c>EmpireLevel.FromJson</c>, which our postfix hydrates.
/// </summary>
public static class DoctrineRuntime
{
    private static readonly ConditionalWeakTable<EmpireLevel, DoctrineState> States = new();

    private static DoctrineEffectValues _cachedValues;
    private static DoctrineState _cachedState;
    private static int _cachedVersion = -1;
    private static float _cachedScale = -1f;

    /// <summary>Configured on, and the save hooks installed (without them spent ranks would be lost).</summary>
    public static bool Enabled => Plugin.PersistenceReady && Plugin.Settings != null && Plugin.Settings.EnableEmpireDoctrine.Value;

    public static float Scale => Plugin.Settings?.Scale ?? 1f;

    public static DoctrineState For(EmpireLevel empireLevel)
    {
        return empireLevel == null ? null : States.GetValue(empireLevel, _ => new DoctrineState());
    }

    public static void Attach(EmpireLevel empireLevel, DoctrineState state)
    {
        if (empireLevel == null) return;
        States.Remove(empireLevel);
        States.Add(empireLevel, state ?? new DoctrineState());
    }

    public static EmpireLevel CurrentEmpireLevel => GamePlayer.current?.empireLevel;

    /// <summary>The current save's doctrine state (null when no game is loaded).</summary>
    public static DoctrineState Current => For(CurrentEmpireLevel);

    public static int CurrentEmpireLevelValue => CurrentEmpireLevel?.level ?? 1;

    /// <summary>
    /// Live effect values for the current save, or <see cref="DoctrineEffectValues.None"/> when Empire
    /// Doctrine is disabled or no game is loaded.
    /// </summary>
    public static DoctrineEffectValues Live
    {
        get
        {
            if (!Enabled) return DoctrineEffectValues.None;
            var state = Current;
            if (state == null) return DoctrineEffectValues.None;
            float scale = Scale;
            if (!ReferenceEquals(state, _cachedState) || state.Version != _cachedVersion || scale != _cachedScale || _cachedValues == null)
            {
                _cachedValues = DoctrineEffects.Compute(state, scale);
                _cachedState = state;
                _cachedVersion = state.Version;
                _cachedScale = scale;
            }
            return _cachedValues;
        }
    }
}
