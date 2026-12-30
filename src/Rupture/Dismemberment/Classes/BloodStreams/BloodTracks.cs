using System.Collections.Generic;
using Comfort.Common;
using EFT;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Rupture.Dismemberment.Classes.Packets;
using UnityEngine;

namespace Rupture.Dismemberment.Classes.BloodStreams;

/// <summary>
/// Procedural blood left by things moving through or out of blood: shoe prints after stepping in a
/// wet pool, drag smears under moving corpses, gib landings and slides, blast sprays around bodies,
/// drips under fresh hits, pools seeping out under corpses, and the periodic drops under bleeders
/// that have no rendered stream. Everything is local cosmetics on each graphical peer: every peer
/// sees the same players move and shots land, and paints its own stains. Bounded arrays only;
/// nothing allocates per frame.
/// </summary>
/// <remarks>Main thread only. Inactive unless procedural environment blood is.</remarks>
internal static class BloodTracks
{
    private const int MaximumWalkers = 32;
    private const int MaximumCorpses = 48;
    private const int MaximumGibs = 16;
    private const int MaximumBlastBodies = 24;
    private const int RecentBlasts = 4;
    private const int RecentBlastBodies = 16;
    /// <summary>A body sprays fully at most once per this many seconds; repeat blasts (explosive rounds) add only fresh splats.</summary>
    private const float BlastBodyCooldown = 1.5f;

    private const float FootLength = 0.29f;
    private const float FootSpacing = 0.09f;
    /// <summary>Blood a sole keeps per print it makes; each foot runs out on its own.</summary>
    private const float FootprintDecay = 0.7f;
    private const float FootprintMinimumBlood = 0.08f;
    private const float PoolScanInterval = 0.15f;

    private const float CorpseSettleSeconds = 2f;
    private const float CorpseCheckInterval = 0.1f;
    private const float SmearSegment = 0.3f;
    private const float SmearWidth = 0.32f;
    private const float SmearBloodPerMetre = 0.22f;
    private const float CorpseGroundClearance = 0.4f;

    private const int MaximumWounded = 64;
    /// <summary>Hits older than this no longer count toward a corpse's pool (healed or long since dried).</summary>
    private const float WoundMemorySeconds = 120f;
    private const int MaximumDrops = 96;
    private const int MaximumLightBleeders = 32;
    private const float LightBleedScanInterval = 0.5f;
    private const float SeepInterval = 1f;
    /// <summary>Pool volume (radius 0.16 * sqrt(volume)): 14 is about 0.6 m, a body riddled with rounds.</summary>
    private const float MaximumSeepVolume = 14f;
    private const float SeepPerDamage = 0.035f;
    private const float SeepFirstFeed = 1.2f;

    private struct Wounded
    {
        internal Player Player;
        internal float Damage;
        internal float Worst;
        internal Transform Wound;
        internal float At;
    }

    private struct Drop
    {
        internal float At;
        internal Vector3 From;
        internal Vector3 Velocity;
        internal float Radius;
        internal float Volume;
        internal float Feed;
        internal uint Seed;
    }

    private struct LightBleeder
    {
        internal Player Player;
        internal float NextAt;
        internal int Scan;
    }

    private const float GibSeconds = 10f;
    private const float GibLandingSpeed = 2f;
    private const float GibSmearSegment = 0.25f;

    private struct Walker
    {
        internal Player Player;
        internal Vector3 Last;
        internal float Travel;
        internal float Speed;
        internal float BloodLeft;
        internal float BloodRight;
        internal bool Left;
    }

    private struct CorpseTrack
    {
        internal Transform Pelvis;
        internal float DiedAt;
        internal float NextCheck;
        internal bool Started;
        internal bool OnGround;
        internal Vector3 Last;
        internal Vector3 LastGround;
        internal float Blood;
        internal long Smear;
        internal Transform Wound;
        internal float SeepLeft;
        internal float NextSeep;
        internal bool Seeping;
        internal Vector3 SeepFrom;
    }

    private struct Gib
    {
        internal Transform Root;
        internal int IgnoreMask;
        internal float Until;
        internal Vector3 Last;
        internal Vector3 Velocity;
        internal float NextLanding;
        internal bool OnGround;
        internal Vector3 SmearFrom;
        internal long Smear;
    }

