using System;
using UnityEngine;

namespace Rupture.Dismemberment.Classes.BloodStreams
{
/// <summary>
/// Turns landed blood into <see cref="BloodSplat"/> records. Drops and drips become
/// splats, exit sprays become spatter, and blood that keeps landing on the same patch of
/// floor turns into a pool that absorbs later drops and grows instead of piling up
/// records. Footprints and drag smears are written directly; pools stay known after they
/// stop absorbing, so callers can ask whether a foot stepped into wet blood.
/// Pure CPU bookkeeping on bounded arrays: no allocation after construction.
/// </summary>
internal sealed class BloodStainWriter
{
    private const int MaximumPools = 64;
    private const int MaximumFeedCells = 64;
    /// <summary>Pools form only on surfaces flatter than about 45 degrees.</summary>
    private const float UpFacing = 0.7f;
    private const float SamePlaneNormal = 0.9f;
    private const float PlaneTolerance = 0.06f;
    private const float FeedCellRadius = 0.25f;
    /// <summary>Pool feed collected in one cell before it becomes a pool (a few seconds of a stump flow).</summary>
    private const float PoolThreshold = 1f;
    private const float FeedForgetSeconds = 20f;
    /// <summary>A pool keeps absorbing blood until it has not been fed for this long.</summary>
    private const float PoolOpenSeconds = 30f;
    private const float PoolCatchMargin = 0.08f;
    private const float PoolRadiusPerSqrtVolume = 0.16f;
    private const float MinimumPoolRadius = 0.1f;
    private const float MaximumPoolRadius = 1.1f;
    private const float MaximumStretch = 4f;
    /// <summary>
    /// Large stains (sprays and big splats) are the costly ones to draw: their boxes cover much of the
    /// screen and every covered pixel evaluates each of them. At most this many may stack on one patch;
    /// beyond that a new one takes over the slot of the oldest one there, so repeated hits on one spot
    /// (a magazine or explosive rounds into a corpse) keep fresh blood at a bounded cost.
    /// </summary>
    private const int MaximumStackedLarge = 4;
    private const int MaximumLargeStains = 256;
    /// <summary>Splats at least this large (metres, along their travel) count as large stains.</summary>
    private const float LargeSplatReach = 0.08f;
    private const float LargeSamePlaneNormal = 0.8f;
    private const float LargePlaneTolerance = 0.25f;

    private struct Pool
    {
        internal bool Active;
        internal int Slot;
        internal long Serial;
        internal Vector3 Center, Normal;
        internal float Volume, LastFed;
    }

    private struct LargeStain
    {
        internal int Slot;
        internal long Serial;
        internal Vector3 Center, Normal;
        internal float Reach;
        internal float SpawnTime;
    }

    private struct FeedCell
    {
        internal bool Active;
        internal Vector3 Center, Normal;
        internal float Volume, LastAt;
        internal uint Seed;
    }

    private readonly BloodSplatRenderer _renderer;
    private readonly Pool[] _pools = new Pool[MaximumPools];
    private readonly FeedCell[] _cells = new FeedCell[MaximumFeedCells];
    private readonly LargeStain[] _large = new LargeStain[MaximumLargeStains];
    private int _largeWrite;

    internal BloodStainWriter(BloodSplatRenderer renderer)
    {
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
    }

    internal BloodSplatRenderer Renderer => _renderer;

    /// <summary>
    /// The rain clock now (<see cref="BloodSplatRenderer.RainTimeId"/>); the owner sets it every frame.
    /// New stains record it, so only rain that falls after a stain landed washes it.
    /// </summary>
    internal float RainTime { get; set; }

    /// <summary>
    /// A drop or drip that landed at <paramref name="point"/>. With a positive
    /// <paramref name="poolFeed"/> on a floor-like surface, a drop inside an open pool is
    /// absorbed by it (no new record), and repeated feed on one spot starts a pool.
    /// </summary>
    /// <param name="velocity">Velocity at impact; sets the travel direction and elongation.</param>
    /// <param name="poolFeed">Blood this drop adds toward a pool; 1 is the pool threshold.</param>
    internal void AddSplat(Vector3 point, Vector3 normal, Vector3 velocity, float radius, float volume, uint seed, float now,
        float poolFeed)
    {
        normal = SafeNormal(normal);
        bool feeds = poolFeed > 0f && normal.y >= UpFacing;
        if (feeds && FeedPool(point, normal, poolFeed, now)) return;
        var splat = new BloodSplat
        {
            Position = point, Normal = normal, Flow = velocity, Radius = radius, Volume = Mathf.Clamp01(volume),
            Stretch = Stretch(velocity, normal), SpawnTime = now, Seed = seed, Kind = BloodSplat.KindSplat, RainAtSpawn = RainTime
        };
        float reach = radius * splat.Stretch;
        if (reach >= LargeSplatReach) AddLarge(splat, reach);
        else _renderer.Add(splat);
        if (feeds) Accumulate(point, normal, poolFeed, seed, now);
    }

