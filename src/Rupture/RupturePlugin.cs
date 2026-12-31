using System;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using Comfort.Common;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using EFT;
using EFT.UI;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Rupture.Hooks;
using Rupture.Impacts;
using Rupture.Dismemberment.Classes;
using Rupture.Dismemberment.Classes.BloodStreams;
using Rupture.Dismemberment.Classes.HeadWounds;
using Rupture.Dismemberment.Classes.Limbs;
using Rupture.Dismemberment.Classes.Fractures;
using Rupture.Dismemberment.Patches;
using Rupture.Ragdolls.Classes;
using Rupture.Ragdolls.External;
using Rupture.Ragdolls.Patches;
using MainThreadStage = Rupture.Ragdolls.Classes.ShadowRagdollWorld.MainThreadStage;

namespace Rupture;

[BepInPlugin(PluginInfo.Guid, PluginInfo.Name, PluginInfo.Version)]
[BepInDependency("com.sptushonka.core")]
[BepInDependency("com.fika.core", BepInDependency.DependencyFlags.SoftDependency)]
// It marks the process as headless at the end of its own Load; everything installed below depends on that answer.
[BepInDependency("com.fika.headless", BepInDependency.DependencyFlags.SoftDependency)]
public class RupturePlugin : BasePlugin
{
	private HookSet _configurationHooks;
	private bool _wasInRaid;
	private bool _raidSimulationStarted;

	public static RupturePlugin Instance { get; private set; }
	internal static new RuptureLog Log { get; private set; }

	public override void Load()
	{
		Integration.CorpseDragV1.InitializeThread();
		Instance = this;
		Log = new RuptureLog(base.Log);
		RuptureConfiguration.Initialize(Config);
		try
		{
			MultiplayerRuntime.Initialize();
		}
		catch (Exception exception)
		{
			Log.LogError("Rupture initialization stopped: optional Fika integration failed. " + exception);
			return;
		}
		RegisterComponents();
		bool graphical = !MultiplayerRuntime.Current.IsHeadless;
		if (graphical)
		{
			// Unity calls an enabled component every frame, which allocates even when the view draws nothing.
			WeaponColliderDebugView view = AddComponent<WeaponColliderDebugView>();
			view.enabled = RuptureConfiguration.WeaponColliderWireframe.Value;
			RuptureConfiguration.WeaponColliderWireframe.SettingChanged += (_, _) => view.enabled = RuptureConfiguration.WeaponColliderWireframe.Value;
		}
		if (graphical) Casings.CasingHooks.Install();
		if (graphical) BloodDecalBatch.Install();
		Clothing.ClothingBundleLoader.Install();
		_configurationHooks = HookSet.TryStart("Configuration save guard", "settings received from a host can be saved as your own.",
			() => new ModulePatch[] { new ConfigurationSavePatch() });
		WoundResources.Load();
		ImpactHooks.Install();
		Health.BotSeverHooks.Install();
		DecalHooks.Install();
		RagdollHooks.Install();
		// Last: from here on Unity calls the per-frame methods below.
		AddComponent<RuptureHost>();
		Log.Initialization($"Rupture {PluginInfo.Version} initialized (build {typeof(RupturePlugin).Assembly.ManifestModule.ModuleVersionId:N}). Performance trace schema=13 (kill-window trace, frame work budget). Runtime diagnostics require Enable Debug Logging.");
	}

	/// <summary>
	/// Makes every component known to the game now. Interop otherwise registers a class when it is first added, which
	/// cost 19 ms in the frame of a raid's first head wound.
	/// </summary>
	private static void RegisterComponents()
	{
		foreach (Type type in typeof(RupturePlugin).Assembly.GetTypes())
			if (typeof(MonoBehaviour).IsAssignableFrom(type) && !ClassInjector.IsTypeRegisteredInIl2Cpp(type))
				ClassInjector.RegisterTypeInIl2Cpp(type);
		// The class behind every coroutine we start.
		if (!ClassInjector.IsTypeRegisteredInIl2Cpp<ManagedEnumerator>()) ClassInjector.RegisterTypeInIl2Cpp<ManagedEnumerator>();
	}