    private static readonly Walker[] Walkers = new Walker[MaximumWalkers];
    private static readonly CorpseTrack[] Corpses = new CorpseTrack[MaximumCorpses];
    private static readonly Gib[] Gibs = new Gib[MaximumGibs];
    private static readonly Wounded[] WoundedPlayers = new Wounded[MaximumWounded];
    private static readonly Drop[] Drops = new Drop[MaximumDrops];
    private static readonly LightBleeder[] LightBleeders = new LightBleeder[MaximumLightBleeders];
    // An engine array: a managed one is copied for the query and the results never come back.
    private static readonly Il2CppReferenceArray<Collider> BlastColliders = new Il2CppReferenceArray<Collider>(256);
    private static readonly Transform[] BlastRoots = new Transform[MaximumBlastBodies];
    private static readonly Vector3[] BlastSums = new Vector3[MaximumBlastBodies];
    private static readonly int[] BlastCounts = new int[MaximumBlastBodies];
    private static readonly Vector4[] Blasts = new Vector4[RecentBlasts];
    private static System.IntPtr _stampList;
    private static int _stampVersion;
    private static float _nextStamp;
    private static int _blastWrite;
    private static readonly int[] BlastBodyIds = new int[RecentBlastBodies];
    private static readonly float[] BlastBodyTimes = new float[RecentBlastBodies];
    private static int _blastBodyWrite;
    private static float _nextPoolScan;
    private static float _nextLightScan;
    private static int _lightScan;
    private static bool _hitsFaulted;
    private static uint _seed = 0x2545F491u;
    private static int _groundMask;
    private static int _bodyMask;

    /// <summary>World geometry only: no bodies, corpses or casings.</summary>
    internal static int GroundMask => _groundMask != 0 ? _groundMask :
        _groundMask = (int)EFTHardSettings.Instance.ENVIRONMENT_HIT_MASK & ~LayerMask.GetMask("Deadbody", "HitCollider", "Player", "Shells");

    private static float WetSeconds => 0.5f * RuptureConfiguration.EnvironmentBloodDryTime.Value;

    internal static void Update(BloodStainWriter writer, float now)
    {
        float deltaTime = Time.deltaTime;
        if (deltaTime <= 0f) return;
        if (now >= _nextPoolScan)
        {
            _nextPoolScan = now + PoolScanInterval;
            ScanPoolSteps(writer, now);
        }
        UpdateWalkers(writer, now, deltaTime);
        UpdateCorpses(writer, now);
        UpdateGibs(writer, now, deltaTime);
        UpdateDrops(writer, now);
        if (now >= _nextLightScan)
        {
            _nextLightScan = now + LightBleedScanInterval;
            UpdateLightBleeders(writer, now);
        }
    }

    internal static void Reset()
    {
        System.Array.Clear(Walkers, 0, Walkers.Length);
        System.Array.Clear(Corpses, 0, Corpses.Length);
        System.Array.Clear(Gibs, 0, Gibs.Length);
        System.Array.Clear(WoundedPlayers, 0, WoundedPlayers.Length);
        System.Array.Clear(Drops, 0, Drops.Length);
        System.Array.Clear(LightBleeders, 0, LightBleeders.Length);
        System.Array.Clear(Blasts, 0, Blasts.Length);
        System.Array.Clear(BlastBodyIds, 0, BlastBodyIds.Length);
        System.Array.Clear(BlastBodyTimes, 0, BlastBodyTimes.Length);
        _blastBodyWrite = 0;
        _nextPoolScan = 0f;
        _nextLightScan = 0f;
        _lightScan = 0;
    }

    #region Footprints

    /// <summary>Anyone standing in a wet pool gets a fully bloody sole.</summary>
    private static void ScanPoolSteps(BloodStainWriter writer, float now)
    {
        if (!Singleton<GameWorld>.Instantiated) return;
        var players = Singleton<GameWorld>.Instance.AllAlivePlayersList;
        float wet = WetSeconds;
        for (int i = 0; i < players.Count; i++)
        {
            Player player = players[i];
            if (player == null || !writer.InWetPool(player.Position, now, wet)) continue;
            int slot = FindWalker(player);
            if (slot < 0)
            {
                slot = FreeWalker();
                Walkers[slot] = new Walker { Player = player, Last = player.Position, Left = (Next() & 1) == 0 };
            }
            Walkers[slot].BloodLeft = 1f;
            Walkers[slot].BloodRight = 1f;
        }
    }

