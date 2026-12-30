using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.AssetsManager;
using EFT.Interactive;
using Il2CppSystems.Effects;
using UnityEngine;
using UnityEngine.Rendering;
using Rupture.Clothing;
using SPTushonka.Reflection.Il2Cpp;
using Rupture.Dismemberment.Classes.Limbs;
using BodyRendererList = Il2CppSystem.Collections.Generic.List<BodyRenderer>;

namespace Rupture.Dismemberment.Classes.BloodStreams;

/// <summary>
/// Blood and bullet holes on bodies, clothing and gear, drawn by <c>Rupture/BodyWounds</c> instead of EFT's texture
/// painter, which keeps one render texture per painted mesh. A hit captures the body's pose, a worker finds the surface in
/// each mesh's rest pose, and the wound is kept as one 80-byte record that every camera draws from.
/// </summary>
/// <remarks>
/// Main thread only, apart from the jobs. EFT's painter keeps every renderer this cannot draw: a mesh in an unknown vertex format, a
/// scaled renderer, the local player's own body, or everything while the feature is off, headless or failed.
/// </remarks>
internal static class BodyWoundSystem
{
    /// <summary>A paint request this close to a handled shot is the same hit reported by another caller (HollywoodFX).</summary>
    private const float SameHitDistance = 0.03f;
    private const float SameHitSeconds = 1f;
    private const float ExitTwinDistance = 0.05f;
    private const float ExitTwinSeconds = 0.1f;
    /// <summary>A bullet that meets the surface flatter than this (cosine) tears along it.</summary>
    private const float GrazeCosine = 0.2f;
    private const float PruneSeconds = 2f;
    private const float UnseenSeconds = 30f;
    private const float MeshBudgetMilliseconds = 1f;
    private const int BoneSearchDepth = 6;

    /// <summary>One renderer that carries or may carry wounds.</summary>
    private sealed class Skin
    {
        internal Renderer Renderer;
        internal SkinnedMeshRenderer Body;
        internal MeshFilter Filter;
        internal Transform[] Bones;
        internal BodyWoundSurfaceKind Kind;
        /// <summary>The mesh <see cref="Surface"/> was built for.</summary>
        internal Mesh Mesh;
        internal BodyWoundSurface Surface;
        internal RebuildJob Rebuild;
        internal Pose Pose;
        internal int PoseFrame = -1;

        internal Mesh CurrentMesh => Body != null ? Body.sharedMesh : Filter != null ? Filter.sharedMesh : null;
    }

    private sealed class Rest
    {
        internal Mesh Source;
        internal BodyWoundMesh Data;
        /// <summary>The bundles that may hold an unreadable mesh, the item's own first; null for a readable one.</summary>
        internal ClothingBundleSource[] Bundles;
        /// <summary>Runs while an unreadable mesh is read from its bundle.</summary>
        internal Task<BodyWoundMesh> Reading;
        /// <summary>Jobs that need the mesh being read.</summary>
        internal readonly List<WoundJob> Parked = new List<WoundJob>();
        internal bool IsSupported;
        /// <summary>Read once per mesh.</summary>
        internal int BindposeCount;
    }

    /// <summary>Bone matrices at the moment of a hit, shared by the jobs of one frame and then reused.</summary>
    private sealed class Pose
    {
        internal Matrix4x4[] Bones = Array.Empty<Matrix4x4>();
        internal int Users;
    }

    private abstract class WoundJob : ManagedGeometryJob
    {
        /// <summary>Builds missing rest geometry within the budget; false to try again next frame.</summary>
        internal abstract bool Prepare(long deadline);
        internal abstract void Apply();
    }

    private sealed class Target
    {
        internal Skin Skin;
        internal Mesh Mesh;
        internal Rest Rest;
        internal Pose Pose;
        internal int Bone;
        internal BodyWoundHit Hit;
        internal BodyWound Wound;
        internal int WoundBone;
        internal readonly List<int> Triangles = new List<int>();
    }

    private sealed class HitJob : WoundJob
    {
        internal readonly List<Target> Targets = new List<Target>();

        internal override bool Prepare(long deadline)
        {
            for (int i = 0; i < Targets.Count; i++)
                if (!TryBuildRest(Targets[i].Rest, deadline)) return false;
            return true;
        }

        protected override bool TryExecute(out string failure)
        {
            for (int i = 0; i < Targets.Count; i++)
            {
                Target target = Targets[i];
                if (target.Rest.Data != null &&
                    BodyWoundProjection.TryPlace(target.Rest.Data, target.Pose.Bones, target.Bone, target.Hit, out target.Wound, out target.WoundBone))
                    BodyWoundSurface.FindTriangles(target.Rest.Data, target.Wound, target.Triangles);
            }
            failure = null;
            return true;
        }

