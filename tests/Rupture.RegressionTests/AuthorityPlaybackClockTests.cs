using System;
using System.Collections.Generic;
using Rupture.Ragdolls.Classes;

// AuthorityPlaybackClock.cs is compiled into this assembly so synthetic arrival traces can drive it directly.
internal static class AuthorityPlaybackClockTests
{
	private const float SnapshotInterval = 1f / 30f;
	private const float LocalFrame = 1f / 144f;
	private const float ExtrapolationLimit = 0.05f;

	private struct Frame
	{
		internal float AuthorityTime;
		internal float Arrival;
	}

	/// <summary>Result of replaying one arrival trace through a running clock at 144 Hz.</summary>
	private sealed class Replay
	{
		internal float MaximumStarvationAfterWarmup;
		internal float MaximumStarvationInSecondStall;
		internal int Resyncs;
		internal bool MovedBackward;
		internal float SlowestRate = float.MaxValue;
		internal float MaximumDelay;
	}

	private static void Check(bool value, string message)
	{
		if (!value) throw new InvalidOperationException("FAIL: " + message);
		Console.WriteLine("PASS: " + message);
	}

	internal static void Run()
	{
		TakeoverWaitsForBufferedState();
		JitteredStreamNeverStarves();
		RepeatedHeadlessStallIsCoveredAfterTheFirst();
		LatencyDropJumpsForwardOnce();
		LatencyRiseSlowsWithoutJumpingBack();
	}

	private static void TakeoverWaitsForBufferedState()
	{
		var clock = new AuthorityPlaybackClock();
		clock.Observe(arrival: 5f, authorityTime: 10f, simulationDeltaTime: SnapshotInterval);
		Check(!clock.CanStart(5f, 10f), "playback does not take over while its target is before the only buffered frame");
		Check(clock.CanStart(5f + clock.DelaySeconds, 10f), "playback takes over once the target reaches the buffered frame");
	}

	private static void JitteredStreamNeverStarves()
	{
		var random = new Random(17);
		var frames = new List<Frame>();
		for (int index = 0; index < 180; index++)
		{
			float authorityTime = 100f + index * SnapshotInterval;
			frames.Add(new Frame { AuthorityTime = authorityTime, Arrival = authorityTime - 90f + 0.08f + (float)random.NextDouble() * 0.03f });
		}
		Replay replay = Play(frames, warmupSeconds: 1.5f);
		Check(replay.MaximumStarvationAfterWarmup <= 0f, "30 Hz stream with 30 ms jitter never outruns the newest arrived frame after warm-up");
		Check(replay.Resyncs == 0, "jittered stream needs no clock jump");
		Check(replay.MaximumDelay > 0.06f && replay.MaximumDelay < 0.1f, "delay covers spacing plus jitter without overshooting: " + replay.MaximumDelay);
	}

	private static void RepeatedHeadlessStallIsCoveredAfterTheFirst()
	{
		// A slow headless frame becomes one 150 ms step: the next frame is 150 ms later on both timelines.
		var frames = new List<Frame>();
		float authorityTime = 100f;
		for (int index = 0; index < 120; index++)
		{
			bool stall = index == 60 || index == 80;
			authorityTime += stall ? 0.15f : SnapshotInterval;
			frames.Add(new Frame { AuthorityTime = authorityTime, Arrival = authorityTime - 90f + 0.05f });
		}
		Replay replay = Play(frames, warmupSeconds: 0.5f, secondStallStart: frames[79].AuthorityTime, secondStallEnd: frames[80].AuthorityTime);
		Check(replay.MaximumStarvationAfterWarmup > 0f && replay.MaximumStarvationAfterWarmup <= ExtrapolationLimit + 0.001f,
			"first headless stall is bridged within the extrapolation limit");
		Check(replay.MaximumStarvationInSecondStall <= 0f, "a second stall within the window is already covered by the grown delay");
		Check(replay.Resyncs == 0, "headless stalls need no clock jump");
	}