    private static void UpdateWalkers(BloodStainWriter writer, float now, float deltaTime)
    {
        for (int i = 0; i < Walkers.Length; i++)
        {
            ref Walker walker = ref Walkers[i];
            if (walker.Player == null) continue;
            Player player = walker.Player;
            if (player.HealthController == null || !player.HealthController.IsAlive)
            {
                walker = default;
                continue;
            }
            Vector3 position = player.Position;
            Vector3 step = position - walker.Last;
            step.y = 0f;
            float distance = step.magnitude;
            walker.Last = position;
            // Teleports and respawns do not leave a trail.
            if (distance > 2f) { walker.Travel = 0f; continue; }
            walker.Speed = Mathf.Lerp(walker.Speed, distance / deltaTime, Mathf.Clamp01(deltaTime * 8f));
            walker.Travel += distance;
            // Steps lengthen with speed: about 0.7 m walking, 1 m running.
            float stride = Mathf.Clamp(0.55f + 0.09f * walker.Speed, 0.6f, 1.1f);
            if (walker.Travel < stride || distance < 1e-4f) continue;
            walker.Travel -= stride;
            Vector3 walk = step / distance;
            // Prints point where the body faces, not where it moves: backpedalling and
            // strafing leave prints pointing forward, and the feet sit either side of the body.
            Vector3 facing = player.Transform.Original.forward;
            facing.y = 0f;
            facing = facing.sqrMagnitude > 1e-4f ? facing.normalized : walk;
            Vector3 right = Vector3.Cross(Vector3.up, facing);
            Vector3 foot = position + right * (walker.Left ? -FootSpacing : FootSpacing);
            bool left = walker.Left;
            walker.Left = !left;
            if (!GroundHit(foot + Vector3.up * 0.25f, 0.6f, GroundMask, out RaycastHit hit)) continue;
            // Still standing in the pool: the soles stay soaked and the pool hides the print.
            if (writer.InWetPool(hit.point, now, WetSeconds)) { walker.BloodLeft = walker.BloodRight = 1f; continue; }
            ref float blood = ref left ? ref walker.BloodLeft : ref walker.BloodRight;
            if (blood >= FootprintMinimumBlood)
            {
                // Toe-off slip only when running forward.
                float slip = Mathf.Clamp01((walker.Speed - 4f) / 3f) * Mathf.Clamp01(Vector3.Dot(walk, facing) * 2f - 1f);
                writer.AddFootprint(hit.point, hit.normal, facing, FootLength, left, blood, slip, Next(), now);
                blood *= FootprintDecay;
            }
            if (walker.BloodLeft < FootprintMinimumBlood && walker.BloodRight < FootprintMinimumBlood) walker = default;
        }
    }

    private static int FindWalker(Player player)
    {
        for (int i = 0; i < Walkers.Length; i++) if (Walkers[i].Player == player) return i;
        return -1;
    }

    private static int FreeWalker()
    {
        int driest = 0;
        for (int i = 0; i < Walkers.Length; i++)
        {
            if (Walkers[i].Player == null) return i;
            if (Walkers[i].BloodLeft + Walkers[i].BloodRight < Walkers[driest].BloodLeft + Walkers[driest].BloodRight) driest = i;
        }
        return driest;
    }

    #endregion

    #region Corpse drag smears and seep pools

    /// <summary>
    /// Follows a fresh corpse so that dragging, sliding or blasting it along the floor smears blood, and
    /// so that blood seeps out under it into a pool once it lies still. Works for any mover (Rupture physics,
    /// drag mods, explosions): it only watches the pelvis. The pool grows with the damage the body took
    /// (<see cref="BodyHit"/>) and how it died, and seeps from under its worst wound.
    /// </summary>
    internal static void TrackCorpse(Player player, EDamageType damageType)
    {
        Transform pelvis = player?.PlayerBones?.Pelvis?.Original;
        if (pelvis == null) return;
        float now = Time.realtimeSinceStartup;
        int slot = 0;
        for (int i = 0; i < Corpses.Length; i++)
        {
            if (Corpses[i].Pelvis == pelvis) return;
            if (Corpses[i].Pelvis == null) { slot = i; break; }
            if (Corpses[i].DiedAt < Corpses[slot].DiedAt) slot = i;
        }
        float seep = SeepVolume(player, damageType, now, out Transform wound);
        // The fall after death is not a drag: start watching once the body has settled.
        Corpses[slot] = new CorpseTrack
        {
            Pelvis = pelvis, DiedAt = now, NextCheck = now + CorpseSettleSeconds, Blood = 1f, Wound = wound, SeepLeft = seep
        };
    }

    /// <summary>Pool volume for a fresh corpse: its recent hits plus how it died. Takes its hit record.</summary>
    private static float SeepVolume(Player player, EDamageType damageType, float now, out Transform wound)
    {
        wound = null;
        float damage = 0f;
        for (int i = 0; i < WoundedPlayers.Length; i++)
        {
            if (WoundedPlayers[i].Player != player) continue;
            if (now - WoundedPlayers[i].At <= WoundMemorySeconds)
            {
                damage = WoundedPlayers[i].Damage;
                wound = WoundedPlayers[i].Wound;
            }
            WoundedPlayers[i] = default;
            break;
        }
        float volume = damage > 0f ? 0.8f + SeepPerDamage * damage : 0f;
        switch (damageType)
        {
            case EDamageType.LightBleeding:
            case EDamageType.HeavyBleeding:
            case EDamageType.Explosion:
            case EDamageType.Landmine:
                volume += 3f;
                break;
            case EDamageType.Melee:
                volume += 1f;
                break;
        }
        return Mathf.Min(volume, MaximumSeepVolume);
    }