    /// <summary>
    /// Blood seeping out under a body: feeds an open pool at <paramref name="point"/> or collects
    /// toward a new one there, without a drop of its own. Ignored on surfaces too steep to pool.
    /// </summary>
    internal void Seep(Vector3 point, Vector3 normal, float amount, uint seed, float now)
    {
        normal = SafeNormal(normal);
        if (!(amount > 0f) || normal.y < UpFacing || FeedPool(point, normal, amount, now)) return;
        Accumulate(point, normal, amount, seed, now);
    }

    /// <summary>A high-velocity spray thrown along <paramref name="direction"/>; <paramref name="extent"/> is its size.</summary>
    internal void AddSpatter(Vector3 point, Vector3 normal, Vector3 direction, float extent, float volume, uint seed, float now)
    {
        normal = SafeNormal(normal);
        var splat = new BloodSplat
        {
            Position = point, Normal = normal, Flow = direction, Radius = extent, Volume = Mathf.Clamp01(volume),
            Stretch = Stretch(direction, normal), SpawnTime = now, Seed = seed, Kind = BloodSplat.KindSpatter, RainAtSpawn = RainTime
        };
        AddLarge(splat, extent * (1.15f * splat.Stretch + 0.15f));
    }

    /// <summary>Number of times a large stain took over an older one on a saturated patch.</summary>
    internal long LargeReplacements { get; private set; }

    /// <summary>
    /// Adds a large stain, or replaces the oldest large stain on the same patch once
    /// <see cref="MaximumStackedLarge"/> of them overlap its centre.
    /// </summary>
    private void AddLarge(in BloodSplat splat, float reach)
    {
        int stacked = 0, oldest = -1;
        float oldestAt = float.MaxValue;
        long total = _renderer.TotalAdded;
        for (int index = 0; index < _large.Length; index++)
        {
            ref LargeStain stain = ref _large[index];
            if (stain.Serial <= 0 || total - stain.Serial >= _renderer.Capacity) continue;
            if (Vector3.Dot(stain.Normal, splat.Normal) < LargeSamePlaneNormal) continue;
            Vector3 offset = splat.Position - stain.Center;
            float height = Vector3.Dot(offset, stain.Normal);
            if (Mathf.Abs(height) > LargePlaneTolerance) continue;
            float overlap = 0.5f * (reach + stain.Reach);
            if ((offset - stain.Normal * height).sqrMagnitude > overlap * overlap) continue;
            stacked++;
            if (stain.SpawnTime < oldestAt)
            {
                oldestAt = stain.SpawnTime;
                oldest = index;
            }
        }
        if (stacked >= MaximumStackedLarge)
        {
            ref LargeStain replaced = ref _large[oldest];
            _renderer.Set(replaced.Slot, splat);
            replaced.Center = splat.Position;
            replaced.Normal = splat.Normal;
            replaced.Reach = reach;
            replaced.SpawnTime = splat.SpawnTime;
            LargeReplacements++;
            return;
        }
        int slot = _renderer.Add(splat);
        _large[_largeWrite] = new LargeStain
        {
            Slot = slot, Serial = _renderer.TotalAdded, Center = splat.Position, Normal = splat.Normal, Reach = reach,
            SpawnTime = splat.SpawnTime
        };
        _largeWrite = (_largeWrite + 1) % _large.Length;
    }

    /// <summary>
    /// One shoe print. <paramref name="blood"/> (0..1) is how much blood the sole still carries:
    /// a full print near 1, only the tread lugs and pressure points as it runs out.
    /// </summary>
    /// <param name="walk">The direction the foot points (the body's facing, not its movement).</param>
    /// <param name="footLength">Sole length in metres.</param>
    /// <param name="left">Mirrors the print for a left foot.</param>
    /// <param name="slip">0..1 toe-off smear for running steps.</param>
    internal void AddFootprint(Vector3 point, Vector3 normal, Vector3 walk, float footLength, bool left, float blood, float slip, uint seed,
        float now)
    {
        _renderer.Add(new BloodSplat
        {
            Position = point, Normal = SafeNormal(normal), Flow = walk, Radius = footLength * 0.5f, Volume = Mathf.Clamp01(blood),
            Stretch = 1f + Mathf.Clamp01(slip), SpawnTime = now, Seed = seed, Kind = BloodSplat.KindFootprint,
            Side = left ? -1f : 1f, RainAtSpawn = RainTime
        });
    }

