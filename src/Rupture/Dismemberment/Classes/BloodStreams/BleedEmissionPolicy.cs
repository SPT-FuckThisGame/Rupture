using Il2CppInterop.Runtime.InteropTypes;

namespace Rupture.Dismemberment.Classes.BloodStreams;

internal enum BleedEmissionChange { None, Stop, Start }

internal static class BleedEmissionPolicy
{
    /// <summary>Identity of two effects. A game object can have more than one wrapper, so game objects compare by pointer.</summary>
    internal static bool Same(object left, object right) => ReferenceEquals(left, right) ||
        left is Il2CppObjectBase first && right is Il2CppObjectBase second && first.Pointer == second.Pointer;

    // Null activeEffect includes treatment, residual, paused, dead and disabled
    // states. The caller keeps the anatomical anchor independently of this decision.
    internal static BleedEmissionChange Evaluate(object activeEffect, object suppliedEffect,
        byte activeKind, byte suppliedKind, bool acknowledged, bool retryDue)
    {
        if (activeEffect == null) return suppliedKind == 0 ? BleedEmissionChange.None : BleedEmissionChange.Stop;
        if (Same(activeEffect, suppliedEffect) && activeKind == suppliedKind && (acknowledged || !retryDue))
            return BleedEmissionChange.None;
        return BleedEmissionChange.Start;
    }
}