    private static void UpdateCorpses(BloodStainWriter writer, float now)
    {
        float dryTime = RuptureConfiguration.EnvironmentBloodDryTime.Value;
        for (int i = 0; i < Corpses.Length; i++)
        {
            ref CorpseTrack corpse = ref Corpses[i];
            if (corpse.Pelvis == null) continue;
            if (now < corpse.NextCheck) continue;
            // A corpse stays wet enough to smear for about the drying time.
            float freshness = 1f - (now - corpse.DiedAt) / dryTime;
            if (freshness <= 0f)
            {
                corpse = default;
                continue;
            }
            corpse.NextCheck = now + CorpseCheckInterval;
            Vector3 position = corpse.Pelvis.position;
            if (!corpse.Started)
            {
                corpse.Started = true;
                corpse.Last = position;
                corpse.OnGround = GroundBelow(position, out corpse.LastGround, out _);
                continue;
            }
            if (corpse.SeepLeft > 0f && now >= corpse.NextSeep) Seep(writer, ref corpse, position, now);
            Vector3 moved = position - corpse.Last;
            moved.y = 0f;
            float distance = moved.magnitude;
            if (distance < SmearSegment) continue;
            corpse.Last = position;
            bool onGround = GroundBelow(position, out Vector3 ground, out Vector3 normal);
            // Flung or carried bodies (and teleports) leave no smear between the two points.
            if (onGround && corpse.OnGround && distance < 1.5f)
            {
                if (writer.InWetPool(ground, now, WetSeconds)) corpse.Blood = 1f;
                float blood = Mathf.Max(corpse.Blood, 0.3f * freshness);
                corpse.Smear = writer.AddSmear(corpse.LastGround, ground, normal, SmearWidth, blood, Next(), now, corpse.Smear);
                corpse.Blood *= Mathf.Exp(-SmearBloodPerMetre * distance);
            }
            else corpse.Smear = 0;
            corpse.OnGround = onGround;
            corpse.LastGround = ground;
        }
    }

    /// <summary>
    /// One second's seep under a still corpse: a first feed that starts the pool right away, then shrinking
    /// feeds that let it spread for a while. A moving body smears instead; the seep waits until it lies still.
    /// </summary>
    private static void Seep(BloodStainWriter writer, ref CorpseTrack corpse, Vector3 pelvis, float now)
    {
        corpse.NextSeep = now + SeepInterval;
        Vector3 moved = pelvis - corpse.SeepFrom;
        corpse.SeepFrom = pelvis;
        if (moved.sqrMagnitude > 0.01f) return;
        Transform source = corpse.Wound != null ? corpse.Wound : corpse.Pelvis;
        if (!GroundHit(source.position + Vector3.up * 0.3f, 1.3f, GroundMask, out RaycastHit hit)) return;
        float amount = corpse.Seeping
            ? Mathf.Min(corpse.SeepLeft, Mathf.Max(0.3f, corpse.SeepLeft * 0.15f))
            : Mathf.Min(corpse.SeepLeft, SeepFirstFeed);
        corpse.Seeping = true;
        corpse.SeepLeft -= amount;
        writer.Seep(hit.point, hit.normal, amount, Next(), now);
    }

    private static bool GroundBelow(Vector3 point, out Vector3 ground, out Vector3 normal)
    {
        if (GroundHit(point + Vector3.up * 0.2f, 0.2f + CorpseGroundClearance, GroundMask, out RaycastHit hit))
        {
            ground = hit.point;
            normal = hit.normal;
            return true;
        }
        ground = point;
        normal = Vector3.up;
        return false;
    }

    #endregion

    #region Gibs

    /// <summary>
    /// Follows a severed limb for a few seconds: hard landings splat, slides smear. <paramref name="segment"/> is the moving
    /// transform that carries the wound, i.e. the gib's cut-side segment.
    /// </summary>
    internal static void TrackGib(Transform segment)
    {
        if (segment == null) return;
        float now = Time.realtimeSinceStartup;
        int slot = 0;
        for (int i = 0; i < Gibs.Length; i++)
        {
            if (Gibs[i].Root == null || now >= Gibs[i].Until) { slot = i; break; }
            if (Gibs[i].Until < Gibs[slot].Until) slot = i;
        }
        Vector3 position = segment.position;
        Gibs[slot] = new Gib
        {
            Root = segment, IgnoreMask = GroundMask & ~(1 << segment.gameObject.layer), Until = now + GibSeconds,
            Last = position, SmearFrom = position
        };
    }

