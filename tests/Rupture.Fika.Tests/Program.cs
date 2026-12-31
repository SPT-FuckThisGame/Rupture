using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Mono.Cecil;
using Mono.Cecil.Cil;

/// <summary>
/// Checks the built Fika adapter against a Fika release outside the game. Only members that never reach native game code
/// can run here; everything behind them is checked as compiled code.
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 4 || !File.Exists(args[0]) || !File.Exists(args[1]) || !Directory.Exists(args[2]) || !Directory.Exists(args[3]))
        {
            Console.Error.WriteLine("Pass the built Rupture.dll, the built Rupture.Fika.dll, the SPT 5.0 install directory and the directory of Fika.Core.dll.");
            return 2;
        }
        string[] directories =
        {
            Path.GetDirectoryName(Path.GetFullPath(args[0])), Path.GetFullPath(args[3]), Path.Combine(args[2], "BepInEx", "core"),
            Path.Combine(args[2], "BepInEx", "interop"), Path.Combine(args[2], "BepInEx", "plugins", "sptushonka")
        };
        AssemblyLoadContext.Default.Resolving += (context, name) => directories.Select(directory => Path.Combine(directory, name.Name + ".dll"))
            .Where(File.Exists).Select(context.LoadFromAssemblyPath).FirstOrDefault();
        string workingCopy = Path.Combine(Path.GetTempPath(), "rupture-fika-tests-" + Environment.ProcessId);
        CopyWithout(Path.Combine(directories[1], "Fika.Core.dll"), "Fika.Core.Main.Utils.FikaBackendUtils", ".cctor", workingCopy, directories);
        string testedCore = CopyWithout(Path.GetFullPath(args[0]), "Rupture.Dismemberment.Classes.BloodStreams.PulsatingBloodStreamSystem", "ResetLivingStumps", workingCopy, directories);
        directories[1] = workingCopy;
        try
        {
            Run(Path.GetFullPath(args[0]), testedCore, Path.GetFullPath(args[1]), directories);
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("FAIL: " + exception);
            return 1;
        }
    }

    /// <summary>
    /// A copy of an assembly in which one method does nothing, because it needs the game's native code: Fika's
    /// FikaBackendUtils creates a game list at first use, and Rupture's blood streams do the same.
    /// </summary>
    private static string CopyWithout(string path, string typeName, string method, string outputDirectory, string[] directories)
    {
        Directory.CreateDirectory(outputDirectory);
        using var resolver = new DefaultAssemblyResolver();
        foreach (string directory in directories) resolver.AddSearchDirectory(directory);
        using var assembly = AssemblyDefinition.ReadAssembly(path, new ReaderParameters { AssemblyResolver = resolver });
        MethodDefinition target = assembly.MainModule.GetType(typeName).Methods.Single(m => m.Name == method);
        target.Body.Instructions.Clear();
        target.Body.ExceptionHandlers.Clear();
        target.Body.Variables.Clear();
        target.Body.GetILProcessor().Emit(OpCodes.Ret);
        string copy = Path.Combine(outputDirectory, Path.GetFileName(path));
        assembly.Write(copy);
        return copy;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string corePath, string testedCorePath, string bridgePath, string[] directories)
    {
        Assembly core = AssemblyLoadContext.Default.LoadFromAssemblyPath(testedCorePath);
        Assembly bridge = AssemblyLoadContext.Default.LoadFromAssemblyPath(bridgePath);
        OptionalFikaTests.Run(corePath, bridgePath, directories);
        HookTargetTests.Run(bridge);
        PacketCompatibilityTests.Run(bridge);
        BleedingPacketChecks.Run(bridge);
        BotSeverPacketChecks.Run(core, bridge);
        ImpactWireTests.Run(bridge);
        DamageContextTests.Run(bridge);
        ImpactReconciliationTests.Run(core, bridge);
        DeathImpactReconcileChecks.Run(bridge);
        ConfigurationHandshakeChecks.Run(core, bridge);
        HeadlessConfigurationTests.Run(core, bridge);
        MixedSessionTests.Run(core, bridge);
        Console.WriteLine("PASS: Fika adapter regressions.");
    }
}