    /// <summary>
    /// A drag smear from <paramref name="from"/> to <paramref name="to"/>, <paramref name="width"/> wide.
    /// Pass the handle of the previous segment of the same drag as <paramref name="joinTo"/> (when
    /// it ended at <paramref name="from"/>): both ends are then cut along the bend's bisector, so the
    /// segments meet without a gap or an overlap.
    /// </summary>
    /// <returns>This segment's handle for the next <paramref name="joinTo"/>; 0 if nothing was written.</returns>
    internal long AddSmear(Vector3 from, Vector3 to, Vector3 normal, float width, float blood, uint seed, float now, long joinTo = 0)
    {
        Vector3 stroke = to - from;
        float length = stroke.magnitude;
        if (length < 0.01f) return 0;
        normal = SafeNormal(normal);
        Vector3 direction = stroke / length;
        float tailCut = BloodSplat.FreeEnd;
        if (joinTo > 0 && joinTo <= _renderer.TotalAdded && _renderer.TotalAdded - joinTo < _renderer.Capacity)
        {
            int previousSlot = (int)((joinTo - 1) % _renderer.Capacity);
            BloodSplat previous = _renderer.Get(previousSlot);
            if (previous.Kind == BloodSplat.KindSmear && (previous.Position - from).sqrMagnitude < 1e-4f)
            {
                Vector3 bisector = previous.Flow + direction;
                previous.HeadCut = CutAngle(bisector, previous.Flow, previous.Normal);
                _renderer.Set(previousSlot, previous);
                tailCut = CutAngle(bisector, direction, normal);
            }
        }
        _renderer.Add(new BloodSplat
        {
            Position = to, Normal = normal, Flow = direction, Radius = width * 0.5f, Volume = Mathf.Clamp01(blood),
            Length = length, Side = tailCut, HeadCut = BloodSplat.FreeEnd, Stretch = 1f, SpawnTime = now, Seed = seed, Kind = BloodSplat.KindSmear, RainAtSpawn = RainTime
        });
        return _renderer.TotalAdded;
    }

    /// <summary>
    /// Angle of <paramref name="cut"/> (the joint's forward normal) against the segment direction, in
    /// the shader's decal frame (x along the projected direction, z = x × normal), capped at ±0.6 rad.
    /// </summary>
    private static float CutAngle(Vector3 cut, Vector3 direction, Vector3 normal)
    {
        Vector3 x = Vector3.ProjectOnPlane(direction, normal);
        if (x.sqrMagnitude < 1e-8f) return 0f;
        x.Normalize();
        Vector3 z = Vector3.Cross(x, normal);
        return Mathf.Clamp(Mathf.Atan2(Vector3.Dot(cut, z), Vector3.Dot(cut, x)), -0.6f, 0.6f);
    }

    /// <summary>
    /// Whether <paramref name="point"/> lies in a pool that is still wet enough to pick up:
    /// fed or started within <paramref name="wetSeconds"/>.
    /// </summary>
    internal bool InWetPool(Vector3 point, float now, float wetSeconds)
    {
        for (int index = 0; index < _pools.Length; index++)
        {
            Pool pool = _pools[index];
            if (!pool.Active || now - pool.LastFed > wetSeconds || _renderer.TotalAdded - pool.Serial >= _renderer.Capacity) continue;
            Vector3 offset = point - pool.Center;
            float height = Vector3.Dot(offset, pool.Normal);
            if (Mathf.Abs(height) > 0.15f) continue;
            float radius = _renderer.Get(pool.Slot).Radius;
            if ((offset - pool.Normal * height).sqrMagnitude <= radius * radius) return true;
        }
        return false;
    }

    internal void Clear()
    {
        Array.Clear(_pools, 0, _pools.Length);
        Array.Clear(_cells, 0, _cells.Length);
        Array.Clear(_large, 0, _large.Length);
        _largeWrite = 0;
        LargeReplacements = 0;
        _renderer.Clear();
    }

    /// <summary>Elongation 1 / sin(impact angle), capped; 1 for slow or perpendicular blood.</summary>
    internal static float Stretch(Vector3 velocity, Vector3 normal)
    {
        float speed = velocity.magnitude;
        if (speed < 0.3f) return 1f;
        float incidence = Mathf.Abs(Vector3.Dot(velocity / speed, normal));
        return Mathf.Min(MaximumStretch, 1f / Mathf.Max(incidence, 1f / MaximumStretch));
    }

    /// <summary>Final pool radius for an accumulated volume: area grows linearly with blood.</summary>
    internal static float PoolRadius(float volume) =>
        Mathf.Clamp(PoolRadiusPerSqrtVolume * Mathf.Sqrt(Mathf.Max(volume, 0f)), MinimumPoolRadius, MaximumPoolRadius);

