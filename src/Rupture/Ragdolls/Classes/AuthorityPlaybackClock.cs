using System;

namespace Rupture.Ragdolls.Classes;

/// <summary>
/// Playout clock for one corpse's authority pose stream on a remote client. It measures how late snapshots arrive
/// relative to the authority timeline over the last second and plays the stream back far enough behind it that the
/// next frame is normally already buffered. Drift is absorbed by a bounded rate change; only a large error jumps.
/// </summary>
/// <remarks>
/// Pure arithmetic on caller-supplied local times (seconds); no Unity state. The coordinator owns whether playback is
/// active and which frames are buffered; this type owns only the timing estimate and the playback time.
/// </remarks>
internal sealed class AuthorityPlaybackClock
{
	internal const float MinimumDelaySeconds = 0.05f;
	internal const float MaximumDelaySeconds = 0.25f;
	internal const float ResyncSeconds = 0.3f;
	internal const float MaximumSlew = 0.15f;
	/// <summary>Speed-up while a late-started stream catches up, instead of jumping ahead.</summary>
	internal const float CatchUpSlew = 0.3f;
	/// <summary>Furthest a catch-up start may trail the target; older frames are skipped.</summary>
	internal const float MaximumCatchUpSeconds = 2f;
	private const float SafetySeconds = 0.01f;
	private const float WindowSeconds = 1f;
	private const float SteeringSeconds = 0.5f;
	private const float MaximumStepSeconds = 0.5f;
	private const float MinimumSpacingSeconds = 1f / 60f;
	private const int Capacity = 64;

	private readonly float[] _arrivals = new float[Capacity];
	private readonly float[] _offsets = new float[Capacity];
	private readonly float[] _spacings = new float[Capacity];
	private int _count;
	private int _next;
	private float _lastArrival;
	private float _lastAuthorityTime;
	private float _updatedAt;

	/// <summary>True once at least one arrival has been observed.</summary>
	internal bool HasEstimate => _count != 0;

	/// <summary>Smallest observed <c>arrival - authorityTime</c> in the window: the transit of the least delayed frame.</summary>
	internal float BaseOffset { get; private set; }

	/// <summary>Spread of arrival offsets in the window above <see cref="BaseOffset"/>.</summary>
	internal float JitterSeconds { get; private set; }

	/// <summary>How far behind the least delayed arrival playback aims to run.</summary>
	internal float DelaySeconds { get; private set; } = MinimumDelaySeconds;

	/// <summary>Current position on the authority timeline.</summary>
	internal float PlaybackTime { get; private set; }

	/// <summary>Local seconds covered by the last <see cref="Advance"/>.</summary>
	internal float LastStepSeconds { get; private set; }

	/// <summary>True while a catch-up start still trails the target by more than <see cref="ResyncSeconds"/>.</summary>
	internal bool CatchingUp { get; private set; }

	/// <summary>How far the last <see cref="Start"/> placed playback behind the target.</summary>
	internal float StartLagSeconds { get; private set; }

	/// <summary>Authority time playback should show at local time <paramref name="now"/>.</summary>
	internal float TargetTime(float now) => now - BaseOffset - DelaySeconds;

	/// <summary>
	/// Records one accepted frame. The delay has to cover the largest frame spacing (a lost or skipped publication
	/// leaves a longer gap that interpolation must span) plus the arrival jitter, both measured over the last second.
	/// </summary>
	internal void Observe(float arrival, float authorityTime, float simulationDeltaTime)
	{
		if (!IsFinite(arrival) || !IsFinite(authorityTime))
		{
			return;
		}
		// After a pause (a settled corpse woken again) the previous sample says nothing about this frame's spacing.
		float spacing = _count != 0 && arrival - _lastArrival <= WindowSeconds && authorityTime > _lastAuthorityTime
			? authorityTime - _lastAuthorityTime
			: simulationDeltaTime;
		spacing = IsFinite(spacing) ? Clamp(spacing, MinimumSpacingSeconds, MaximumDelaySeconds) : MinimumSpacingSeconds;

		_arrivals[_next] = arrival;
		_offsets[_next] = arrival - authorityTime;
		_spacings[_next] = spacing;
		_next = (_next + 1) % Capacity;
		if (_count < Capacity)
		{
			_count++;
		}
		_lastArrival = arrival;
		_lastAuthorityTime = authorityTime;
		Recompute(arrival);
	}