    private static void UpdateGibs(BloodStainWriter writer, float now, float deltaTime)
    {
        for (int i = 0; i < Gibs.Length; i++)
        {
            ref Gib gib = ref Gibs[i];
            if (gib.Root == null) continue;
            if (now >= gib.Until) { gib = default; continue; }
            Vector3 position = gib.Root.position;
            Vector3 velocity = (position - gib.Last) / deltaTime;
            gib.Last = position;
            Vector3 previous = gib.Velocity;
            gib.Velocity = velocity;
            // A landing: falling fast, then suddenly not (stopped or bounced).
            if (previous.y < -GibLandingSpeed && velocity.y > previous.y * 0.4f && now >= gib.NextLanding &&
                GroundHit(position + Vector3.up * 0.15f, 0.6f, gib.IgnoreMask, out RaycastHit landing))
            {
                gib.NextLanding = now + 0.15f;
                float speed = previous.magnitude;
                writer.AddSplat(landing.point, landing.normal, previous, Mathf.Lerp(0.04f, 0.1f, Mathf.Clamp01(speed / 8f)), 0.9f,
                    Next(), now, 0.2f);
                gib.SmearFrom = landing.point;
                gib.OnGround = true;
                gib.Smear = 0;
                continue;
            }
            Vector3 slide = position - gib.SmearFrom;
            slide.y = 0f;
            if (slide.sqrMagnitude < GibSmearSegment * GibSmearSegment) continue;
            RaycastHit ground = default;
            bool onGround = Mathf.Abs(velocity.y) < 1f &&
                GroundHit(position + Vector3.up * 0.15f, 0.4f, gib.IgnoreMask, out ground);
            gib.Smear = onGround && gib.OnGround
                ? writer.AddSmear(gib.SmearFrom, ground.point, ground.normal, 0.1f, 0.8f, Next(), now, gib.Smear)
                : 0;
            gib.OnGround = onGround;
            gib.SmearFrom = onGround ? ground.point : position;
        }
    }

    #endregion

    #region Blasts

    /// <summary>
    /// Blood thrown off every body inside a blast radius with a clear line to the blast: a broad floor
    /// spray pushed away from it and a few sprays on whatever surfaces lie beyond. Several hooks can
    /// report one blast; repeats within half a second and metre are ignored.
    /// </summary>
    internal static void Blast(Vector3 center, float radius)
    {
        if (!(radius > 0.1f) || !EnvironmentBlood.TryGetWriter(out BloodStainWriter writer)) return;
        float now = Time.realtimeSinceStartup;
        for (int i = 0; i < Blasts.Length; i++)
        {
            Vector4 recent = Blasts[i];
            if (now - recent.w < 0.5f && ((Vector3)recent - center).sqrMagnitude < 1f) return;
        }
        Blasts[_blastWrite] = new Vector4(center.x, center.y, center.z, now);
        _blastWrite = (_blastWrite + 1) % Blasts.Length;

        if (_bodyMask == 0) _bodyMask = LayerMask.GetMask("Deadbody", "HitCollider");
        int count = Physics.OverlapSphereNonAlloc(center, radius, BlastColliders, _bodyMask, QueryTriggerInteraction.Ignore);
        int bodies = 0;
        for (int i = 0; i < count; i++)
        {
            Collider collider = BlastColliders[i];
            BlastColliders[i] = null;
            if (collider == null) continue;
            Transform root = collider.transform.root;
            int body = 0;
            while (body < bodies && BlastRoots[body] != root) body++;
            if (body == bodies)
            {
                if (bodies == MaximumBlastBodies) continue;
                BlastRoots[bodies] = root;
                BlastSums[bodies] = Vector3.zero;
                BlastCounts[bodies++] = 0;
            }
            BlastSums[body] += collider.bounds.center;
            BlastCounts[body]++;
        }
        for (int body = 0; body < bodies; body++)
        {
            Transform root = BlastRoots[body];
            BlastRoots[body] = null;
            SprayBody(writer, BlastSums[body] / BlastCounts[body], center, radius, now, ReserveBlastBody(root.GetInstanceID(), now));
        }
    }

    /// <summary>Whether the body may spray fully now: not within <see cref="BlastBodyCooldown"/> of its last full spray.</summary>
    private static bool ReserveBlastBody(int id, float now)
    {
        for (int i = 0; i < BlastBodyIds.Length; i++)
        {
            if (BlastBodyIds[i] != id) continue;
            if (now - BlastBodyTimes[i] < BlastBodyCooldown) return false;
            BlastBodyTimes[i] = now;
            return true;
        }
        BlastBodyIds[_blastBodyWrite] = id;
        BlastBodyTimes[_blastBodyWrite] = now;
        _blastBodyWrite = (_blastBodyWrite + 1) % BlastBodyIds.Length;
        return true;
    }

