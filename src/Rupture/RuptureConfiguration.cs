using System;
using System.Linq;
using BepInEx.Configuration;
using Rupture.Dismemberment.Classes.BloodStreams;
using Rupture.Impacts;
using Rupture.Ragdolls.Classes;
using Rupture.Ragdolls.External;

namespace Rupture;

public static class RuptureConfiguration
{
	public static ConfigEntry<bool> PersistentCasings { get; private set; }
	public static ConfigEntry<int> MaximumCasings { get; private set; }
	public static ConfigEntry<bool> CasingSounds { get; private set; }
	public static ConfigEntry<bool> CasingImpactScatter { get; private set; }
	public static ConfigEntry<bool> EnableDebugLogging { get; private set; }
	public static ConfigEntry<bool> ForceHeadlessConfiguration { get; private set; }
	public static ConfigEntry<bool> CorpsePrediction { get; private set; }
	public static ConfigEntry<bool> EnableDismemberment { get; private set; }
	public static ConfigEntry<bool> LivingBotLegSevering { get; private set; }
	public static ConfigEntry<bool> LivingLegSeveringExplosionsOnly { get; private set; }
	public static ConfigEntry<bool> LivingLegSeveringSpecialAI { get; private set; }
	public static ConfigEntry<bool> AutomaticHeadgearDetachment { get; private set; }
	public static ConfigEntry<float> DismembermentMomentumThreshold { get; private set; }
	public static ConfigEntry<float> LivingLegMomentumThreshold { get; private set; }
	public static ConfigEntry<bool> EnableBloodEffects { get; private set; }
	public static ConfigEntry<float> KillshotStreamDuration { get; private set; }
	public static ConfigEntry<float> DismembermentStreamDuration { get; private set; }
	public static ConfigEntry<float> BloodStreamPressure { get; private set; }
	public static ConfigEntry<bool> ExitWoundSpatter { get; private set; }
	public static ConfigEntry<bool> EntryBackSpatter { get; private set; }
	public static ConfigEntry<int> MaxDecals { get; private set; }
	public static ConfigEntry<int> MaxBodyDecalResolution { get; private set; }
	public static ConfigEntry<bool> ProceduralEnvironmentBlood { get; private set; }
	public static ConfigEntry<bool> ProceduralBodyWounds { get; private set; }
	public static ConfigEntry<int> EnvironmentBloodCapacity { get; private set; }
	public static ConfigEntry<float> EnvironmentBloodDryTime { get; private set; }
	public static ConfigEntry<int> BloodStressTestCount { get; private set; }
	public static ConfigEntry<float> BloodStressTestRadius { get; private set; }
	public static ConfigEntry<string> BloodStressTestActions { get; private set; }
	public static ConfigEntry<float> ShotIntensity { get; private set; }
	public static ConfigEntry<float> GrenadeExplIntensity { get; private set; }
	public static ConfigEntry<int> RagdollSleepTime { get; private set; }
	public static ConfigEntry<bool> LocalizedRagdollPhysics { get; private set; }
	public static ConfigEntry<bool> WakeCorpsesOnImpact { get; private set; }
	public static ConfigEntry<bool> CorrectedLethalImpulse { get; private set; }
	public static ConfigEntry<bool> InheritRootVelocity { get; private set; }
	public static ConfigEntry<bool> AngularResistance { get; private set; }
	public static ConfigEntry<float> DyingHoldStrength { get; private set; }
	public static ConfigEntry<float> DyingHoldSeconds { get; private set; }
	public static ConfigEntry<float> NeutralPosePull { get; private set; }
	public static ConfigEntry<float> EndFeelStiffness { get; private set; }
	public static ConfigEntry<float> EndFeelOnset { get; private set; }
	public static ConfigEntry<float> ToneDamping { get; private set; }
	public static ConfigEntry<float> NeutralPullFade { get; private set; }
	public static ConfigEntry<ExternalSolverType> PhysXSolver { get; private set; }
	public static ConfigEntry<bool> ContinuouslySimulateShadowScene { get; private set; }
	public static ConfigEntry<bool> FreezeCorpseRagdollsForWoundDebug { get; private set; }
	public static ConfigEntry<bool> WeaponColliderWireframe { get; private set; }
	public static ConfigEntry<bool> ProceduralLimbCutDebugOverlay { get; private set; }
	public static ConfigEntry<bool> ProceduralLimbClothingCapture { get; private set; }
	public static ConfigEntry<float> ProceduralLimbCutMainThreadBudget { get; private set; }
	public static ConfigEntry<bool> LogShadowSceneStatusEverySecond { get; private set; }
	public static ConfigEntry<bool> LogShadowScenePerformanceEverySecond { get; private set; }
	public static ConfigEntry<ExternalEnvironmentMode> ExternalEnvironmentPolicy { get; private set; }
	public static ConfigEntry<int> ExternalPhysXDispatcherThreads { get; private set; }

