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
        var vertical=assembly.GetType("Rupture.Ragdolls.Classes.RootVelocityExperiment",true).GetMethod("MissingVertical",flags);
        float Start(float raw,float seed,bool ground)=>seed+(float)vertical.Invoke(null,new object[]{raw,seed,ground});
        Check(Start(9.231f,1.99f,true)==0f && Start(4.995f,2f,true)==0f && Start(9.231f,1.99f,false)==1.99f &&
            Start(-12.16f,-2f,true)==-2f && Start(-6f,-2f,false)==-6f,
            "a one-frame step up or down never launches a corpse, a real fall keeps its speed");
        Check(Calls(world,"AttachLateWeapon","WeaponStart") && Calls(world,"TryCreateWeaponBody","WeaponStart"),
            "a corpse's weapon starts no faster upward than the body");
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