	/// <summary>EFT's console exists only once its first scene is up.</summary>
	private static void RegisterConsoleCommands()
	{
		RegisterCommand("RPTHookStatus", HookProbe.LogStatus);
		RegisterCommand("RPTPhysicsStatus", RagdollPhysicsDiagnostics.LogStatus);
		RegisterCommand("RPTPhysicsBodies", RagdollPhysicsDiagnostics.LogSupportedBodies);
		RegisterCommand("RPTPhysicsScene", RagdollPhysicsDiagnostics.LogSceneCensus);
		RegisterCommand("RPTPhysicsSample", RagdollPhysicsDiagnostics.ToggleCounterSample);
		RegisterCommand("RPTLethalDump", LethalImpulseExperiment.Dump);
		RegisterCommand("RPTVelocityDump", RootVelocityExperiment.Dump);
		RegisterCommand("RPTAngularDump", AngularDriveExperiment.Dump);
		RegisterCommand("RPTShadowStatus", ShadowRagdollWorld.LogStatus);
		RegisterCommand("RPTHeadWoundStatus", HeadWoundSystem.LogStatus);
		RegisterCommand("RPTCorpseRenderDump", CorpseRenderDiagnostics.Dump);
		RegisterCommand("RPTCorpseBoundsTest", CorpseRenderDiagnostics.TestBounds);
		RegisterCommand("RPTCorpseOcclusionTest", CorpseRenderDiagnostics.TestOcclusion);
	}

	private static void RegisterCommand(string name, Action command) => ConsoleScreen.Processor.RegisterCommand(name, command);

	internal void OnStart()
	{
		RegisterConsoleCommands();
		ShadowVisiblePosePlayerLoop.EnsureInstalled();
	}