	public static void Initialize(ConfigFile config)
	{
		if (_config != null) _config.SettingChanged -= Changed;
		RestoreLocal();
		_config = config;
        PersistentCasings = config.Bind("Casings", "Persistent Casing Physics", true, new ConfigDescription("Locally simulates spent casings until capacity eviction or raid end. Graphical clients only; never synchronized or processed on headless.", null, new ConfigurationManagerAttributes { IsAdvanced = true }));
        MaximumCasings = config.Bind("Casings", "Maximum Retained Casings", 4096, new ConfigDescription("Local retained casing limit. Oldest casings are removed first. Zero disables takeover; lowering the value evicts excess immediately.", new AcceptableValueRange<int>(0, 32768), new ConfigurationManagerAttributes { IsAdvanced = true }));
        CasingSounds = config.Bind("Casings", "Casing Collision Sounds", true, new ConfigDescription("Play nearby casing contact sounds. Local graphical setting.", null, new ConfigurationManagerAttributes { IsAdvanced = true }));
        CasingImpactScatter = config.Bind("Casings", "Nearby Bullet Impact Scatter", true, new ConfigDescription("Environmental bullet impacts scatter nearby casings within 0.35 metres. Local visual physics only.", null, new ConfigurationManagerAttributes { IsAdvanced = true }));
		EnableDebugLogging = config.Bind("General", "Enable Debug Logging", false, new ConfigDescription(
			"Enables verbose runtime diagnostics in the BepInEx log and console. Initialization and rate-limited warnings/errors are always logged. This option remains local.",
			null, new ConfigurationManagerAttributes { IsAdvanced = false, Order = 100 }));
		ForceHeadlessConfiguration = config.Bind("Multiplayer", "Force Headless Configuration", false, new ConfigDescription(
			"Headless hosts use their own Rupture settings and ignore requester settings. Clients receive the headless settings instead. Only affects headless hosts; this option remains local. Changes take effect on the next raid.",
			null, new ConfigurationManagerAttributes { IsAdvanced = false }));
		CorpsePrediction = config.Bind("Multiplayer", "Enable Corpse Prediction", true, new ConfigDescription(
			"Fika clients: when you shoot or blow up a corpse, simulate its reaction here at once until the host's corpse motion arrives (default). The reaction is immediate; if the host's motion then differs, the corpse eases over to it. Off: corpses move only with the host's motion, about 0.15-0.2 s after the hit; blood, wounds and dismemberment stay immediate. Local setting, not synchronized; no effect on hosts or in single player.",
			null, new ConfigurationManagerAttributes { IsAdvanced = false }));
		EnableDismemberment = config.Bind("Dismemberment", "Dismemberment Enabled", true, new ConfigDescription(
			"Enables Rupture dismemberment.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 3 }));
		AutomaticHeadgearDetachment = config.Bind("Dismemberment", "Automatic Headgear Detachment", true, new ConfigDescription(
			"Throws equipped headgear after eligible head impacts. Disable to keep equipment on corpses while retaining head wounds and other effects. Synchronized from the Fika host.",
			null, new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		LivingBotLegSevering = config.Bind("Dismemberment", "Living Bot Leg Severing", true, new ConfigDescription(
			"Allows living humanoid bot legs to be severed. Bullets require a leg already at 0 HP before the hit and use separate momentum rolls. Explosions bypass blacked legs and momentum, using blast distance and actual health damage. Bots remain prone; surgery stops severed bleeding and caps the stump at 1 HP. Host synchronized. Disabling prevents new injuries and does not heal existing stumps.",
			null, new ConfigurationManagerAttributes { IsAdvanced = true, Order = 1 }));
		LivingLegSeveringExplosionsOnly = config.Bind("Dismemberment", "Living Leg Severing From Explosions Only", false, new ConfigDescription(
			"Restricts new living leg severing to explosions; bullet hits neither build living momentum nor sever legs. Off by default: both bullets and explosions can sever. Explosions always bypass the blacked-leg requirement and momentum: a damaging leg hit within 0.5 m is guaranteed inside the blast radius; beyond that, cubic distance falloff to the native damage radius is multiplied by damage / leg maximum HP, capped at 1. One roll per leg per blast. Requires Living Bot Leg Severing and respects special AI protection. Host synchronized. Existing injuries and corpse rules are unchanged.",
			null, new ConfigurationManagerAttributes { IsAdvanced = true, Order = 1 }));
		LivingLegSeveringSpecialAI = config.Bind("Dismemberment", "Living Leg Severing For Bosses And Special AI", false, new ConfigDescription(
			"Allows living leg severing for bosses, followers, raiders, rogues, cultists and other special AI. Off by default: only regular scavs (including sniper scavs) and AI BEAR/USEC PMCs are eligible. Human-controlled players and player scavs are always excluded. Requires Living Bot Leg Severing. Host synchronized; disabling prevents new injuries and does not restore existing missing legs.",
			null, new ConfigurationManagerAttributes { IsAdvanced = true, Order = 1 }));
		LivingLegMomentumThreshold = config.Bind("Dismemberment", "Living Leg Severing Momentum Threshold (N s)", Health.BotSeverPolicy.DefaultMomentumThreshold, new ConfigDescription(
			"Accumulated projectile momentum per living bot leg at which an eligible hit is guaranteed to sever. Only shots hitting a leg already at 0 HP add buildup; healthy hits and the blackening shot add none. Below this value, chance is (accumulated momentum / threshold) squared. Defaults to 24 N s, twice the corpse default. Independent buildup and threshold from corpse dismemberment; any HP recovery, surgery/full restoration, or completed bleeding/fracture treatment clears living buildup. Synchronized from the Fika host.",
			new AcceptableValueRange<float>(0.1f, LimbImpactPolicy.MaximumThreshold),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 0 }));
		DismembermentMomentumThreshold = config.Bind("Dismemberment", "Limb Dismemberment Momentum Threshold (N s)", LimbImpactPolicy.DefaultThreshold, new ConfigDescription(
			"Accumulated projectile momentum per arm or leg at which a sever attempt is guaranteed on death or a later corpse hit. Living bot legs have a separate threshold and buildup. Below this value, chance is (accumulated momentum / threshold) squared. Lower values make dismemberment easier. Full healing clears buildup. Does not affect explosion distance rules or ragdoll force. Changes apply to subsequent hits and sever attempts; previously capped momentum is not recovered. Synchronized from the Fika host.",
			new AcceptableValueRange<float>(0.1f, LimbImpactPolicy.MaximumThreshold),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		EnableBloodEffects = config.Bind("Blood", "Blood Effects Enabled", true, new ConfigDescription(
			"Enables Rupture blood effects.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 3 }));
		KillshotStreamDuration = config.Bind("Blood | Trails & Flows", "Killshot Stream Duration (Seconds)", 6f, new ConfigDescription(
			"Lifetime of the continuous, heartbeat-thickened stream from projectile kill wounds.",
			new AcceptableValueRange<float>(0.25f, 30f),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 3 }));
		DismembermentStreamDuration = config.Bind("Blood | Trails & Flows", "Dismemberment Stream Duration (Seconds)", 10f, new ConfigDescription(
			"Lifetime of the thick ballistic death-stump flow; post-mortem stump flow remains shorter and connected.",
			new AcceptableValueRange<float>(0.25f, 30f),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 3 }));
		BloodStreamPressure = config.Bind("Blood | Trails & Flows", "Blood Stream Pressure", 0.5f, new ConfigDescription(
			"Multiplier on how hard blood streams shoot out: heartbeat spurts from living heavy bleeds and kill wounds, death and living-sever stumps, and post-mortem stump flows. Lower values keep the arcs closer to the body and the blood on the floor nearer the wound. The default is 0.5; 1 is the stronger pressure of 1.6.0 and earlier. Changes apply immediately. Local cosmetic setting: not synchronized, no network traffic.",
			new AcceptableValueRange<float>(0.25f, 2f),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 3 }));
		ExitWoundSpatter = config.Bind("Blood | Trails & Flows", "Exit Wound Spatter Enabled", true, new ConfigDescription(
			"When a bullet exits a living or dead body, throws blood out behind the target, replacing EFT's single back-spatter decal. The spray flies, slows and falls like real blood: close walls take a dense splash, in the open it lands on the floor a few metres behind. Local cosmetic setting: not synchronized, no network traffic, ignored on headless. Requires Blood Effects Enabled; when off, EFT's own back-spatter decal is used.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 4 }));
		EntryBackSpatter = config.Bind("Blood | Trails & Flows", "Entry Back Spatter Enabled", true, new ConfigDescription(
			"When a bullet enters flesh, blows blood back out of the entry toward the shooter: a small fine spray and scattered droplets that land within about a metre, mostly on the floor in front of the target. More when the round stops inside the body, for head hits and for high-energy rounds; half on corpses; only a few droplets when the round goes through worn armor, none when the armor stops it. Requires Blood Effects Enabled and Procedural Environment Blood. Local cosmetic setting: not synchronized, no network traffic, ignored on headless.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 4 }));
		MaxDecals = config.Bind("Blood | Performance", "Maximum Ground Decals", 2048, new ConfigDescription(
			"Capacity of EFT's static environment decal pool, which holds impact marks on static geometry and, while Procedural Environment Blood is off or unavailable, all blood decals. Impact marks on movable objects keep EFT's own pool size. At most 2730, the most EFT's decal meshes can hold. Applied when the next world loads. Values below one use one decal.",
			new AcceptableValueRange<int>(1, Dismemberment.Patches.DecalCapacityPatch.MaximumDecals),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 3 }));
		MaxBodyDecalResolution = config.Bind("Blood | Performance", "Maximum Body Decal Resolution", 512, new ConfigDescription(
			"Largest size of the textures that hold blood and bullet holes on bodies, clothing and gear. EFT gives every painted mesh its own texture and creates 128 of them when a raid loads: about 32 MiB at 256, 128 MiB at 512 and 512 MiB at 1024, growing with every body hit. EFT itself uses 256; HollywoodFX's Wound Decals on Bodies raises it to 1024, and this setting overrides that. Lower values save video memory but make wound edges softer. It never raises the size. Applies from the next raid. Local setting: not synchronized.",
			new AcceptableValueList<int>(256, 512, 1024),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 3 }));
		ProceduralEnvironmentBlood = config.Bind("Blood | Performance", "Procedural Environment Blood", true, new ConfigDescription(
			"Draws blood on floors and walls with Rupture's GPU stain shader instead of EFT's decal stamps: drops, growing pools that absorb later drips, runs on walls, exit-wound spatter, and drying over a few minutes. Each stain is one 64-byte GPU record instead of a decal stamp. When off, or when the shader is unavailable, EFT's blood decals are used. Turning it off removes the current stains. Local cosmetic setting: not synchronized, ignored on headless.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		ProceduralBodyWounds = config.Bind("Blood | Performance", "Procedural Body Wounds", true, new ConfigDescription(
			"Draws bullet holes and blood on bodies, clothing and gear with Rupture's wound shader instead of EFT's painted textures: entry and exit wounds, dents with bared metal where a round hit armor, torn holes in packs and rigs, blood that soaks into cloth, runs down and dries. A wounded mesh costs about 0.15 MiB of video memory instead of a texture of its own. Meshes the shader cannot draw on, your own body in first person and blood soaking through clothing keep EFT's textures. Requires Blood Effects Enabled. When off, or when the shader is unavailable, EFT paints everything. Turning it off removes the wounds drawn so far. Local cosmetic setting: not synchronized, ignored on headless.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		EnvironmentBloodCapacity = config.Bind("Blood | Performance", "Procedural Environment Blood Capacity", 32768, new ConfigDescription(
			"Number of procedural blood stains kept per raid (64 bytes of GPU memory each; 32768 is 2 MiB). The oldest stain is replaced once it is full. Every stain slot in use costs a little GPU vertex work per camera each frame, even when it is far away. Applies from the next raid.",
			new AcceptableValueRange<int>(256, 131072),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 1 }));
		EnvironmentBloodDryTime = config.Bind("Blood | Performance", "Procedural Blood Drying Time (Seconds)", 300f, new ConfigDescription(
			"Seconds until a thin film of procedural blood has dried from wet red to a dark brown crust. Thick blood and pools take up to 1.5 times longer. Applies immediately, also to existing stains. Local cosmetic setting.",
			new AcceptableValueRange<float>(30f, 3600f),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 0 }));

		BloodStressTestCount = config.Bind("Blood | Debug", "Stress Test Stain Count", 4096, new ConfigDescription(
			"Number of stains the stress test buttons paint. EFT keeps at most Maximum Ground Decals of its own (shared with bullet holes); Rupture keeps at most Procedural Environment Blood Capacity.",
			new AcceptableValueRange<int>(1, 131072),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		BloodStressTestRadius = config.Bind("Blood | Debug", "Stress Test Radius (m)", 10f, new ConfigDescription(
			"Radius of the sphere around the camera whose surfaces the stress test paints.",
			new AcceptableValueRange<float>(1f, 50f),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 1 }));
		BloodStressTestActions = config.Bind("Blood | Debug", "Stress Test", "", new ConfigDescription(
			"GPU cost comparison in raid. Paints Stress Test Stain Count stains spread evenly over every world surface within Stress Test Radius of the camera, as EFT blood decals or as Rupture procedural blood, at the same seeded points when painted from the same spot. A quarter are body-hit splashes, the rest bleeding drops, at EFT's decal sizes. Clear removes all Rupture stains and EFT blood decals (bullet holes stay). Local only.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 0, HideDefaultButton = true, CustomDrawer = DrawBloodStressTest }));

		CorrectedLethalImpulse = config.Bind("Ragdolls | Death Reactions", "Corrected Lethal Impulse", true, new ConfigDescription(
			"Both presets inherit movement velocity. New behavior uses one correlated lethal bullet impulse at projectile momentum (times Bullet Momentum Multiplier) and briefly resists joint rotation. Old behavior restores the amplified lethal impulse and passive joints. Applies to new deaths; other settings are preserved. Host synchronized.", null,
			new ConfigurationManagerAttributes { IsAdvanced = false, Order = 100, DispName = "Death Reaction Presets", HideDefaultButton = true, CustomDrawer = DrawDeathReactions }));
		InheritRootVelocity = config.Bind("Ragdolls | Death Reactions", "Inherit Movement Velocity", true, new ConfigDescription(
			"Preserves finite root movement up to 15 m/s on first external handoff, including falling velocity unless the body already lies within 0.5 m of the ground. Never changes subsequent corpse hits. Host synchronized; applies to new deaths.", null, new ConfigurationManagerAttributes { IsAdvanced = true }));
		AngularResistance = config.Bind("Ragdolls | Death Reactions", "Brief Angular Resistance", true, new ConfigDescription(
			"Dying phase: for a moment after death every joint keeps holding the pose it died in, then lets go on its own schedule (knees and hips first, then the trunk, then neck and arms), so the legs buckle and the body follows instead of every joint going limp at once. Shorter for head and neck hits. Never continues animation. Host synchronized; applies to new deaths.",
			null, new ConfigurationManagerAttributes { IsAdvanced = true, DispName = "Dying Phase", Order = 2 }));
		DyingHoldStrength = config.Bind("Ragdolls | Death Reactions", "Dying Hold Strength", DyingPhase.DefaultStrength, new ConfigDescription(
			"Joint torque of the dying phase as a multiple of what holds a standing body (about 150 N·m at knees and hips). Higher values keep the body up longer before it buckles; above about 1.5 more corpses end up kneeling. Host synchronized; applies to new deaths.",
			new AcceptableValueRange<float>(0f, DyingPhase.MaxStrength), new ConfigurationManagerAttributes { IsAdvanced = true, Order = 1 }));
		DyingHoldSeconds = config.Bind("Ragdolls | Death Reactions", "Dying Hold Duration (s)", DyingPhase.DefaultSeconds, new ConfigDescription(
			"Seconds until the last joint has let go in the dying phase, varied by up to ±25 % per death; head and neck hits keep 60 % of it. Each joint's hold fades out smoothly. Host synchronized; applies to new deaths.",
			new AcceptableValueRange<float>(0.1f, DyingPhase.MaxSeconds), new ConfigurationManagerAttributes { IsAdvanced = true, Order = 0 }));
		NeutralPosePull = config.Bind("Ragdolls | Joint Tone", "Neutral Pose Pull (rad/s)", JointTone.DefaultFrequency, new ConfigDescription(
			"How strongly every corpse joint is pulled towards the relaxed NASA neutral body posture (slightly bent knees, hips, elbows and neck) in the middle of its range, as a natural frequency. 0 = no pull there; higher values fold bodies more slowly and settle them closer to the same relaxed pose. Host synchronized; applies to new corpses.",
			new AcceptableValueRange<float>(0f, 20f), new ConfigurationManagerAttributes { IsAdvanced = true, Order = 3 }));
		EndFeelStiffness = config.Bind("Ragdolls | Joint Tone", "End-Feel Stiffness (rad/s)", JointTone.DefaultEndFeelFrequency, new ConfigDescription(
			"Stiffness the pull rises to at a joint's anatomical limit, as a natural frequency. Higher values make joints resist increasingly as they near a limit, so they slow down before hitting it instead of slamming into it. 0 with Neutral Pose Pull 0 = passive joints with hard limits only. Host synchronized; applies to new corpses.",
			new AcceptableValueRange<float>(0f, 60f), new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		EndFeelOnset = config.Bind("Ragdolls | Joint Tone", "End-Feel Onset", JointTone.DefaultEndFeelOnset, new ConfigDescription(
			"Fraction of the way from the middle of a joint's range to its limit where the rise to End-Feel Stiffness begins. Lower values make joints stiffen earlier. Host synchronized; applies to new corpses.",
			new AcceptableValueRange<float>(0f, 0.95f), new ConfigurationManagerAttributes { IsAdvanced = true, Order = 1 }));
		ToneDamping = config.Bind("Ragdolls | Joint Tone", "Tone Damping Ratio", JointTone.DefaultDampingRatio, new ConfigDescription(
			"Damping of the joint pull as a fraction of critical damping. Below 1 limbs swing back and overshoot the neutral pose; above 1 they move sluggishly. Host synchronized; applies to new corpses.",
			new AcceptableValueRange<float>(0f, 3f), new ConfigurationManagerAttributes { IsAdvanced = true, Order = 0 }));
		NeutralPullFade = config.Bind("Ragdolls | Joint Tone", "Neutral Pull Fade (s)", JointTone.DefaultFadeSeconds, new ConfigDescription(
			"Seconds after death over which the Neutral Pose Pull eases out to nothing, so a strong pull can calm the fall and a corpse still propped on its knees slumps instead of being held up. End-feel and damping stay. 0 = the pull never fades. Host synchronized; applies to new corpses.",
			new AcceptableValueRange<float>(0f, 10f), new ConfigurationManagerAttributes { IsAdvanced = true, Order = -1 }));
		PhysXSolver = config.Bind("Ragdolls | Physical Properties", "PhysX Solver", ExternalSolverType.TGS, new ConfigDescription(
			"Solver of Rupture's standalone physics scene. PGS is the solver of EFT's own scene. TGS holds joint chains together more tightly (about half the joint separation in the ragdoll test rig) for 30 to 40 % more physics time with a single ragdoll and up to about three times as much with dozens of loose bodies and a thousand casings. It affects everything in the scene, including casings and gibs. Local setting; takes effect on the next raid.",
			null, new ConfigurationManagerAttributes { IsAdvanced = true, Order = 0 }));
		ShotIntensity = config.Bind("Ragdolls | Physical Properties", "Bullet Momentum Multiplier", 1f, new ConfigDescription(
			"Multiplies projectile momentum. Corrected lethal bullets use 1x presentation gain; legacy lethal fallback and subsequent corpse hits retain the amplified 4x gain.",
			new AcceptableValueRange<float>(0f, 10f), new ConfigurationManagerAttributes { IsAdvanced = true }));
		GrenadeExplIntensity = config.Bind("Ragdolls | Physical Properties", "Grenade Blast Multiplier", 1f, new ConfigDescription(
			"Multiplies EFT grenade strength when applying a radial corpse impulse.",
			new AcceptableValueRange<float>(0f, 10f), new ConfigurationManagerAttributes { IsAdvanced = true }));
		RagdollSleepTime = config.Bind("Ragdolls | Performance", "Ragdoll Sleep Time", 5, new ConfigDescription(
			"Maximum total time in seconds that a corpse may keep dynamic physics. Bodies can settle earlier.",
			new AcceptableValueRange<int>(CorpseSleepPolicy.MinimumDurationSeconds, CorpseSleepPolicy.MaximumDurationSeconds),
			new ConfigurationManagerAttributes { IsAdvanced = true }));
		LocalizedRagdollPhysics = config.Bind("Ragdolls | Performance", "Localized Ragdoll Physics", true, new ConfigDescription(
			"Simulates temporary corpse dynamics in standalone PhysX while retaining the native EFT corpse for hits, looting, dismemberment and cleanup. Unity's already-cooked PhysX geometry is reused; failures leave EFT native corpse physics active.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		ExternalEnvironmentPolicy = config.Bind("Ragdolls | Performance", "External Environment Mode", ExternalEnvironmentMode.ProximityCache, new ConfigDescription(
			"ProximityCache extracts Unity-cooked geometry near each ragdoll. PrebakeEntireRaid captures the complete loaded environment at raid start, builds it on the PhysX owner thread in the background, and commits it atomically; EFT native corpse physics stays active until the commit. Changes take effect on the next raid.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 1 }));
		ExternalPhysXDispatcherThreads = config.Bind("Ragdolls | Performance", "External PhysX Dispatcher Threads", 2, new ConfigDescription(
			"PhysX CPU dispatcher worker count for the standalone scene. Zero executes PhysX tasks on its dedicated scene-owner thread. Changes take effect on the next raid.",
			new AcceptableValueRange<int>(0, 4),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 0 }));
		WakeCorpsesOnImpact = config.Bind("Ragdolls | Physical Properties", "Wake Corpses On Impact", true, new ConfigDescription(
			"Allows later bullets and explosions to reactivate an inert RPT shadow corpse for another bounded Ragdoll Sleep Time. Corpses resting in contact are woken with it. This uses native ragdoll physics, not animated active ragdolls.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 1 }));
		ContinuouslySimulateShadowScene = config.Bind("Ragdolls | Debug", "Continuously Simulate Shadow Scene", false, new ConfigDescription(
			"Continuously steps the standalone PhysX scene while in raid, including with no active ragdolls. This is a profiling aid and does not prevent bodies from sleeping or settling.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 1 }));
		FreezeCorpseRagdollsForWoundDebug = config.Bind("Ragdolls | Debug", "Freeze Corpse Ragdolls For Wound Debug", false, new ConfigDescription(
			"Freezes newly created corpse ragdoll bodies at their death pose so procedural entry and exit wounds can be inspected. This affects only corpse ragdoll motion; wound generation, blood, looting, detached equipment and other physics remain active. Enable before creating the corpse.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		WeaponColliderWireframe = config.Bind("Ragdolls | Debug", "Dropped Weapon Collider Wireframe", false, new ConfigDescription(
			"Draws the actual cooked collider edges of Rupture-managed corpse weapons within 50 metres, through surfaces for inspection. Cyan: rounded convex hull. Yellow: box fallback. Labels show fitted dimensions in metres. Can be toggled during a raid, including for settled weapons. Local graphical diagnostic; does not require debug logging or change physics.",
			null, new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		ProceduralLimbCutDebugOverlay = config.Bind("Dismemberment | Debug", "Procedural Limb Cut Overlay", false, new ConfigDescription(
			"Creates a skinned diagnostic overlay for procedural limb cuts and performs a one-shot EFT decal audit around each cut. The audit logs exact seam UVs, renderer/material bindings, painter queue entries, before/after GPU texture hashes, and immutable/current/prepared/baked mesh vertex layouts including UV0-UV7, color, and bone-weight summaries; its synchronous texture readback has debug-only cost. Green is strongly target-limb weighted, red is selected only through mesh connectivity, yellow is a nearby capsule candidate that was rejected, and cyan crosses a cut-band plane. Enable before making the cut; it can be hidden again live.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		ProceduralLimbClothingCapture = config.Bind("Dismemberment | Debug", "Procedural Limb Clothing Capture", false, new ConfigDescription(
			"Captures distinct successful and failed clothing cuts under BepInEx/diagnostics/Rupture/LimbCuts. Includes bind meshes, weights, selection, exposed edges and loops. Exports on a separate bounded background writer without delaying cut commit or GPU readback; up to four outstanding exports, with excess captures explicitly skipped; limited to 64 successful and 64 failed cases per raid with a 128 MiB soft disk limit. Repeated cases log a stable ID and repeat count. Does not require the overlay.",
			null, new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		ProceduralLimbCutMainThreadBudget = config.Bind("Dismemberment | Performance", "Procedural Limb Cut Main Thread Budget (ms)", 2f, new ConfigDescription(
			"Shared soft main-thread time budget for procedural head wounds and limb cuts per frame. Both pipelines charge the same allowance and alternate first access. Preparation and uploads advance in stages; each pipeline commits at most one cut per update. Expensive native operations remain atomic and may exceed the budget.",
			new AcceptableValueRange<float>(0.5f, 8f),
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 2 }));
		LogShadowSceneStatusEverySecond = config.Bind("Ragdolls | Debug", "Log Shadow Scene Status Every Second", false, new ConfigDescription(
			"Writes backend state, ragdoll counts, environment state and correctness diagnostics to the BepInEx log once per real-time second while in raid.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = 0 }));
		LogShadowScenePerformanceEverySecond = config.Bind("Ragdolls | Debug", "Log Shadow Scene Performance Every Second", false, new ConfigDescription(
			"Collects and writes RPT main-thread, synchronization and external-step timing metrics once per real-time second while in raid. Timing collection is disabled when this toggle is off.",
			null,
			new ConfigurationManagerAttributes { IsAdvanced = true, Order = -1 }));
		// Wire order is fixed by the impact protocol. Diagnostics and machine budgets
		// are deliberately absent; visual simulation settings match the authority.
		_synced = new ConfigEntryBase[] { EnableDismemberment, EnableBloodEffects,
			KillshotStreamDuration, DismembermentStreamDuration, MaxDecals, ShotIntensity,
			GrenadeExplIntensity, RagdollSleepTime, LocalizedRagdollPhysics, WakeCorpsesOnImpact,
			DismembermentMomentumThreshold, AutomaticHeadgearDetachment, LivingBotLegSevering, LivingLegMomentumThreshold, LivingLegSeveringSpecialAI, LivingLegSeveringExplosionsOnly,
			CorrectedLethalImpulse, InheritRootVelocity, AngularResistance, NeutralPosePull, EndFeelStiffness, EndFeelOnset, ToneDamping,
			DyingHoldStrength, DyingHoldSeconds, NeutralPullFade };
		_config.SettingChanged += Changed;
		ApplyJointTone();
	}

	internal const int SynchronizedCount = 26;

	/// <summary>Gives new anatomical joints the current tone settings, local or host-applied.</summary>
	private static void ApplyJointTone() =>
		JointTone.Current = new JointTone(NeutralPosePull.Value, EndFeelStiffness.Value, EndFeelOnset.Value, ToneDamping.Value, NeutralPullFade.Value);

	internal static void SetDeathReactionPreset(bool modern)
	{
		if (_config == null || _hostValues != null) return;
		object[] values = _synced.Select(entry => entry.BoxedValue).ToArray();
		values[16] = values[18] = modern;
		values[17] = true; // Movement inheritance is shared by both presets.
		Assign(values);
		_config.Save();
		ImpactNetwork.ConfigurationChanged();
	}
	private static void DrawDeathReactions(ConfigEntryBase entry)
	{
		bool enabled = UnityEngine.GUI.enabled;
		UnityEngine.GUI.enabled = enabled && _hostValues == null;
		try
		{
			UnityEngine.GUILayout.BeginHorizontal();
			if (UnityEngine.GUILayout.Button("Old behavior")) SetDeathReactionPreset(false);
			if (UnityEngine.GUILayout.Button("New behavior")) SetDeathReactionPreset(true);
			UnityEngine.GUILayout.EndHorizontal();
			bool modern = CorrectedLethalImpulse.Value && InheritRootVelocity.Value && AngularResistance.Value;
			bool old = !CorrectedLethalImpulse.Value && InheritRootVelocity.Value && !AngularResistance.Value;
			UnityEngine.GUILayout.Label((_hostValues != null ? "Host controlled: " : "") + (modern ? "New behavior" : old ? "Old behavior" : "Custom") + " (new deaths)");
		}
		finally { UnityEngine.GUI.enabled = enabled; }
	}
	private static void DrawBloodStressTest(ConfigEntryBase entry)
	{
		UnityEngine.GUILayout.BeginVertical();
		UnityEngine.GUILayout.BeginHorizontal();
		if (UnityEngine.GUILayout.Button("Paint EFT blood")) BloodStressTest.PaintVanilla(BloodStressTestCount.Value, BloodStressTestRadius.Value);
		if (UnityEngine.GUILayout.Button("Paint Rupture blood")) BloodStressTest.PaintProcedural(BloodStressTestCount.Value, BloodStressTestRadius.Value);
		if (UnityEngine.GUILayout.Button("Clear all blood")) BloodStressTest.ClearAll();
		UnityEngine.GUILayout.EndHorizontal();
		if (BloodStressTest.LastResult.Length != 0) UnityEngine.GUILayout.Label(BloodStressTest.LastResult);
		UnityEngine.GUILayout.EndVertical();
	}
	private static ConfigFile _config;
	private static ConfigEntryBase[] _synced = Array.Empty<ConfigEntryBase>();
	private static object[] _localValues, _hostValues;
	private static bool _applying;
	internal static string[] CaptureVisuals() => _synced.Select(entry => entry.GetSerializedValue()).ToArray();

	internal static bool ApplyHostVisuals(string[] values)
	{
		if (values == null || values.Length != SynchronizedCount || _synced.Length != SynchronizedCount) return false;
		var parsed = new object[values.Length];
		try
		{
			for (int i = 0; i < values.Length; i++)
			{
				if (values[i] == null || values[i].Length > 64) return false;
				parsed[i] = TomlTypeConverter.ConvertToValue(values[i], _synced[i].SettingType);
				if (parsed[i] == null || !_synced[i].SettingType.IsInstanceOfType(parsed[i])) return false;
				if (parsed[i] is float number && (float.IsNaN(number) || float.IsInfinity(number))) return false;
				if (_synced[i].Description.AcceptableValues?.IsValid(parsed[i]) == false) return false;
			}
		}
		catch { return false; }
		// Parse the whole snapshot before changing any live settings.
		_localValues ??= _synced.Select(entry => entry.BoxedValue).ToArray();
		_hostValues = parsed;
		Assign(parsed);
		return true;
	}

	internal static void RestoreLocal()
	{
		if (_localValues != null) Assign(_localValues);
		_localValues = null; _hostValues = null;
	}

	private static void Assign(object[] values)
	{
		bool previousApplying = _applying, previousSave = _config.SaveOnConfigSet;
		_applying = true; _config.SaveOnConfigSet = false;
		try { for (int i = 0; i < values.Length; i++) _synced[i].BoxedValue = values[i]; }
		finally { _config.SaveOnConfigSet = previousSave; _applying = previousApplying; }
	}

	private static void Changed(object sender, SettingChangedEventArgs args)
	{
		// Host snapshots assign these too (with _applying set), and they must reach new joints either way.
		if (args.ChangedSetting == NeutralPosePull || args.ChangedSetting == EndFeelStiffness || args.ChangedSetting == EndFeelOnset ||
			args.ChangedSetting == ToneDamping || args.ChangedSetting == NeutralPullFade)
			ApplyJointTone();
		if (_applying || !_synced.Contains(args.ChangedSetting)) return;
		if (_hostValues != null) Assign(_hostValues); // Client UI cannot override the authority.
		else ImpactNetwork.ConfigurationChanged();
	}

	// ConfigFile.Save also runs when a local debug option changes. Serialize the
	// client's own visual preferences while keeping host overrides in memory.
	internal static bool BeforeSave(ConfigFile config)
	{
		if (!ReferenceEquals(config, _config) || _localValues == null) return false;
		Assign(_localValues);
		return true;
	}
	internal static void AfterSave(bool restore)
	{
		if (restore && _hostValues != null) Assign(_hostValues);
	}
}