        internal override void Apply()
        {
            for (int i = 0; i < Targets.Count; i++)
            {
                Target target = Targets[i];
                Release(target.Pose);
                if (Succeeded && target.Triangles.Count > 0 && target.Skin.Renderer != null) AddWound(target);
            }
        }
    }

    /// <summary>Indexes existing wounds on another mesh: the same renderer after a cut or a clothing change, a gib, or an opened head.</summary>
    private sealed class RebuildJob : WoundJob
    {
        internal Skin Skin;
        internal Mesh Mesh;
        internal Rest Rest;
        internal BodyWound[] Wounds;
        internal ushort[] Bones;
        internal Matrix4x4[] SourceBindposes;
        internal BodyWoundSurface Surface;
        /// <summary>Wounds that arrived while the job ran.</summary>
        internal readonly List<(BodyWound Wound, int Bone)> Late = new List<(BodyWound, int)>();

        internal override bool Prepare(long deadline) => TryBuildRest(Rest, deadline);

        protected override bool TryExecute(out string failure)
        {
            failure = null;
            if (Rest.Data == null) return false;
            Surface = new BodyWoundSurface(Skin.Renderer, Rest.Data, Skin.Kind);
            Matrix4x4[] bindposes = Rest.Data.Bindposes;
            for (int i = 0; i < Wounds.Length; i++)
            {
                BodyWound wound = Wounds[i];
                int bone = Bones[i];
                if (bone < bindposes.Length && bone < SourceBindposes.Length && bindposes[bone] != SourceBindposes[bone])
                    wound = wound.Transformed(bindposes[bone].inverse * SourceBindposes[bone]);
                Surface.Add(wound, bone);
            }
            return true;
        }

        internal override void Apply()
        {
            // A newer rebuild replaced this one, or the renderer is gone.
            if (Skin.Rebuild != this || Skin.Renderer == null) return;
            Skin.Rebuild = null;
            if (!Succeeded) return;
            for (int i = 0; i < Late.Count; i++) Surface.Add(Late[i].Wound, Late[i].Bone);
            SetSurface(Skin, Mesh, Surface);
        }
    }

    private static readonly Dictionary<int, Skin> Skins = new Dictionary<int, Skin>();
    private static readonly List<Skin> Wounded = new List<Skin>();
    private static readonly Dictionary<int, Rest> Rests = new Dictionary<int, Rest>();
    /// <summary>Rests whose mesh is being read from its bundle.</summary>
    private static readonly List<Rest> BeingRead = new List<Rest>();
    private static readonly List<int> Stale = new List<int>();
    private static readonly Stack<Pose> FreePoses = new Stack<Pose>();
    private static readonly Queue<WoundJob> Waiting = new Queue<WoundJob>();
    private static readonly Queue<WoundJob> Running = new Queue<WoundJob>();
    private static readonly BodyRendererList BodyRenderers = new BodyRendererList();
    private static readonly BodyRendererList LeftToEft = new BodyRendererList();
    private static readonly List<Renderer> UnsupportedRenderers = new List<Renderer>();
    private static readonly (Vector3 Point, float Time)[] RecentHits = new (Vector3, float)[16];
    private static int _nextRecentHit;
    private static BodyWoundCameras _cameras;
    private static Material _material;
    private static RenderTexture _sheet;
    private static bool _failed;
    private static bool _isShotHandled;
    private static bool _isSplash;
    private static float _nextPrune;

    /// <summary>Whether wounds are drawn by the shader. False hands everything to EFT's painter.</summary>
    internal static bool IsActive => _cameras != null && IsEnabled;

    /// <summary>Whether the feature is on and its shaders are loaded, before the first raid created its resources.</summary>
    internal static bool IsAvailable => IsEnabled && WoundResources.GetShader(BodyWoundSurface.ShaderName) != null &&
        WoundResources.GetShader(BodyWoundSheet.ShaderName) != null;

    private static bool IsEnabled => !_failed && RuptureConfiguration.ProceduralBodyWounds?.Value == true &&
        RuptureConfiguration.EnableBloodEffects?.Value == true && !MultiplayerRuntime.Current.IsHeadless;

    #region Hits

