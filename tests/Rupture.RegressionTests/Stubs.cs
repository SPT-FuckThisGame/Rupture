// The few game and interop types the linked sources name. They carry data only, apart from the one predicate noted below.
using System;
using UnityEngine;

namespace EFT
{
    public enum EDamageType
    {
        Undefined, Fall, Explosion, Barbed, Flame, GrenadeFragment, Impact, Existence, Medicine, Bullet, Melee,
        Landmine, Sniper, Blunt, LightBleeding, HeavyBleeding, Dehydration, Exhaustion, RadExposure, Stimulator, Poison
    }
}

namespace EFT.Ballistics
{
    public sealed class DamageInfo
    {
        public EFT.EDamageType DamageType;
        public float Damage;
        public Vector3 MasterOrigin;
        public EFT.InventoryLogic.Item Weapon;
    }

    public sealed class Shot
    {
        public enum EBulletState { FragmentationHit }
        public Vector3 MasterOrigin;
        public EFT.InventoryLogic.Item Ammo;
        public bool IsFlyingOutOfTime, AvoidAdditionalDamage, IsForwardHit;
        public float BulletMassGram, VelocityMagnitude, BulletDiameterMilimeters;
        public int FireIndex, FragmentIndex;
        public uint RandomSeed;
        public Shot Parent;
        public EBulletState BulletState;
        public ShotPlayer Player;
    }

    public sealed class ShotPlayer { public ShotPlayerInfo iPlayer; }
    public sealed class ShotPlayerInfo { public string ProfileId; }
}

namespace EFT.InventoryLogic
{
    public class Item { public string Id; }
    public sealed class Ammo : Item { public string Caliber; }
}

namespace EFT.Interactive
{
    public sealed class Corpse { }
}

namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    /// <summary>Stands in for the IL2CPP array the cutter hands to blend shape calls; here Unity takes the managed array.</summary>
    public sealed class Il2CppStructArray<T> where T : unmanaged
    {
        private readonly T[] _items;
        public Il2CppStructArray(long length) => _items = new T[length];
        public T this[int index] { get => _items[index]; set => _items[index] = value; }
        public int Length => _items.Length;
        public static implicit operator T[](Il2CppStructArray<T> array) => array._items;
    }
}

namespace SPTushonka.Reflection.Il2Cpp
{
    internal static class MainThread
    {
        internal static Scope AttachToIl2Cpp() => default;
        internal readonly struct Scope : IDisposable { public void Dispose() { } }
    }
}

namespace Rupture.Impacts
{
    internal static class ImpactStateService
    {
        // DeathImpactPolicy only asks whether the lethal damage is a ballistic hit of its own.
        internal static bool Eligible(EFT.Ballistics.DamageInfo damage) =>
            damage.DamageType == EFT.EDamageType.Bullet && damage.Damage > 0f;
    }
}

namespace Rupture.Ragdolls.Classes
{
    /// <summary>The scene entry points behind the public drag facade, which the tests never enter.</summary>
    internal static class ShadowRagdollWorld
    {
        internal static Integration.DragResult InspectDrag(EFT.Interactive.Corpse corpse, out Integration.CorpseControlInfo info) => throw new NotSupportedException();
        internal static Integration.DragResult BeginDrag(EFT.Interactive.Corpse corpse, Integration.DragBegin request, out ulong lease) => throw new NotSupportedException();
        internal static Integration.DragResult ReadDrag(ulong lease, out Integration.DragView view) => throw new NotSupportedException();
        internal static Integration.DragResult SubmitDrag(ulong lease, Integration.DragFrame frame) => throw new NotSupportedException();
        internal static Integration.DragResult EndDrag(ulong lease, Integration.DragEndReason reason) => throw new NotSupportedException();
    }
}

namespace Rupture.PhysXBackend

{

    // MeshGeometry.cs also declares the height field, which carries these two native records.

    internal static class NativeApi

    {

        internal struct MaterialDesc { }

        internal struct Pose { }

    }

}