    private static float PoolGrowth(float radius) => 2f + 4f * radius;

    private bool FeedPool(Vector3 point, Vector3 normal, float amount, float now)
    {
        for (int index = 0; index < _pools.Length; index++)
        {
            ref Pool pool = ref _pools[index];
            if (!pool.Active) continue;
            if (_renderer.TotalAdded - pool.Serial >= _renderer.Capacity)
            {
                pool.Active = false;
                continue;
            }
            // A pool not fed for a while stops absorbing but stays known, so feet can still step in it.
            if (now - pool.LastFed > PoolOpenSeconds) continue;
            if (!SamePatch(point, normal, pool.Center, pool.Normal, out float distance)) continue;
            BloodSplat record = _renderer.Get(pool.Slot);
            if (distance > record.Radius + PoolCatchMargin) continue;
            pool.Volume += amount;
            pool.LastFed = now;
            float target = PoolRadius(pool.Volume);
            if (target > record.Radius + 0.002f)
            {
                // Keep the visible edge continuous: restart growth toward the larger radius
                // from the radius the pool has reached now.
                float current = record.Radius * (1f - Mathf.Exp(-Mathf.Max(now - record.SpawnTime, 0f) / Mathf.Max(record.Growth, 0.05f)));
                float growth = PoolGrowth(target);
                float reached = Mathf.Min(current / target, 0.99f);
                record.SpawnTime = now + growth * Mathf.Log(1f - reached);
                record.Radius = target;
                record.Growth = growth;
                _renderer.Set(pool.Slot, record);
            }
            return true;
        }
        return false;
    }

    private void Accumulate(Vector3 point, Vector3 normal, float amount, uint seed, float now)
    {
        int free = -1, oldest = -1;
        float oldestAt = float.MaxValue;
        for (int index = 0; index < _cells.Length; index++)
        {
            ref FeedCell cell = ref _cells[index];
            if (cell.Active && now - cell.LastAt > FeedForgetSeconds) cell.Active = false;
            if (!cell.Active)
            {
                if (free < 0) free = index;
                continue;
            }
            if (cell.LastAt < oldestAt)
            {
                oldestAt = cell.LastAt;
                oldest = index;
            }
            if (!SamePatch(point, normal, cell.Center, cell.Normal, out float distance) || distance > FeedCellRadius) continue;
            float total = cell.Volume + amount;
            cell.Center += (point - cell.Center) * (amount / total);
            cell.Volume = total;
            cell.LastAt = now;
            if (total >= PoolThreshold)
            {
                StartPool(cell.Center, cell.Normal, total, cell.Seed, now);
                cell.Active = false;
            }
            return;
        }
        int slot = free >= 0 ? free : oldest;
        _cells[slot] = new FeedCell { Active = true, Center = point, Normal = normal, Volume = amount, LastAt = now, Seed = seed };
        if (amount >= PoolThreshold)
        {
            StartPool(point, normal, amount, seed, now);
            _cells[slot].Active = false;
        }
    }

    private void StartPool(Vector3 center, Vector3 normal, float volume, uint seed, float now)
    {
        float radius = PoolRadius(volume);
        int recordSlot = _renderer.Add(new BloodSplat
        {
            Position = center, Normal = normal, Radius = radius, Volume = 1f, Stretch = 1f,
            Growth = PoolGrowth(radius), SpawnTime = now, Seed = seed ^ 0x5F0D2A61u, Kind = BloodSplat.KindPool,
            RainAtSpawn = RainTime
        });
        int poolSlot = 0;
        float stalest = float.MaxValue;
        for (int index = 0; index < _pools.Length; index++)
        {
            if (!_pools[index].Active)
            {
                poolSlot = index;
                break;
            }
            if (_pools[index].LastFed < stalest)
            {
                stalest = _pools[index].LastFed;
                poolSlot = index;
            }
        }
        _pools[poolSlot] = new Pool
        {
            Active = true, Slot = recordSlot, Serial = _renderer.TotalAdded, Center = center, Normal = normal,
            Volume = volume, LastFed = now
        };
    }

    private static bool SamePatch(Vector3 point, Vector3 normal, Vector3 center, Vector3 centerNormal, out float distance)
    {
        Vector3 offset = point - center;
        float height = Vector3.Dot(offset, centerNormal);
        distance = (offset - centerNormal * height).magnitude;
        return Vector3.Dot(normal, centerNormal) >= SamePlaneNormal && Mathf.Abs(height) <= PlaneTolerance;
    }

    private static Vector3 SafeNormal(Vector3 normal) => normal.sqrMagnitude > 1e-6f ? normal.normalized : Vector3.up;
}
}
