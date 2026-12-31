using System;
using System.Collections;
using System.Reflection;
using EFT;
using UnityEngine;

/// <summary>Pairs a hit's momentum with Fika's damage packet for the same hit.</summary>
internal static class DamageContextTests
{
    private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); Console.WriteLine("PASS: " + name); }

    internal static void Run(Assembly bridge)
    {
        Type network = bridge.GetType("Rupture.Impacts.FikaImpactNetwork", true);
        MethodInfo add = network.GetMethod("AddDamageContext", Flags);
        MethodInfo take = network.GetMethod("TakeDamageContext", Flags, null, new[] { typeof(int), typeof(Vector3), typeof(float) }, null);
        Type sampleType = take.ReturnType;
        var pending = (IList)network.GetField("DamageContexts", Flags).GetValue(null);
        Vector3 Point(float x) { Vector3 point = default; point.x = x; point.y = 1.5f; point.z = -3f; return point; }
        void Add(int victim, float x, ulong projectile, float now)
        {
            object sample = Activator.CreateInstance(sampleType);
            sampleType.GetField("Projectile").SetValue(sample, projectile);
            add.Invoke(null, new object[] { victim, Point(x), sample, now });
        }
        ulong Take(int victim, float x, float now) => (ulong)sampleType.GetField("Projectile").GetValue(take.Invoke(null, new object[] { victim, Point(x), now }));

        pending.Clear();
        Add(7, 10f, 1, 0f); Add(7, 10.001f, 2, 0f); Add(8, 10f, 3, 0f);
        Check(Take(8, 10f, 0.1f) == 3 && Take(7, 10.001f, 0.1f) == 2 && Take(7, 10f, 0.1f) == 1 && pending.Count == 0,
            "hits of several shooters on several victims find their own momentum in any order");
        Check(Take(7, 10f, 0.1f) == 0, "a hit without a context gets an empty one");
        Add(7, 10f, 4, 0f);
        Check(Take(7, 11f, 0.1f) == 0 && pending.Count == 1, "damage from another hit does not use up a waiting context");
        Check(Take(7, 11f, 6f) == 0 && pending.Count == 0, "a context whose damage never came is dropped after five seconds");
        Add(7, 10f, 5, 0f); Add(7, 10f, 6, 0f);
        Check(Take(7, 10f, 0.1f) == 5 && Take(7, 10f, 0.1f) == 6, "two hits on the same point are taken in the order they were sent");
        for (int i = 0; i < 200; i++) Add(9, i, (ulong)i + 1, 0f);
        Check(pending.Count == 128 && Take(9, 0f, 0.1f) == 0 && Take(9, 199f, 0.1f) == 200, "the list is bounded and keeps the newest hits");
        pending.Clear();

        MethodInfo uses = network.GetMethod("UsesDamageContext", Flags);
        Check((bool)uses.Invoke(null, new object[] { EDamageType.Bullet }) && (bool)uses.Invoke(null, new object[] { EDamageType.GrenadeFragment }) &&
            !(bool)uses.Invoke(null, new object[] { EDamageType.Explosion }), "bullets and grenade fragments carry a context, blast damage does not");
    }
}