	private static void LatencyDropJumpsForwardOnce()
	{
		var frames = new List<Frame>();
		for (int index = 0; index < 150; index++)
		{
			float authorityTime = 100f + index * SnapshotInterval;
			// In-order delivery: frames sent after the drop cannot overtake the ones still in flight.
			float arrival = authorityTime - 90f + (index < 60 ? 0.85f : 0.05f);
			if (frames.Count != 0) arrival = Math.Max(arrival, frames[frames.Count - 1].Arrival);
			frames.Add(new Frame { AuthorityTime = authorityTime, Arrival = arrival });
		}
		Replay replay = Play(frames, warmupSeconds: 0.5f);
		Check(replay.Resyncs == 1, "a 0.8 s latency drop jumps playback forward exactly once: " + replay.Resyncs);
	}

	private static void LatencyRiseSlowsWithoutJumpingBack()
	{
		var frames = new List<Frame>();
		for (int index = 0; index < 150; index++)
		{
			float authorityTime = 100f + index * SnapshotInterval;
			frames.Add(new Frame { AuthorityTime = authorityTime, Arrival = authorityTime - 90f + (index < 60 ? 0.05f : 0.45f) });
		}
		Replay replay = Play(frames, warmupSeconds: 0.5f);
		Check(!replay.MovedBackward && replay.Resyncs == 0, "a latency rise never moves playback backward");
		Check(replay.SlowestRate >= 1f - AuthorityPlaybackClock.MaximumSlew - 0.001f, "a latency rise slows playback by at most the slew limit");
	}

	/// <summary>
	/// Delivers <paramref name="frames"/> at their arrival times, starts playback as the coordinator does and advances it every
	/// local frame, recording how far playback ran past the newest arrived frame.
	/// </summary>
	private static Replay Play(List<Frame> frames, float warmupSeconds, float secondStallStart = float.NaN, float secondStallEnd = float.NaN)
	{
		var clock = new AuthorityPlaybackClock();
		var replay = new Replay();
		int delivered = 0;
		bool running = false;
		float startedAt = 0f;
		float end = frames[frames.Count - 1].Arrival;
		for (float now = frames[0].Arrival; now <= end; now += LocalFrame)
		{
			while (delivered < frames.Count && frames[delivered].Arrival <= now)
			{
				clock.Observe(frames[delivered].Arrival, frames[delivered].AuthorityTime, SnapshotInterval);
				delivered++;
			}
			if (delivered == 0) continue;
			float newest = frames[delivered - 1].AuthorityTime;
			float latestPlayable = newest + ExtrapolationLimit;
			if (!running)
			{
				if (!clock.CanStart(now, frames[0].AuthorityTime)) continue;
				clock.Start(now, frames[0].AuthorityTime, latestPlayable);
				running = true;
				startedAt = now;
				continue;
			}
			float before = clock.PlaybackTime;
			if (clock.Advance(now, latestPlayable)) replay.Resyncs++;
			float moved = clock.PlaybackTime - before;
			if (moved < -0.0001f) replay.MovedBackward = true;
			if (clock.PlaybackTime < latestPlayable - 0.0001f && clock.LastStepSeconds > 0f)
			{
				replay.SlowestRate = Math.Min(replay.SlowestRate, moved / clock.LastStepSeconds);
			}
			replay.MaximumDelay = Math.Max(replay.MaximumDelay, clock.DelaySeconds);
			if (now - startedAt < warmupSeconds) continue;
			float starvation = clock.PlaybackTime - newest;
			replay.MaximumStarvationAfterWarmup = Math.Max(replay.MaximumStarvationAfterWarmup, starvation);
			if (clock.PlaybackTime > secondStallStart && clock.PlaybackTime <= secondStallEnd + ExtrapolationLimit)
			{
				replay.MaximumStarvationInSecondStall = Math.Max(replay.MaximumStarvationInSecondStall, starvation);
			}
		}
		return replay;
	}
}
