using System;
using System.Linq;
using System.Reflection;
using Mono.Cecil;

internal static class BleedingTests
{
    private const BindingFlags Flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static void Check(bool ok, string label) { if (!ok) throw new Exception(label); Console.WriteLine("PASS: " + label); }
    internal static void Run(Assembly assembly)
    {
        var evaluate = assembly.GetType("Rupture.Dismemberment.Classes.BloodStreams.BleedEmissionPolicy", true).GetMethod("Evaluate", Flags);
        string Decision(object active, object supplied, byte kind, byte sent, bool ack = false, bool retry = true) =>
            evaluate.Invoke(null, new object[] { active, supplied, kind, sent, ack, retry }).ToString();
        object light = new object(), heavy = new object();
        Check(Decision(null, null, 6, 0) == "None", "delayed/nonbleeding states emit nothing");
        Check(Decision(light, null, 6, 0) == "Start", "new active light bleed starts once");
        Check(Decision(light, light, 6, 6, true) == "None", "repeated hits and acknowledged pool eviction retain the wound");
        Check(Decision(null, light, 6, 6) == "Stop", "treatment, pause, expiry, death and disabling stop supply");
        Check(Decision(null, null, 6, 0) == "None", "repeated stops do not republish");
        Check(Decision(light, null, 6, 0) == "Start", "resumption or reopening restarts supply");
        Check(Decision(heavy, light, 1, 6) == "Start", "severity replacement starts heavy supply");
        Check(Decision(light, light, 6, 6, false, false) == "None" && Decision(light, light, 6, 6, false, true) == "Start",
            "unacknowledged start retries after its bounded delay");

        using var module = AssemblyDefinition.ReadAssembly(assembly.Location);
        var streams = module.MainModule.GetType("Rupture.Dismemberment.Classes.BloodStreams.PulsatingBloodStreamSystem");
        string[] Calls(TypeDefinition t, string name) => t.Methods.Single(m => m.Name == name).Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().Select(m => m.Name).ToArray();
        Check(!Calls(streams, "CanCreateStreams").Contains("get_ArterySpray") && Calls(streams, "CanCreateStreams").Contains("get_EnableBloodEffects"),
            "legacy arterial setting cannot disable blood effects");
        Check(Calls(streams, "LaunchLightDrip").Contains("PredictImpact") && Calls(streams, "LaunchLightDrip").Contains("AppendStreamSample"),
            "light droplets capture the existing ballistic parcel path");
        string[] fractureCalls = Calls(streams, "StartFractureWound");
        Check(fractureCalls.Contains("StartOrReplace") && !fractureCalls.Any(n => n == "Publish" || n == "Receive" || n == "TrackLivingStream"),
            "fracture supply reuses the local emitter pool without networking or native bleed lifetimes");
        Check(streams.Methods.Single(m => m.Name == "StartOrReplace").Body.Instructions.Count(i =>
            i.Operand is FieldReference f && f.Name == "LocalFracture") >= 2,
            "native bleed replacement excludes local fracture emitters");
        var stop = streams.Methods.Single(m => m.Name == "StopById");
        Check(stop.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == "Draining") && Calls(streams, "StopById").Contains("Stop"),
            "living-wound stops drain airborne parcels and stop clothing supply");
        var soak = module.MainModule.GetType("Rupture.Dismemberment.Classes.BloodStreams.ClothingSoakingSystem");
        Check(!Calls(soak, "Stop").Contains("Reset") && !Calls(soak, "Stop").Contains("Release"), "treatment does not clear native accumulation textures");
    }
}
