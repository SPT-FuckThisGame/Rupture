using System;
using System.Reflection;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Rupture.Hooks;

/// <summary>
/// Base of every Rupture patch. SPT finds patch methods only on the concrete class, so each target gets its own class.
/// </summary>
/// <remarks>
/// Every patch body starts with <see cref="HookProbe.Hit"/> and lets no exception out (<see cref="HookProbe.Fail"/>).
/// </remarks>
internal abstract class RupturePatch : ModulePatch
{
    protected RupturePatch() : base(PluginInfo.Guid) { }

    /// <summary>The method declared by exactly this type with exactly these parameters, or an error naming all of it.</summary>
    protected static MethodInfo Target(Type type, string name, params Type[] parameters) =>
        AccessTools.DeclaredMethod(type, name, parameters) ??
        throw new MissingMethodException($"{type.FullName}.{name}({string.Join(", ", Array.ConvertAll(parameters, parameter => parameter.Name))})");
}