    /// <summary>Takes over the body paint of a shot. Called from the ShotDelegate prefix, before damage changes the pose or kills.</summary>
    /// <returns>The previous scope, for <see cref="EndShot"/>.</returns>
    internal static bool BeginShot(EFT.Ballistics.Shot shot)
    {
        bool previous = _isShotHandled;
        _isShotHandled = false;
        if (shot == null || !IsActive) return previous;
        try
        {
            _isShotHandled = TryTakeShot(shot);
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
        return previous;
    }

    internal static void EndShot(bool previous) => _isShotHandled = previous;

    /// <summary>Paints blood without damage through EFT's own entry point, for wounds that are real geometry.</summary>
    internal static void PaintSplash(Effects effects, BodyRendererList renderers, Vector3 point, Vector3 direction)
    {
        _isSplash = true;
        try
        {
            effects.PlayerMeshesHit(renderers, point, direction);
        }
        finally
        {
            _isSplash = false;
        }
    }

    /// <summary>
    /// Takes the renderers it can draw out of an EFT paint request.
    /// </summary>
    /// <param name="direction">Into the surface.</param>
    /// <returns>What EFT's painter still has to paint; <paramref name="renderers"/> itself when that is everything.</returns>
    internal static BodyRendererList TakePaint(BodyRendererList renderers, Vector3 point, Vector3 direction)
    {
        if (!IsActive || renderers == null || BelongsToLocalPlayer(renderers)) return renderers;
        try
        {
            float now = Time.realtimeSinceStartup;
            if (!_isShotHandled && IsFinite(point) && IsFinite(direction) && direction.sqrMagnitude > 1e-6f && (_isSplash || !IsRecentHit(point, now)))
            {
                // No live shot: a melee hit, a hit replayed by another mod, or one of our own splashes.
                var hit = new BodyWoundHit
                {
                    Kind = _isSplash ? BodyWoundKind.Splash : BodyWoundKind.Entry, Point = point, Direction = direction.normalized,
                    Volume = _isSplash ? 0.9f : 0.7f, Time = now, Seed = Seed(point, 0u)
                };
                Queue(renderers, hit, null, isStopped: false, exit: false);
            }
            return KeepUnsupported(renderers);
        }
        catch (Exception exception)
        {
            Fail(exception);
            return renderers;
        }
    }

    private static bool TryTakeShot(EFT.Ballistics.Shot shot)
    {
        if (shot.IsFlyingOutOfTime || shot.AvoidAdditionalDamage || !IsFinite(shot.HitPoint)) return false;
        bool isStopped = shot.BlockedBy.HasValue || shot.DeflectedBy.HasValue;
        bool isPlate = shot.HittedBallisticCollider is ArmorPlateCollider;
        if (!TryResolveBody(shot, isPlate, out PlayerBody body, out Player player, out bool isAlive)) return false;
        if (isAlive && player == Singleton<GameWorld>.Instance?.MainPlayer) return false;
        float now = Time.realtimeSinceStartup;
        RecentHits[_nextRecentHit] = (shot.HitPoint, now);
        _nextRecentHit = (_nextRecentHit + 1) % RecentHits.Length;
        // The far side of a collider is covered by the exit below, and a round through a plate by the body behind it.
        if (!shot.IsForwardHit || (isPlate && !isStopped)) return true;

        Vector3 velocity = shot.CurrentVelocity;
        Vector3 direction = velocity.sqrMagnitude > 0.01f ? velocity.normalized : shot.Direction.normalized;
        if (!IsFinite(direction) || direction.sqrMagnitude < 0.5f) return true;
        BodyRenderers.Clear();
        body.GetBodyRenderersNonAlloc(BodyRenderers);
        float volume = Mathf.Clamp(0.45f + shot.Damage / 160f, 0.45f, 1f);
        // A dead body bleeds out of the hole, not in spurts.
        if (!isAlive) volume *= 0.7f;
        var hit = new BodyWoundHit
        {
            Kind = Mathf.Abs(Vector3.Dot(direction, shot.HitNormal)) < GrazeCosine ? BodyWoundKind.Graze : BodyWoundKind.Entry,
            Point = shot.HitPoint, Direction = direction, Volume = volume, Time = now,
            Seed = Seed(shot.HitPoint, (uint)shot.RandomSeed ^ (uint)shot.FragmentIndex * 0x9E3779B9u)
        };
        Transform bone = shot.HitCollider != null ? shot.HitCollider.transform : null;
        Queue(BodyRenderers, hit, bone, isStopped, exit: false);
        if (!isStopped && TryGetExitDirection(shot, out hit.Direction))
        {
            hit.Kind = BodyWoundKind.Exit;
            hit.Seed ^= 0x5851F42Du;
            Queue(BodyRenderers, hit, bone, isStopped: false, exit: true);
        }
        BodyRenderers.Clear();
        return true;
    }

    private static bool TryResolveBody(EFT.Ballistics.Shot shot, bool isPlate, out PlayerBody body, out Player player, out bool isAlive)
    {
        body = null;
        player = null;
        isAlive = false;
        if (isPlate) player = ((ArmorPlateCollider)shot.HittedBallisticCollider).Player as Player;
        else
        {
            if (!PulsatingBloodStreamSystem.TryResolveBodyHit(shot, out BodyPartCollider part, out Corpse corpse, out _)) return false;
            if (corpse != null)
            {
                if (!Rupture.Ragdolls.Classes.RagdollCoordinator.TryGetInteractionTarget(corpse, out var target)) return false;
                body = target.PlayerBody;
                return body != null;
            }
            player = part.Player as Player;
        }
        if (player == null) return false;
        body = player.PlayerBody;
        isAlive = player.HealthController != null && player.HealthController.IsAlive;
        return body != null;
    }

    /// <summary>The mean direction of what continues past the body; false when the round stayed inside.</summary>
    private static bool TryGetExitDirection(EFT.Ballistics.Shot shot, out Vector3 direction)
    {
        direction = Vector3.zero;
        EFT.Ballistics.Shot.EBulletState state = shot.BulletState;
        if (state != EFT.Ballistics.Shot.EBulletState.DeviationHit && state != EFT.Ballistics.Shot.EBulletState.FragmentationHit) return false;
        var children = shot.Fragments;
        if (children == null) return false;
        for (int i = 0; i < children.Count; i++)
        {
            Vector3 child = children[i].Direction;
            if (IsFinite(child)) direction += child.normalized;
        }
        if (direction.sqrMagnitude < 1e-4f) return false;
        direction.Normalize();
        return true;
    }

    private static void Queue(BodyRendererList renderers, BodyWoundHit hit, Transform bone, bool isStopped, bool exit)
    {
        HitJob job = null;
        // An exit is searched up to a body's thickness away from the entry.
        float reach = exit ? 0.5f : 0.15f;
        for (int group = 0; group < renderers.Count; group++)
        {
            BodyRenderer entry = renderers[group];
            var members = entry.Renderers;
            if (members == null) continue;
            bool isGear = entry.DecalType != EDecalTextureType.Blood;
            BodyWoundHit placed = hit;
            if (isStopped)
            {
                // Armour took the round: a scuffed crater on the gear, nothing on the body under it.
                if (!isGear) continue;
                placed.Kind = BodyWoundKind.Absorbed;
                placed.Volume = 0.3f;
            }
            else if (isGear && hit.Kind != BodyWoundKind.Splash)
            {
                if (!exit) placed.Kind = BodyWoundKind.ThroughArmor;
                placed.Volume *= 0.35f;
            }
            placed.ReachNeighbours = !isGear && !exit;
            for (int i = 0; i < members.Length; i++)
            {
                Renderer renderer = members[i];
                if (!BodyDecalRendering.IsBodySurface(renderer) || !TryGetSkin(renderer, entry.DecalType, out Skin skin, out Mesh mesh, out Rest rest) ||
                    renderer.bounds.SqrDistance(hit.Point) > reach * reach) continue;
                var target = new Target
                {
                    Skin = skin, Mesh = mesh, Rest = rest, Pose = CapturePose(skin), Bone = FindBone(skin.Bones, bone), Hit = placed
                };
                if (IsBeingRead(rest))
                {
                    // Reading takes a moment; the rest of the body must not wait for it.
                    var parked = new HitJob();
                    parked.Targets.Add(target);
                    rest.Parked.Add(parked);
                    continue;
                }
                job ??= new HitJob();
                job.Targets.Add(target);
            }
        }
        if (job != null) Waiting.Enqueue(job);
    }

    private static BodyRendererList KeepUnsupported(BodyRendererList renderers)
    {
        LeftToEft.Clear();
        for (int group = 0; group < renderers.Count; group++)
        {
            BodyRenderer entry = renderers[group];
            var members = entry.Renderers;
            if (members == null) continue;
            UnsupportedRenderers.Clear();
            for (int i = 0; i < members.Length; i++)
            {
                Renderer renderer = members[i];
                if (BodyDecalRendering.IsBodySurface(renderer) && !TryGetSkin(renderer, entry.DecalType, out _, out _, out _)) UnsupportedRenderers.Add(renderer);
            }
            if (UnsupportedRenderers.Count > 0)
                LeftToEft.Add(new BodyRenderer { DecalType = entry.DecalType, Renderers = UnsupportedRenderers.ToArray() });
        }
        UnsupportedRenderers.Clear();
        return LeftToEft;
    }

    /// <summary>
    /// The local player's own body is drawn as first-person arms and a shadow; EFT's painter keeps handling it until death.
    /// </summary>
    private static bool BelongsToLocalPlayer(BodyRendererList renderers)
    {
        Player local = Singleton<GameWorld>.Instance?.MainPlayer;
        if (local == null || local.HealthController == null || !local.HealthController.IsAlive) return false;
        for (int group = 0; group < renderers.Count; group++)
        {
            var entry = renderers[group].Renderers;
            for (int i = 0; entry != null && i < entry.Length; i++)
                if (entry[i] != null) return entry[i].transform.IsChildOf(local.Transform.Original);
        }
        return false;
    }

    private static bool IsRecentHit(Vector3 point, float now)
    {
        for (int i = 0; i < RecentHits.Length; i++)
            if (RecentHits[i].Time > 0f && now - RecentHits[i].Time < SameHitSeconds &&
                (RecentHits[i].Point - point).sqrMagnitude < SameHitDistance * SameHitDistance) return true;
        return false;
    }

    #endregion

    #region Skins

    /// <summary>
    /// Gives <paramref name="destination"/> its own copy of the wounds on <paramref name="source"/>: a severed part, or a
    /// replacement for a renderer that is about to be hidden. Repeated calls do nothing once a copy exists.
    /// </summary>
    internal static void CopyWounds(Renderer source, Renderer destination)
    {
        if (!IsActive || source == null || destination == null || !Skins.TryGetValue(source.GetInstanceID(), out Skin from) || from.Surface == null) return;
        try
        {
            if (!TryGetSkin(destination, EDecalTextureType.Blood, out Skin to, out Mesh mesh, out Rest rest) || to.Surface != null || to.Rebuild != null) return;
            to.Kind = from.Kind;
            QueueRebuild(to, from.Surface, mesh, rest);
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    /// <summary>False when the shader cannot draw on the renderer as it is now.</summary>
    private static bool TryGetSkin(Renderer renderer, EDecalTextureType type, out Skin skin, out Mesh mesh, out Rest rest)
    {
        int id = renderer.GetInstanceID();
        if (!Skins.TryGetValue(id, out skin))
        {
            var body = renderer as SkinnedMeshRenderer;
            skin = new Skin { Renderer = renderer, Body = body, Filter = body == null ? renderer.GetComponent<MeshFilter>() : null, Kind = KindOf(renderer, type) };
            Skins.Add(id, skin);
        }
        mesh = skin.CurrentMesh;
        rest = null;
        if (mesh == null) return false;
        rest = GetRest(mesh, renderer);
        if (!rest.IsSupported) return false;
        if (skin.Body == null)
        {
            // Sizes are in metres of the mesh, so a scaled renderer would scale its blood.
            Vector3 scale = renderer.transform.lossyScale;
            return IsUnit(scale.x) && IsUnit(scale.y) && IsUnit(scale.z);
        }
        skin.Bones ??= skin.Body.bones;
        return skin.Bones.Length > 0 && skin.Bones.Length == rest.BindposeCount;
    }

    private static bool IsUnit(float scale) => scale > 0.8f && scale < 1.25f;

    private static BodyWoundSurfaceKind KindOf(Renderer renderer, EDecalTextureType type)
    {
        if (type == EDecalTextureType.Metal) return BodyWoundSurfaceKind.Armor;
        if (type != EDecalTextureType.Blood) return BodyWoundSurfaceKind.Fabric;
        string name = renderer.name;
        return name.IndexOf("head", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("hand", StringComparison.OrdinalIgnoreCase) >= 0
            ? BodyWoundSurfaceKind.Skin : BodyWoundSurfaceKind.Fabric;
    }

    private static Rest GetRest(Mesh mesh, Renderer renderer)
    {
        int id = mesh.GetInstanceID();
        if (!Rests.TryGetValue(id, out Rest rest))
        {
            rest = new Rest { Source = mesh, IsSupported = BodyWoundMesh.Supports(mesh) };
            if (rest.IsSupported && !mesh.isReadable)
            {
                rest.Bundles = ClothingBundleLoader.SourcesFor(ItemBundle(renderer));
                rest.IsSupported = rest.Bundles.Length > 0;
                if (!rest.IsSupported && RupturePlugin.Log.IsDebugEnabled)
                    RupturePlugin.Log.LogInfo($"RPT gear mesh has no known bundle, EFT's painter marks it: mesh={mesh.name}, renderer={renderer.name}.");
            }
            // Mesh.bindposeCount is stripped from the game's engine, and reading the array copies it.
            if (rest.IsSupported) rest.BindposeCount = mesh.bindposes.Length;
            Rests.Add(id, rest);
        }
        return rest;
    }

    /// <summary>The bundle of the item the renderer belongs to; null when it is not part of an item.</summary>
    private static string ItemBundle(Renderer renderer) =>
        renderer.GetComponentInParent<AssetPoolObject>(true)?.ResourceType?.ItemTemplate?.Prefab?.path;

    /// <summary>Whether a job has to wait for the mesh. The first question about an unreadable mesh starts reading it.</summary>
    private static bool IsBeingRead(Rest rest)
    {
        if (rest.Reading != null) return true;
        if (rest.Bundles == null || rest.Data != null || !rest.IsSupported || rest.Source == null) return false;
        Mesh mesh = rest.Source;
        Bounds bounds = mesh.bounds;
        var request = new BundleMeshRequest
        {
            Bundles = rest.Bundles, Name = mesh.name, VertexCount = mesh.vertexCount, IndexCounts = new int[mesh.subMeshCount],
            Bounds = new[] { bounds.center.x, bounds.center.y, bounds.center.z, bounds.extents.x, bounds.extents.y, bounds.extents.z }
        };
        for (int i = 0; i < request.IndexCounts.Length; i++) request.IndexCounts[i] = (int)mesh.GetIndexCount(i);
        Matrix4x4[] bindposes = mesh.bindposes;
        rest.Reading = Task.Run(() =>
        {
            BodyWoundMeshSource source = BundleMeshReader.Read(request);
            // Unity's vector math runs in the engine.
            using (MainThread.AttachToIl2Cpp()) return new BodyWoundMesh(source, bindposes);
        });
        BeingRead.Add(rest);
        return true;
    }

    private static void FinishReading()
    {
        for (int i = BeingRead.Count - 1; i >= 0; i--)
        {
            Rest rest = BeingRead[i];
            if (!rest.Reading.IsCompleted) continue;
            BeingRead.RemoveAt(i);
            string name = rest.Source != null ? rest.Source.name : "unloaded";
            if (rest.Reading.IsCompletedSuccessfully)
            {
                rest.Data = rest.Reading.Result;
                if (RupturePlugin.Log.IsDebugEnabled)
                    RupturePlugin.Log.LogInfo($"RPT gear mesh read: mesh={name}, vertices={rest.Data.Positions.Length}, waitingWounds={rest.Parked.Count}, bundle={rest.Bundles[0].Key}.");
            }
            else
            {
                // The waiting hits stay without a wound; EFT's painter gets the next ones.
                rest.IsSupported = false;
                RupturePlugin.Log.LogWarning($"Gear mesh '{name}' could not be read from {rest.Bundles[0].Key}; EFT's painter marks it instead: {rest.Reading.Exception?.GetBaseException()}");
            }
            rest.Reading = null;
            for (int job = 0; job < rest.Parked.Count; job++) Waiting.Enqueue(rest.Parked[job]);
            rest.Parked.Clear();
        }
    }

    private static bool TryBuildRest(Rest rest, long deadline)
    {
        if (rest.Data != null || !rest.IsSupported || rest.Source == null) return true;
        if (System.Diagnostics.Stopwatch.GetTimestamp() > deadline) return false;
        rest.Data = new BodyWoundMesh(rest.Source);
        return true;
    }

    private static Pose CapturePose(Skin skin)
    {
        if (skin.PoseFrame == Time.frameCount && skin.Pose.Users > 0)
        {
            skin.Pose.Users++;
            return skin.Pose;
        }
        Pose pose = FreePoses.Count > 0 ? FreePoses.Pop() : new Pose();
        int count = skin.Bones?.Length ?? 1;
        if (pose.Bones.Length < count) pose.Bones = new Matrix4x4[count];
        if (skin.Bones == null) pose.Bones[0] = skin.Renderer.localToWorldMatrix;
        else
            for (int i = 0; i < count; i++)
                pose.Bones[i] = skin.Bones[i] != null ? skin.Bones[i].localToWorldMatrix : Matrix4x4.zero;
        pose.Users = 1;
        skin.Pose = pose;
        skin.PoseFrame = Time.frameCount;
        return pose;
    }

    private static void Release(Pose pose)
    {
        if (--pose.Users == 0) FreePoses.Push(pose);
    }

    /// <summary>The bone a collider hangs on; -1 when it belongs to another hierarchy, such as a corpse's physics shadow.</summary>
    private static int FindBone(Transform[] bones, Transform collider)
    {
        if (bones == null) return -1;
        for (int depth = 0; depth < BoneSearchDepth && collider != null; depth++, collider = collider.parent)
        {
            for (int i = 0; i < bones.Length; i++)
                if (bones[i] == collider) return i;
        }
        return -1;
    }

    private static void AddWound(Target target)
    {
        Skin skin = target.Skin;
        if (skin.Rebuild != null)
        {
            skin.Rebuild.Late.Add((target.Wound, target.WoundBone));
            return;
        }
        if (skin.Surface == null) SetSurface(skin, target.Mesh, new BodyWoundSurface(skin.Renderer, target.Rest.Data, skin.Kind));
        // One round can pass several colliders of the same body part, each with its own exit through the same surface.
        if (target.Hit.Kind == BodyWoundKind.Exit && skin.Surface.HasTwin(target.Wound, ExitTwinDistance, ExitTwinSeconds)) return;
        if (ReferenceEquals(skin.Surface.Rest, target.Rest.Data)) skin.Surface.Add(target.Wound, target.WoundBone, target.Triangles);
        else skin.Surface.Add(target.Wound, target.WoundBone);
    }

    private static void SetSurface(Skin skin, Mesh mesh, BodyWoundSurface surface)
    {
        if (skin.Surface == null) Wounded.Add(skin);
        else RemoveSurface(skin);
        skin.Surface = surface;
        skin.Mesh = mesh;
        _cameras.Add(surface);
    }

    private static void RemoveSurface(Skin skin)
    {
        _cameras.Remove(skin.Surface);
        skin.Surface.Dispose();
    }

    private static void QueueRebuild(Skin skin, BodyWoundSurface wounds, Mesh mesh, Rest rest)
    {
        var job = new RebuildJob
        {
            Skin = skin, Mesh = mesh, Rest = rest, Wounds = new BodyWound[wounds.Count], Bones = new ushort[wounds.Count],
            SourceBindposes = wounds.Rest.Bindposes
        };
        for (int i = 0; i < wounds.Count; i++)
        {
            job.Wounds[i] = wounds[i];
            job.Bones[i] = (ushort)wounds.BoneOf(i);
        }
        if (skin.Rebuild != null) job.Late.AddRange(skin.Rebuild.Late);
        skin.Rebuild = job;
        if (IsBeingRead(rest)) rest.Parked.Add(job);
        else Waiting.Enqueue(job);
    }

    #endregion

    #region Lifetime

    /// <summary>Applies finished work and follows mesh changes. Once per frame while a raid world exists.</summary>
    internal static void Update()
    {
        if (!IsEnabled)
        {
            if (_cameras != null) Reset();
            return;
        }
        try
        {
            if (_cameras == null && !TryCreateResources()) return;
            float now = Time.realtimeSinceStartup;
            // The sheet lives only on the GPU; a lost device leaves it empty.
            if (!_sheet.IsCreated()) CreateSheet();
            Shader.SetGlobalFloat(BloodSplatRenderer.TimeId, now);
            Shader.SetGlobalFloat(BloodSplatRenderer.DryTimeId, RuptureConfiguration.EnvironmentBloodDryTime.Value);
            FinishReading();
            while (Running.Count > 0 && Running.Peek().Completed)
            {
                WoundJob job = Running.Dequeue();
                if (!job.Succeeded && job.Failure != null) throw new InvalidOperationException(job.Failure);
                job.Apply();
            }
            FollowMeshes();
            long deadline = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(MeshBudgetMilliseconds * System.Diagnostics.Stopwatch.Frequency / 1000.0);
            // Strictly in order, so a wound never overtakes the rebuild it belongs after.
            while (Waiting.Count > 0 && Waiting.Peek().Prepare(deadline)) Running.Enqueue(ManagedGeometryWorker.Enqueue(Waiting.Dequeue()));
            if (now >= _nextPrune)
            {
                _nextPrune = now + PruneSeconds;
                Prune(now);
            }
        }
        catch (Exception exception)
        {
            Fail(exception);
        }
    }

    /// <summary>Removes every wound (raid end, feature turned off). Keeps the shared sheet.</summary>
    internal static void Reset()
    {
        foreach (WoundJob job in Running) job.Cancelled = true;
        Running.Clear();
        Waiting.Clear();
        FreePoses.Clear();
        _cameras?.Dispose();
        _cameras = null;
        for (int i = 0; i < Wounded.Count; i++) Wounded[i].Surface.Dispose();
        Wounded.Clear();
        Skins.Clear();
        BeingRead.Clear();
        foreach (Rest rest in Rests.Values) rest.Data?.Dispose();
        Rests.Clear();
        Array.Clear(RecentHits, 0, RecentHits.Length);
        _isShotHandled = false;
    }

    /// <summary>Releases everything, including the shared sheet.</summary>
    internal static void Shutdown()
    {
        Reset();
        if (_material != null) UnityEngine.Object.Destroy(_material);
        if (_sheet != null)
        {
            _sheet.Release();
            UnityEngine.Object.Destroy(_sheet);
        }
        _material = null;
        _sheet = null;
    }

    private static bool TryCreateResources()
    {
        if (!Singleton<GameWorld>.Instantiated) return false;
        if (!IsAvailable)
        {
            if (WoundResources.IsLoading) return false;
            _failed = true;
            RupturePlugin.Log.LogWarning("Procedural body wounds are unavailable, EFT's painter is used instead: the shaders are not in the loaded bundles.");
            return false;
        }
        if (_material == null)
        {
            _material = new Material(WoundResources.GetShader(BodyWoundSurface.ShaderName)) { hideFlags = HideFlags.HideAndDontSave };
            // As for the environment blood: EFT takes ambient from the SH probe in this variant.
            _material.EnableKeyword("LIGHTPROBE_SH");
        }
        if (_sheet == null) CreateSheet();
        // Its shader property ids come from the engine: resolve them here, before a job can be the first to touch the class.
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(BodyWoundSurface).TypeHandle);
        _cameras = new BodyWoundCameras(_material, CameraEvent.BeforeLighting, EnvironmentBlood.IsEligible);
        return true;
    }

    private static void CreateSheet()
    {
        if (_sheet != null) UnityEngine.Object.Destroy(_sheet);
        _sheet = BodyWoundSheet.Create(WoundResources.GetShader(BodyWoundSheet.ShaderName));
        Shader.SetGlobalTexture(BodyWoundSheet.SheetId, _sheet);
    }

    /// <summary>Limb cuts and EFT's clothing swaps replace the mesh of a renderer that keeps its rest pose.</summary>
    private static void FollowMeshes()
    {
        for (int i = 0; i < Wounded.Count; i++)
        {
            Skin skin = Wounded[i];
            if (skin.Renderer == null) continue;
            Mesh mesh = skin.CurrentMesh;
            if (mesh == null || mesh == skin.Mesh) continue;
            // Triangle indices of the old mesh mean nothing on the new one, so nothing is drawn until the rebuild is applied.
            _cameras.Remove(skin.Surface);
            skin.Mesh = mesh;
            skin.Bones = null;
            Rest rest = GetRest(mesh, skin.Renderer);
            if (rest.IsSupported) QueueRebuild(skin, skin.Surface, mesh, rest);
        }
    }

    private static void Prune(float now)
    {
        for (int i = Wounded.Count - 1; i >= 0; i--)
        {
            if (Wounded[i].Renderer != null) continue;
            RemoveSurface(Wounded[i]);
            Wounded.RemoveAt(i);
        }
        Stale.Clear();
        foreach (KeyValuePair<int, Skin> entry in Skins)
            if (entry.Value.Renderer == null) Stale.Add(entry.Key);
        for (int i = 0; i < Stale.Count; i++) Skins.Remove(Stale[i]);
        Stale.Clear();
        foreach (KeyValuePair<int, Rest> entry in Rests)
            if (entry.Value.Source == null && entry.Value.Reading == null) Stale.Add(entry.Key);
        for (int i = 0; i < Stale.Count; i++)
        {
            Rests[Stale[i]].Data?.Dispose();
            Rests.Remove(Stale[i]);
        }
        _cameras.ReleaseUnseen(now - UnseenSeconds);
    }

    private static void Fail(Exception exception)
    {
        _failed = true;
        RupturePlugin.Log.LogError("Procedural body wounds failed and are off for this session; EFT's painter takes over: " + exception);
        Reset();
    }

    private static bool IsFinite(Vector3 value) =>
        !float.IsNaN(value.x + value.y + value.z) && !float.IsInfinity(value.x + value.y + value.z);

    private static uint Seed(Vector3 point, uint salt)
    {
        unchecked
        {
            return ((uint)(int)(point.x * 997f) * 73856093u ^ (uint)(int)(point.y * 997f) * 19349663u ^ (uint)(int)(point.z * 997f) * 83492791u) + salt;
        }
    }

    #endregion
}