    private static void SprayBody(BloodStainWriter writer, Vector3 body, Vector3 center, float radius, float now, bool full)
    {
        Vector3 away = body - center;
        float distance = away.magnitude;
        if (distance > radius) return;
        // Shielded bodies are not hit.
        if (distance > 0.3f && Physics.Raycast(center, away / distance, distance - 0.3f, GroundMask, QueryTriggerInteraction.Ignore)) return;
        float strength = Mathf.Lerp(1f, 0.35f, distance / radius);
        Vector3 push = distance > 0.01f ? away / distance : Vector3.up;
        Vector3 flat = new Vector3(push.x, 0f, push.z);
        flat = flat.sqrMagnitude > 0.01f ? flat.normalized : Vector3.forward;

        // A broad spray on the floor around and beyond the body, plus heavy splats under it. The spray lands
        // steeply (stretch about 1.5): a flatter one would draw a box several metres long.
        if (GroundHit(body + Vector3.up * 0.1f, 2.2f, GroundMask, out RaycastHit floor))
        {
            if (full)
                writer.AddSpatter(floor.point + flat * (0.25f * strength), floor.normal, flat * 6f + Vector3.down * 5f,
                    Mathf.Lerp(0.6f, 1.2f, strength), Mathf.Lerp(0.6f, 1f, strength), Next(), now);
            for (int i = 0; i < 3; i++)
            {
                Vector2 offset = Random.insideUnitCircle * 0.45f;
                Vector3 point = floor.point + new Vector3(offset.x, 0f, offset.y) + flat * (0.2f * i);
                writer.AddSplat(point, floor.normal, flat * 3f + Vector3.down * 3f, Random.Range(0.04f, 0.08f), 0.9f, Next(), now, 0.3f * strength);
            }
        }
        if (!full) return;
        // Sprays on surfaces beyond the body: walls, crates, ceilings above upward blasts.
        Vector3 side = Vector3.Cross(Vector3.up, flat);
        int rays = strength > 0.6f ? 5 : 3;
        for (int i = 0; i < rays; i++)
        {
            Vector3 direction = (push + side * Random.Range(-0.7f, 0.7f) + Vector3.up * Random.Range(-0.5f, 0.9f)).normalized;
            if (!Physics.Raycast(body, direction, out RaycastHit hit, 2.5f * strength + 0.5f, GroundMask, QueryTriggerInteraction.Ignore)) continue;
            float reach = Mathf.Clamp01(hit.distance / 3f);
            writer.AddSpatter(hit.point, hit.normal, direction * 10f, Mathf.Lerp(0.3f, 0.7f, strength) * Mathf.Lerp(0.8f, 1.3f, reach),
                Mathf.Lerp(0.5f, 1f, strength) * Mathf.Lerp(1f, 0.6f, reach), Next(), now);
        }
    }

    #endregion

    #region Wound drips

    /// <summary>
    /// A shot that reached flesh (rounds stopped or deflected by armor never get here): a few drops fall
    /// straight down from the wound over the next second or two, drifting with a moving victim, and a living
    /// victim's hit counts toward the pool its corpse will seep. Called from the ShotDelegate prefix.
    /// </summary>
    /// <remarks>This is the patch boundary: failures disable the feature for the session.</remarks>
    internal static void BodyHit(EFT.Ballistics.Shot shot)
    {
        if (_hitsFaulted || shot == null || !EnvironmentBlood.TryGetWriter(out _)) return;
        try
        {
            BodyHitCore(shot);
        }
        catch (System.Exception exception)
        {
            _hitsFaulted = true;
            RupturePlugin.Log.LogError("Wound drips failed and were disabled for this session: " + exception);
        }
    }

