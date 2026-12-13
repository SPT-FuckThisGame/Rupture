using System;
using UnityEngine;

namespace Rupture.Dismemberment.Classes.BloodStreams
{
/// <summary>
/// Turns landed blood into <see cref="BloodSplat"/> records. Drops and drips become
/// splats, exit sprays become spatter, and blood that keeps landing on the same patch of
/// floor turns into a pool that absorbs later drops and grows instead of piling up
/// records. Pure CPU bookkeeping on bounded arrays: no allocation after construction.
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

    private struct Pool
    {
        internal bool Active;
        internal int Slot;
        internal long Serial;
        internal Vector3 Center, Normal;
        internal float Volume, LastFed;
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

    internal BloodStainWriter(BloodSplatRenderer renderer)
    {
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
    }

    internal BloodSplatRenderer Renderer => _renderer;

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
        _renderer.Add(new BloodSplat
        {
            Position = point, Normal = normal, Flow = velocity, Radius = radius, Volume = Mathf.Clamp01(volume),
            Stretch = Stretch(velocity, normal), SpawnTime = now, Seed = seed, Kind = BloodSplat.KindSplat
        });
        if (feeds) Accumulate(point, normal, poolFeed, seed, now);
    }

    /// <summary>A high-velocity spray thrown along <paramref name="direction"/>; <paramref name="extent"/> is its size.</summary>
    internal void AddSpatter(Vector3 point, Vector3 normal, Vector3 direction, float extent, float volume, uint seed, float now)
    {
        normal = SafeNormal(normal);
        _renderer.Add(new BloodSplat
        {
            Position = point, Normal = normal, Flow = direction, Radius = extent, Volume = Mathf.Clamp01(volume),
            Stretch = Stretch(direction, normal), SpawnTime = now, Seed = seed, Kind = BloodSplat.KindSpatter
        });
    }

    internal void Clear()
    {
        Array.Clear(_pools, 0, _pools.Length);
        Array.Clear(_cells, 0, _cells.Length);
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
            if (_renderer.TotalAdded - pool.Serial >= _renderer.Capacity || now - pool.LastFed > PoolOpenSeconds)
            {
                pool.Active = false;
                continue;
            }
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
            Growth = PoolGrowth(radius), SpawnTime = now, Seed = seed ^ 0x5F0D2A61u, Kind = BloodSplat.KindPool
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