	/// <summary>True when playback may take over: the target has reached the oldest buffered frame, so starting does not hold it.</summary>
	internal bool CanStart(float now, float oldestFrameTime) => !HasEstimate || TargetTime(now) >= oldestFrameTime;

	/// <summary>
	/// Places playback at the target, bounded to the buffered frames. With <paramref name="catchUp"/> playback starts at
	/// the oldest buffered frame instead (at most <see cref="MaximumCatchUpSeconds"/> behind) and closes the gap at up to
	/// <see cref="CatchUpSlew"/> faster than real time, so a stream that began before this client could play it is shown
	/// from its start rather than joined mid-motion.
	/// </summary>
	internal void Start(float now, float oldestFrameTime, float latestPlayableTime, bool catchUp)
	{
		float target = HasEstimate ? TargetTime(now) : oldestFrameTime;
		float start = catchUp ? Math.Max(oldestFrameTime, target - MaximumCatchUpSeconds) : target;
		PlaybackTime = Clamp(start, oldestFrameTime, Math.Max(oldestFrameTime, latestPlayableTime));
		StartLagSeconds = Math.Max(0f, target - PlaybackTime);
		CatchingUp = catchUp && StartLagSeconds > ResyncSeconds;
		_updatedAt = now;
		LastStepSeconds = 0f;
	}

	/// <summary>
	/// Advances playback by the elapsed local time, steered toward the target by at most <see cref="MaximumSlew"/>
	/// (<see cref="CatchUpSlew"/> while catching up), and never past <paramref name="latestPlayableTime"/>. Playback
	/// never jumps backward: frames before it are gone.
	/// </summary>
	/// <returns>True when playback trailed the target by more than <see cref="ResyncSeconds"/> and jumped to it.</returns>
	internal bool Advance(float now, float latestPlayableTime)
	{
		float step = Clamp(now - _updatedAt, 0f, MaximumStepSeconds);
		_updatedAt = now;
		LastStepSeconds = step;
		float target = HasEstimate ? Math.Min(TargetTime(now), latestPlayableTime) : PlaybackTime + step;
		float error = target - (PlaybackTime + step);
		if (CatchingUp && error <= ResyncSeconds)
		{
			CatchingUp = false;
		}
		if (!CatchingUp && error > ResyncSeconds)
		{
			PlaybackTime = target;
			return true;
		}
		float maximumSpeedUp = CatchingUp ? CatchUpSlew : MaximumSlew;
		PlaybackTime = Math.Min(PlaybackTime + step * (1f + Clamp(error / SteeringSeconds, -MaximumSlew, maximumSpeedUp)),
			Math.Max(PlaybackTime, latestPlayableTime));
		return false;
	}

	private void Recompute(float newestArrival)
	{
		float minimumOffset = float.MaxValue;
		float maximumOffset = float.MinValue;
		float maximumSpacing = 0f;
		for (int index = 0; index < _count; index++)
		{
			if (newestArrival - _arrivals[index] > WindowSeconds)
			{
				continue;
			}
			minimumOffset = Math.Min(minimumOffset, _offsets[index]);
			maximumOffset = Math.Max(maximumOffset, _offsets[index]);
			maximumSpacing = Math.Max(maximumSpacing, _spacings[index]);
		}
		BaseOffset = minimumOffset;
		JitterSeconds = maximumOffset - minimumOffset;
		DelaySeconds = Clamp(maximumSpacing + JitterSeconds + SafetySeconds, MinimumDelaySeconds, MaximumDelaySeconds);
	}

	private static float Clamp(float value, float minimum, float maximum) => value < minimum ? minimum : value > maximum ? maximum : value;

	private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
}