    private static void BodyHitCore(EFT.Ballistics.Shot shot)
    {
        if (shot.IsFlyingOutOfTime || !shot.IsForwardHit || shot.BlockedBy.HasValue || shot.DeflectedBy.HasValue ||
            shot.AvoidAdditionalDamage || !(shot.Damage > 0f)) return;
        Vector3 point = shot.HitPoint;
        if (!(Mathf.Abs(point.x) + Mathf.Abs(point.y) + Mathf.Abs(point.z) < 1e6f) ||
            !PulsatingBloodStreamSystem.TryResolveBodyHit(shot, out BodyPartCollider bodyPart, out _, out _)) return;
        float now = Time.realtimeSinceStartup;
        float damage = Mathf.Min(shot.Damage, 150f);
        // A corpse has little flow left.
        float amount = 0.5f;
        Vector3 drift = Vector3.zero;
        if (bodyPart != null && bodyPart.Player is Player player && player.HealthController != null && player.HealthController.IsAlive)
        {
            amount = 1f;
            RecordWound(player, bodyPart.Collider != null ? bodyPart.Collider.transform : bodyPart.transform, damage, now);
            Vector3 velocity = CharacterMotion.Velocity(player);
            drift = new Vector3(velocity.x, 0f, velocity.z);
        }
        int drops = Mathf.Clamp(Mathf.RoundToInt((2f + damage / 30f) * amount), 1, 5);
        for (int i = 0; i < drops; i++)
        {
            float delay = i == 0 ? Random.Range(0.1f, 0.3f) : Random.Range(0.25f, 1.8f);
            Vector2 offset = Random.insideUnitCircle * 0.05f;
            QueueDrop(new Drop
            {
                At = now + delay, From = point + drift * delay + new Vector3(offset.x, 0f, offset.y),
                Velocity = drift + Vector3.down * 3f,
                Radius = i == 0 ? Random.Range(0.018f, 0.028f) : Random.Range(0.008f, 0.018f),
                Volume = Random.Range(0.55f, 0.85f), Feed = 0.06f * amount, Seed = Next()
            });
        }
    }

    private static void RecordWound(Player player, Transform wound, float damage, float now)
    {
        int slot = -1, oldest = 0;
        for (int i = 0; i < WoundedPlayers.Length; i++)
        {
            if (WoundedPlayers[i].Player == player) { slot = i; break; }
            if (slot < 0 && WoundedPlayers[i].Player == null) slot = i;
            if (WoundedPlayers[i].At < WoundedPlayers[oldest].At) oldest = i;
        }
        if (slot < 0) slot = oldest;
        ref Wounded wounded = ref WoundedPlayers[slot];
        if (wounded.Player != player || now - wounded.At > WoundMemorySeconds)
            wounded = new Wounded { Player = player };
        wounded.Damage += damage;
        wounded.At = now;
        // The pool seeps from under the worst wound.
        if (damage >= wounded.Worst)
        {
            wounded.Worst = damage;
            wounded.Wound = wound;
        }
    }

    private static void QueueDrop(in Drop drop)
    {
        for (int i = 0; i < Drops.Length; i++)
        {
            if (Drops[i].At > 0f) continue;
            Drops[i] = drop;
            return;
        }
    }

    private static void UpdateDrops(BloodStainWriter writer, float now)
    {
        for (int i = 0; i < Drops.Length; i++)
        {
            ref Drop drop = ref Drops[i];
            if (drop.At <= 0f || now < drop.At) continue;
            if (GroundHit(drop.From, 2.5f, GroundMask, out RaycastHit hit))
                writer.AddSplat(hit.point, hit.normal, drop.Velocity, drop.Radius, drop.Volume, drop.Seed, now, drop.Feed);
            drop = default;
        }
    }

    #endregion

    #region Light bleeding drops

    /// <summary>
    /// A sparse drop every 3-6 s under light bleeders whose stream is not rendered (rendered streams drop
    /// their own blood). Heavy bleeders are left to the heavy-bleeding stamp timer below.
    /// </summary>
    private static void UpdateLightBleeders(BloodStainWriter writer, float now)
    {
        if (!Singleton<GameWorld>.Instantiated) return;
        int scan = ++_lightScan;
        var players = Singleton<GameWorld>.Instance.AllAlivePlayersList;
        for (int i = 0; i < players.Count; i++)
        {
            Player player = players[i];
            if (player == null || !LightBleeding(player)) continue;
            int slot = FindLightBleeder(player);
            if (slot < 0)
            {
                slot = FreeLightBleeder();
                if (slot < 0) continue;
                LightBleeders[slot] = new LightBleeder { Player = player, NextAt = now + Random.Range(0.5f, 3f) };
            }
            ref LightBleeder bleeder = ref LightBleeders[slot];
            bleeder.Scan = scan;
            if (now < bleeder.NextAt) continue;
            bleeder.NextAt = now + Random.Range(3f, 6f);
            if (PulsatingBloodStreamSystem.HasRenderedStream(player) ||
                !GroundHit(player.Position + Vector3.up * 0.3f, 1.5f, GroundMask, out RaycastHit hit)) continue;
            Vector3 velocity = CharacterMotion.Velocity(player);
            Vector2 offset = Random.insideUnitCircle * 0.12f;
            writer.AddSplat(hit.point + new Vector3(offset.x, 0f, offset.y), hit.normal,
                new Vector3(velocity.x, 0f, velocity.z) + Vector3.down * 2.5f, Random.Range(0.012f, 0.022f), 0.5f, Next(), now, 0.05f);
        }
        for (int i = 0; i < LightBleeders.Length; i++)
            if (LightBleeders[i].Player != null && LightBleeders[i].Scan != scan) LightBleeders[i] = default;
    }

