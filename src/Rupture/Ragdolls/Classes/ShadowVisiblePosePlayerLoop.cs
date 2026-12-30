using System;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

namespace Rupture.Ragdolls.Classes;

/// <summary>
/// Reasserts only the already-computed visible corpse pose after Unity has
/// completed late animation/graphics jobs. Shadow physics remains exclusively
/// in RupturePlugin.LateUpdate.
/// </summary>
internal static class ShadowVisiblePosePlayerLoop
{
	/// <summary>The player loop identifies a system by an IL2CPP type, so the marker has to be a class IL2CPP knows.</summary>
	private sealed class VisiblePosePass : Il2CppSystem.Object
	{
		public VisiblePosePass(IntPtr pointer) : base(pointer) { }
	}

	/// <summary>Held for the process lifetime: the engine calls it from native code every frame the pass is installed.</summary>
	private static PlayerLoopSystem.UpdateFunction _run;
	private static bool _unavailable;

	internal static bool Installed { get; private set; }
	internal static bool HasExecuted { get; private set; }

	internal static void EnsureInstalled()
	{
		if (_unavailable) return;
		try
		{
			if (ContainsPass(PlayerLoop.GetCurrentPlayerLoop(), Il2CppType.Of<VisiblePosePass>()))
			{
				Installed = true;
				return;
			}
		}
		catch (Exception exception)
		{
			Disable(exception.ToString());
			return;
		}
		Install();
	}

	internal static bool Install()
	{
		Remove();
		if (_unavailable) return false;
		try
		{
			PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
			_run ??= (PlayerLoopSystem.UpdateFunction)(Action)Run;
			if (!InsertAfter(loop, Il2CppType.Of<PostLateUpdate.EndGraphicsJobsAfterScriptLateUpdate>(), Il2CppType.Of<VisiblePosePass>()))
			{
				Disable("Unity's EndGraphicsJobsAfterScriptLateUpdate player-loop stage is unavailable.");
				return false;
			}
			PlayerLoop.SetPlayerLoop(loop);
		}
		catch (Exception exception)
		{
			Disable(exception.ToString());
			return false;
		}
		Installed = true;
		HasExecuted = false;
		RupturePlugin.Log.LogInfo("RPT visible shadow pose pass installed after EndGraphicsJobsAfterScriptLateUpdate; physics simulation remains in LateUpdate.");
		return true;
	}

	internal static void Remove()
	{
		Installed = false;
		HasExecuted = false;
		// Nothing was ever inserted when the delegate was never created.
		if (_run == null) return;
		try
		{
			PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
			if (RemovePass(loop, Il2CppType.Of<VisiblePosePass>())) PlayerLoop.SetPlayerLoop(loop);
		}
		catch (Exception exception)
		{
			Disable(exception.ToString());
		}
	}

	private static void Disable(string reason)
	{
		if (_unavailable) return;
		_unavailable = true;
		RupturePlugin.Log.LogWarning("RPT will retain the ordinary LateUpdate visible-pose fallback: " + reason);
	}

	private static void Run()
	{
		if (!HasExecuted)
		{
			HasExecuted = true;
			RupturePlugin.Log.LogInfo("RPT post-animation visible shadow pose pass executed; remote Fika corpse transforms will be reasserted without another physics step.");
		}
		if (RagdollCoordinator.IsRemoteClient)
		{
			using (ShadowRagdollWorld.TraceMainThread(ShadowRagdollWorld.MainThreadStage.PostAnimationVisibleShell))
				ShadowRagdollWorld.LateUpdateVisibleShell();
		}
	}

	private static bool ContainsPass(PlayerLoopSystem system, Il2CppSystem.Type passType)
	{
		Il2CppReferenceArray<PlayerLoopSystem> children = system.subSystemList;
		if (children == null) return false;
		for (int index = 0; index < children.Length; index++)
		{
			PlayerLoopSystem child = children[index];
			if (child.type == passType || ContainsPass(child, passType)) return true;
		}
		return false;
	}

	// PlayerLoopSystem is a value type behind a wrapper: reading an array element copies it, so a changed child is written back.
	private static bool InsertAfter(PlayerLoopSystem system, Il2CppSystem.Type targetType, Il2CppSystem.Type passType)
	{
		Il2CppReferenceArray<PlayerLoopSystem> children = system.subSystemList;
		if (children == null) return false;
		for (int index = 0; index < children.Length; index++)
		{
			PlayerLoopSystem child = children[index];
			if (child.type == targetType)
			{
				var expanded = new Il2CppReferenceArray<PlayerLoopSystem>(children.Length + 1);
				for (int source = 0; source < children.Length; source++)
					expanded[source <= index ? source : source + 1] = children[source];
				var pass = new PlayerLoopSystem();
				pass.type = passType;
				pass.updateDelegate = _run;
				expanded[index + 1] = pass;
				system.subSystemList = expanded;
				return true;
			}
			if (InsertAfter(child, targetType, passType))
			{
				children[index] = child;
				return true;
			}
		}
		return false;
	}

	private static bool RemovePass(PlayerLoopSystem system, Il2CppSystem.Type passType)
	{
		Il2CppReferenceArray<PlayerLoopSystem> children = system.subSystemList;
		if (children == null) return false;
		bool removed = false;
		for (int index = children.Length - 1; index >= 0; index--)
		{
			PlayerLoopSystem child = children[index];
			if (child.type == passType)
			{
				var reduced = new Il2CppReferenceArray<PlayerLoopSystem>(children.Length - 1);
				for (int source = 0; source < reduced.Length; source++)
					reduced[source] = children[source < index ? source : source + 1];
				children = reduced;
				removed = true;
				continue;
			}
			if (RemovePass(child, passType))
			{
				children[index] = child;
				removed = true;
			}
		}
		if (removed) system.subSystemList = children;
		return removed;
	}
}
