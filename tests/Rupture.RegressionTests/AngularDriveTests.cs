using System;
using System.Linq;
using System.Reflection;
using Mono.Cecil;

internal static class AngularDriveTests
{
    internal static void Run(Assembly assembly)
    {
        const BindingFlags flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
        void Check(bool value,string name) { if(!value)throw new Exception("FAIL: "+name);Console.WriteLine("PASS: "+name); }
        const string angular="Rupture.Ragdolls.Classes.AngularDriveExperiment", world="Rupture.Ragdolls.Classes.ShadowRagdollWorld";
        Type experiment=assembly.GetType(angular,true);
        Type dying=assembly.GetType("Rupture.Ragdolls.External.DyingPhase",true);
        Check(!(bool)experiment.GetProperty("Enabled",flags).GetValue(null) && (float)dying.GetField("MaxSeconds",flags).GetRawConstantValue()==1f,
            "console comparison override defaults off; the dying phase is bounded to one second");
        using var module=ModuleDefinition.ReadModule(assembly.Location);
        bool Calls(string type,string method,string target)=>module.GetType(type).Methods.Where(m=>m.Name==method&&m.HasBody)
            .SelectMany(m=>m.Body.Instructions).Any(i=>i.Operand is MethodReference called&&called.Name==target);
        Check(Calls(angular,"Select","Inherited") && Calls("Rupture.Ragdolls.Classes.RootVelocityExperiment","Select","get_Enabled") &&
            Calls("Rupture.Ragdolls.Patches.RootVelocityHooks/StartPatch","Postfix","Capture"),
            "angular controls fix inherited velocity and capture the native Start pose");
        // Positions of two bots recorded in a raid while EFT reported 10.6 m/s sideways and 10.7 m/s upward for them.
        Type motion=assembly.GetType("Rupture.CharacterMotion",true), track=motion.GetNestedType("Track",flags);
        const BindingFlags member=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        System.Numerics.Vector3 At(float x,float y,float z)=>new(x,y,z);
        System.Numerics.Vector3 Measure(float now,System.Numerics.Vector3 last,params (float At,System.Numerics.Vector3 Position)[] samples)
        {
            object state=Activator.CreateInstance(track);
            foreach(var sample in samples) track.GetMethod("Add",member).Invoke(state,new object[]{sample.Position,sample.At});
            return (System.Numerics.Vector3)track.GetMethod("VelocityTo",member).Invoke(state,new object[]{last,now});
        }
        bool Near(System.Numerics.Vector3 v,float x,float y,float z)=>(v-At(x,y,z)).Length()<.01f;
        Check(Near(Measure(5.15f,At(.21f,.031f,0f),(5f,At(0f,.031f,0f)),(5.1f,At(.14f,.031f,0f))),1.4f,0f,0f) &&
            Near(Measure(5.15f,At(0f,-.074f,0f),(5f,At(0f,-.107f,0f)),(5.1f,At(0f,-.085f,0f))),0f,.22f,0f),
            "a corpse starts at the speed its character moved at, whatever EFT reports");
        Check(Near(Measure(5.15f,At(.825f,0f,0f),(5f,At(0f,0f,0f)),(5.1f,At(.55f,0f,0f))),5.5f,0f,0f) &&
            Near(Measure(5.15f,At(0f,-.9f,0f),(5f,At(0f,0f,0f)),(5.1f,At(0f,-.6f,0f))),0f,-6f,0f),
            "sprints and real falls keep their speed");
        Check(Near(Measure(5.01f,At(.08f,.08f,0f),(5f,At(0f,0f,0f))),0f,0f,0f) && Near(Measure(9f,At(30f,0f,0f),(5f,At(0f,0f,0f))),0f,0f,0f),
            "a character without a usable measurement starts at rest");
        Check(Calls(world,"AttachLateWeapon","WeaponStart") && Calls(world,"TryCreateWeaponBody","WeaponStart"),
            "a corpse's weapon starts at the body's speed");
        Check(Calls(world,"Simulate","BeforeExternalStep") && Calls(world,"CompleteExternalStep","ExternalStepCompleted") &&
            Calls(world,"MakeDormant","End") && Calls("Rupture.Ragdolls.Classes.LethalImpulseExperiment","End","End"),
            "angular lifetime follows the existing owner, dormancy and settlement boundaries");
        Check(Calls(world,"TryPrepareAngularDrives","get_IsValid") && Calls(world,"TryPrepareAngularDrives","get_IsBroken") &&
            Calls(world,"TryPrepareAngularDrives","IsDragHeld"),"angular setup rejects invalid, broken and dragged connections");
        var methods=module.GetType(world).Methods.Where(m=>m.HasBody && (m.Name.Contains("Angular")||m.Name=="TryAngularPair"));
        Check(!methods.SelectMany(m=>m.Body.Instructions).Any(i=>i.Operand is MethodReference c&&
            (c.Name=="set_rotation"||c.Name=="set_angularVelocity"||c.Name=="AddTorque"||c.Name=="set_velocity"||c.Name=="WakeUp")),
            "angular experiment issues joint drives without writing body poses/velocities or waking bodies");
        using var native=ModuleDefinition.ReadModule(Binaries.Backend.Location);
        var api=native.GetType("Rupture.PhysXBackend.NativeApi");
        Check(new[]{"SetD6Drives","GetD6Drives"}.All(name=>api.Methods.Where(m=>m.IsConstructor&&m.HasBody)
            .SelectMany(m=>m.Body.Instructions).Any(i=>i.Operand is FieldReference f&&f.Name==name &&
                i.Previous?.Operand is MethodReference c&&c.Name=="TryLoad")),
            "new native drive exports are optional additive ABI capability");
        var runtime=native.GetType("Rupture.PhysXBackend.ExternalPhysXRuntime");
        Check(new[]{"TrySetAngularDrives","TryReadAngularDrives"}.All(name=>{
            var instructions=runtime.Methods.Single(m=>m.Name==name).Body.Instructions;
            return instructions.Any(i=>i.Operand is MethodReference c&&c.Name=="AtControlBoundary") &&
                instructions.Any(i=>i.Operand is MethodReference c&&c.Name=="InvokeOwner");
        }),"native angular configuration and reads use completed-step owner transactions");
    }
}