    private static bool LightBleeding(Player player)
    {
        bool light = false;
        for (int part = 0; part < 7; part++)
        {
            if (PulsatingBloodStreamSystem.HasLivingWound(player, (EBodyPart)part, BloodStreamTriggerKind.HeavyWound)) return false;
            light |= PulsatingBloodStreamSystem.HasLivingWound(player, (EBodyPart)part, BloodStreamTriggerKind.LightWound);
        }
        return light;
    }

    private static int FindLightBleeder(Player player)
    {
        for (int i = 0; i < LightBleeders.Length; i++) if (LightBleeders[i].Player == player) return i;
        return -1;
    }

    private static int FreeLightBleeder()
    {
        for (int i = 0; i < LightBleeders.Length; i++) if (LightBleeders[i].Player == null) return i;
        return -1;
    }

    #endregion

    #region Heavy bleeding drops

    /// <summary>
    /// Replaces EFT's heavy-bleeding stamp timer (<c>EffectsCommutator.UpdatePlayersBleedings</c>, KB
    /// <c>effects/heavy-bleeding-floor-decals.md</c>) while procedural blood is on: same players, same
    /// 1-3 s timer and downward ray, but bleeders whose stream is rendered already drop their own blood,
    /// so only the others (beyond the rendered-stream limit, human head bleeds) get a drop cluster.
    /// </summary>
    /// <returns>Whether EFT's own method should still run.</returns>
    internal static bool ReplaceStockBleeding(Il2CppSystem.Collections.Generic.List<Il2CppSystem.Collections.Generic.KeyValuePair<IPlayer, float>> bleeders)
    {
        if (!EnvironmentBlood.ReplacesStockBleeding) return true;
        if (bleeders == null || !EnvironmentBlood.TryGetWriter(out BloodStainWriter writer)) return false;
        float time = Time.time;
        // Reading an entry allocates a wrapper and this runs every frame: look only once a timer is due or the list changed.
        if (bleeders.Pointer == _stampList && bleeders._version == _stampVersion && time <= _nextStamp) return false;
        float now = Time.realtimeSinceStartup;
        float maxDistance = EFTHardSettings.Instance.DRAW_BLEEDING_MAX_DISTANCE;
        float next = float.MaxValue;
        for (int i = 0; i < bleeders.Count; i++)
        {
            var bleeder = bleeders[i];
            float due = bleeder.Value;
            if (time <= due) { next = Mathf.Min(next, due); continue; }
            due = time + Random.Range(1f, 3f);
            next = Mathf.Min(next, due);
            bleeders[i] = new Il2CppSystem.Collections.Generic.KeyValuePair<IPlayer, float>(bleeder.Key, due);
            if (!(bleeder.Key is Player player) || PulsatingBloodStreamSystem.HasRenderedStream(player)) continue;
            if (!Physics.Raycast(player.Position, Vector3.down, out RaycastHit hit, maxDistance, EFTHardSettings.Instance.ENVIRONMENT_HIT_MASK,
                QueryTriggerInteraction.Ignore)) continue;
            Vector3 velocity = CharacterMotion.Velocity(player);
            Vector3 fall = velocity + Vector3.down * 2.5f;
            // One drop with a pool share (a standing bleeder pools up in a few seconds) and two
            // smaller drops trailing behind a moving one.
            writer.AddSplat(hit.point, hit.normal, fall, Random.Range(0.03f, 0.045f), 0.65f, Next(), now, 0.3f);
            Vector3 behind = new Vector3(-velocity.x, 0f, -velocity.z) * 0.06f;
            for (int drop = 0; drop < 2; drop++)
            {
                Vector2 offset = Random.insideUnitCircle * 0.1f;
                writer.AddSplat(hit.point + behind * (drop + 1) + new Vector3(offset.x, 0f, offset.y), hit.normal, fall,
                    Random.Range(0.01f, 0.02f), 0.4f, Next(), now, 0f);
            }
        }
        _stampList = bleeders.Pointer;
        _stampVersion = bleeders._version;
        _nextStamp = next;
        return false;
    }

    #endregion

    private static bool GroundHit(Vector3 origin, float distance, int mask, out RaycastHit hit) =>
        Physics.Raycast(origin, Vector3.down, out hit, distance, mask, QueryTriggerInteraction.Ignore);

    private static uint Next()
    {
        _seed ^= _seed << 13;
        _seed ^= _seed >> 17;
        _seed ^= _seed << 5;
        return _seed;
    }
}