	internal void OnUpdate()
	{
		long callbackStarted = ShadowRagdollWorld.PerformanceLoggingEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
		bool raidWorldActive = Singleton<GameWorld>.Instantiated;
		FrameWorkBudget.BeginFrame(RuptureConfiguration.ProceduralLimbCutMainThreadBudget?.Value ?? 2f);
		bool headCutsFirst = (Time.frameCount & 1) == 0;
		try
		{
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.UpdateSetup, raidWorldActive))
			{
				if (!raidWorldActive)
				{
					_raidSimulationStarted = false;
				}
				else if (!_raidSimulationStarted && IsRaidSimulationReady())
				{
					// Latch the playable-raid boundary. Some EFT/Fika flows transiently
					// change GameStatus again after Started without leaving the raid.
					_raidSimulationStarted = true;
				}
				if (raidWorldActive && !_wasInRaid)
				{
					// Fika or another plugin may have replaced Unity's PlayerLoop after RPT
					// initialized. Revalidate the presentation-only pass at the raid boundary.
					ShadowVisiblePosePlayerLoop.EnsureInstalled();
					HeadWoundSystem.PrepareResources();
					RaidWarmup.Begin();
				}
				if (raidWorldActive) CharacterMotion.Update();
			}
			bool raidSimulationActive = raidWorldActive && _raidSimulationStarted;
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.ImpactNetwork, raidWorldActive)) ImpactNetwork.Update();
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.ImpactState, raidWorldActive)) ImpactStateService.Update();
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.ShotImpacts, raidWorldActive)) ShotImpactProcessor.Update();
			if (headCutsFirst) using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.HeadWounds, raidWorldActive)) HeadWoundSystem.Update();
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.Blood, raidWorldActive)) PulsatingBloodStreamSystem.Update();
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.BodyWounds, raidWorldActive)) BodyWoundSystem.Update();
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.FracturesUpdate, raidWorldActive)) FractureSystem.Update();
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.Coordinator, raidWorldActive)) RagdollCoordinator.Update();
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.ShadowUpdate, raidWorldActive)) ShadowRagdollWorld.Update(raidWorldActive, raidSimulationActive);
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.LimbCuts, raidWorldActive)) LimbDismembermentSystem.Update();
			if (!headCutsFirst) using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.HeadWounds, raidWorldActive)) HeadWoundSystem.Update();
			// Headgear throws are deferrable: they run after physics adoption, limb cuts and head
			// wounds, so a throw never shares a frame with a ragdoll build.
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.Headgear, raidWorldActive)) LethalHeadgearDetach.Update();
			// Warmup is deferrable too: one step at most, and never in a frame that already ran heavy work.
			if (raidWorldActive) RaidWarmup.Update();
			Health.BotSeverStateService.Update(raidSimulationActive);
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.PhysicsDiagnostics, raidWorldActive)) RagdollPhysicsDiagnostics.Update();

			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.UpdateCleanup, raidWorldActive))
			{
				if (_wasInRaid && !raidWorldActive)
				{
					ResetRuntimeServices();
					BodyDecalRendering.Reset();
					if (Log.IsDebugEnabled) HookProbe.LogStatus();
				}
				_wasInRaid = raidWorldActive;
			}
		}
		finally
		{
			ShadowRagdollWorld.RecordPluginUpdate(callbackStarted, raidWorldActive);
			KillWindowTrace.AddMainThread(callbackStarted);
		}
	}

	internal void OnLateUpdate()
	{
		long callbackStarted = ShadowRagdollWorld.PerformanceLoggingEnabled ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
		bool raidSimulationActive = _raidSimulationStarted && Singleton<GameWorld>.Instantiated;
		try
		{
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.LatePhysics, raidSimulationActive)) ShadowRagdollWorld.LateUpdate(raidSimulationActive);
			// Draws every visible physics body once per frame at the presentation alpha LateUpdate
			// just computed, and re-asserts dormant and remote authority-driven rigs.
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.VisibleShell, raidSimulationActive)) ShadowRagdollWorld.LateUpdateVisibleShell();
			using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.FracturesLate, raidSimulationActive)) FractureSystem.LateUpdate();
		}
		finally
		{
			ShadowRagdollWorld.RecordPluginLateUpdate(callbackStarted, raidSimulationActive);
		}
		// Keep diagnostic formatting and log I/O outside the measured physics and
		// presentation callback. Either periodic diagnostic can run independently.
		using (ShadowRagdollWorld.TraceMainThread(MainThreadStage.DiagnosticLogging, raidSimulationActive)) ShadowRagdollWorld.UpdateStatusLogging(raidSimulationActive);
		KillWindowTrace.EndFrame(callbackStarted);
	}

	private static bool IsRaidSimulationReady()
	{
		if (!Singleton<AbstractGame>.Instantiated || Singleton<AbstractGame>.Instance.Status != GameStatus.Started || !Singleton<GameWorld>.Instantiated)
		{
			return false;
		}
		GameWorld gameWorld = Singleton<GameWorld>.Instance;
		// Dedicated Fika authorities intentionally have no local main player. Their
		// GameStatus.Started boundary is sufficient; continuing to require MainPlayer
		// leaves pending shadow rigs unbuilt, so no authoritative pose snapshots can
		// ever be produced even though terminal settle packets still are.
		return gameWorld != null && gameWorld is not HideoutGameWorld &&
			(MultiplayerRuntime.Current.IsHeadless || gameWorld.MainPlayer != null);
	}

	// Shared service retirement only. World loss and plugin destruction keep
	// their distinct decal, patch, network, backend and bundle shutdown scopes.
	private static void ResetRuntimeServices()
	{
		CharacterMotion.Reset();
		Health.BotSeverStateService.Reset();
		ShotImpactProcessor.Reset();
		LethalHeadgearDetach.Reset();
		RaidWarmup.Reset();
		KillWindowTrace.Reset();
		HeadWoundSystem.Reset();
		PulsatingBloodStreamSystem.Reset();
		BodyWoundSystem.Reset();
		FractureSystem.Reset();
		RagdollCoordinator.Reset();
		RagdollPhysicsDiagnostics.Reset();
	}

	internal void OnShutdown()
	{
		RagdollHooks.Shutdown();
		ShadowVisiblePosePlayerLoop.Remove();
		ResetRuntimeServices();
		ExternalPhysicsBackendLoader.Shutdown();
		EnvironmentBlood.Shutdown();
		BodyWoundSystem.Shutdown();
		WoundResources.Shutdown();
		ImpactHooks.Shutdown();
		Health.BotSeverHooks.Shutdown();
		DecalHooks.Shutdown();
		_configurationHooks?.Stop();
		if (!MultiplayerRuntime.Current.IsHeadless) Casings.CasingHooks.Shutdown();
		if (!MultiplayerRuntime.Current.IsHeadless) BloodDecalBatch.Shutdown();
		MultiplayerRuntime.Shutdown();
	}
}
