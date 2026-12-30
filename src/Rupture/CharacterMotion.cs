using System.Collections.Generic;
using System.Runtime.InteropServices;
using Comfort.Common;
using EFT;
using UnityEngine;
using Position = System.Numerics.Vector3;

namespace Rupture;

/// <summary>
/// The velocity characters really move at, measured from their positions. <see cref="Player.Velocity"/> cannot be used for
/// that: it is the last displacement of EFT's character controller, and for a bot that the controller keeps pushing out of
/// some collider it reports 10 to 23 m/s for seconds while the bot walks or stands. A bot whose controller is not moving
/// keeps the last value forever. Corpses that start at such a speed fly several metres.
/// </summary>
internal static class CharacterMotion
{
    /// <summary>Velocities are averaged over one to two intervals.</summary>
    private const float SampleIntervalSeconds = 0.1f;
    /// <summary>Shorter measurements would turn a single small correction into a high speed again.</summary>
    private const float MinimumSpanSeconds = 0.05f;

    internal struct Track
    {
        internal Position Older, Newer;
        internal float OlderAt, NewerAt;

        internal void Add(Position position, float now)
        {
            bool first = NewerAt == 0f;
            Older = first ? position : Newer;
            OlderAt = first ? now : NewerAt;
            Newer = position;
            NewerAt = now;
        }

        internal readonly Position VelocityTo(Position position, float now)
        {
            float span = now - OlderAt;
            // Without a recent sample nothing is known about the character.
            if (span < MinimumSpanSeconds || now - NewerAt > 2f * SampleIntervalSeconds + MinimumSpanSeconds) return default;
            return (position - Older) / span;
        }
    }

    private static readonly Dictionary<int, Track> Tracks = new Dictionary<int, Track>();
    private static float _nextSampleAt;

    internal static void Update()
    {
        float now = Time.time;
        if (now < _nextSampleAt) return;
        _nextSampleAt = now + SampleIntervalSeconds;
        var players = Singleton<GameWorld>.Instance.AllAlivePlayersList;
        for (int i = 0; i < players.Count; i++)
        {
            Player player = players[i];
            if (player != null) CollectionsMarshal.GetValueRefOrAddDefault(Tracks, player.Id, out _).Add(PositionOf(player), now);
        }
    }

    /// <summary>Velocity over the last 0.1 to 0.2 s, also in the frame in which the character died; zero when it has only just appeared.</summary>
    internal static Vector3 Velocity(Player player)
    {
        if (!Tracks.TryGetValue(player.Id, out Track track)) return default;
        Position velocity = track.VelocityTo(PositionOf(player), Time.time);
        return new Vector3(velocity.X, velocity.Y, velocity.Z);
    }

    private static Position PositionOf(Player player)
    {
        Vector3 position = player.Position;
        return new Position(position.x, position.y, position.z);
    }

    internal static void Reset()
    {
        Tracks.Clear();
        _nextSampleAt = 0f;
    }
}
