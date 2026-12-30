using System;
using System.IO;
using System.Reflection;
using System.Runtime.Loader;
using Mono.Cecil;

/// <summary>
/// The code under test: the built plugin and backend, loaded against the install's interop assemblies in their own context,
/// and the sources linked into this assembly, compiled against the editor's managed Unity. Reflection and IL checks use the
/// built binaries; only members that never reach native IL2CPP code can be invoked there.
/// </summary>
internal static class Binaries
{
    internal static Assembly Linked => typeof(Binaries).Assembly;
    internal static Assembly Plugin { get; private set; }
    internal static Assembly Backend { get; private set; }
    private static string _install;

    internal static void Load(string plugin, string backend, string install)
    {
        _install = install;
        var context = new GameContext(Path.GetDirectoryName(plugin), Path.GetDirectoryName(backend),
            Path.Combine(install, "BepInEx", "interop"), Path.Combine(install, "BepInEx", "core"),
            Path.Combine(install, "BepInEx", "plugins", "sptushonka"));
        Plugin = context.LoadFromAssemblyPath(plugin);
        Backend = context.LoadFromAssemblyPath(backend);
    }

    /// <summary>The interop wrapper of the game: signatures only, its method bodies are native.</summary>
    internal static AssemblyDefinition ReadGame() => ReadInterop("Assembly-CSharp");

    internal static AssemblyDefinition ReadInterop(string assemblyName) => AssemblyDefinition.ReadAssembly(
        Path.Combine(_install, "BepInEx", "interop", assemblyName.EndsWith(".dll", StringComparison.Ordinal) ? assemblyName : assemblyName + ".dll"));

    private sealed class GameContext : AssemblyLoadContext
    {
        private readonly string[] _directories;

        internal GameContext(params string[] directories) => _directories = directories;

        protected override Assembly Load(AssemblyName name)
        {
            // Shared with the tests, which construct these types themselves.
            if (name.Name == "BepInEx.Core" || name.Name == "Mono.Cecil" || name.Name.StartsWith("System", StringComparison.Ordinal))
                return null;
            foreach (string directory in _directories)
            {
                string path = Path.Combine(directory, name.Name + ".dll");
                if (File.Exists(path)) return LoadFromAssemblyPath(path);
            }
            return null;
        }
    }
}
