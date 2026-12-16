using System;

namespace Rupture.Ragdolls.Classes;

/// <summary>
/// The fixed 60 Hz clock that every role (client, player host, headless) steps the external scene with, so a body at rest
/// on the authority is at rest on every peer. It also derives the presentation alpha that draws bodies between the last
/// two completed step batches.
/// </summary>
/// <remarks>
/// Timeline: a batch submitted in frame f completes in frame f + 1. The drawn time is the owed simulation time at the start
/// of the frame minus one step, which is exactly continuous with real time and always lies between the previous and the
/// latest completed batch end while no time is dropped or discarded.
/// </remarks>
internal sealed class SimulationStepPolicy
{
	internal const float StepSeconds = 1f / 60f;
	internal const int MaximumStepsPerFrame = 4;
	/// <summary>Absorbs float rounding in the accumulator so frames of exactly one step owe that step.</summary>
	private const float TimingEpsilon = 0.000001f;

	private float _accumulator;
	/// <summary>Owed simulation time not yet covered by the latest completed batch.</summary>
	private float _sinceLatestBatch;
	/// <summary>Drawn time relative to the latest completed batch end.</summary>
	private float _presentedOffset;
	/// <summary>Duration of the latest completed batch; zero while no batch history exists.</summary>
	private float _latestBatchSeconds;

	/// <summary>Simulation time dropped because a frame owed more than <see cref="MaximumStepsPerFrame"/> steps.</summary>
	internal double DroppedSeconds { get; private set; }

	/// <summary>Frames that dropped simulation time.</summary>
	internal long DroppedFrames { get; private set; }

	/// <summary>Adds one frame of time and returns the whole steps owed (0..<see cref="MaximumStepsPerFrame"/>); time beyond the cap is dropped.</summary>
	internal int Advance(float frameDeltaTime)
	{
		_presentedOffset = _sinceLatestBatch - StepSeconds;
		if (float.IsNaN(frameDeltaTime) || float.IsInfinity(frameDeltaTime) || frameDeltaTime <= 0f) return 0;
		_accumulator += frameDeltaTime;
		_sinceLatestBatch += frameDeltaTime;
		int steps = (int)((_accumulator + TimingEpsilon) / StepSeconds);
		_accumulator = Math.Max(0f, _accumulator - steps * StepSeconds);
		if (steps <= MaximumStepsPerFrame) return steps;
		float dropped = (steps - MaximumStepsPerFrame) * StepSeconds;
		_sinceLatestBatch -= dropped;
		DroppedSeconds += dropped;
		DroppedFrames++;
		return MaximumStepsPerFrame;
	}

	/// <summary>A submitted batch of <paramref name="batchSeconds"/> completed; it becomes the latest batch.</summary>
	internal void BatchCompleted(float batchSeconds)
	{
		_sinceLatestBatch -= batchSeconds;
		_presentedOffset -= batchSeconds;
		_latestBatchSeconds = batchSeconds;
	}

	/// <summary>Owed steps were not simulated (idle or unavailable scene); nothing moved, so there is no batch history to blend.</summary>
	internal void Discard(int steps)
	{
		float seconds = steps * StepSeconds;
		_sinceLatestBatch -= seconds;
		_presentedOffset -= seconds;
		_latestBatchSeconds = 0f;
	}

	/// <summary>
	/// 0 draws the pose of the previous completed batch, 1 the latest. 1 whenever no batch history exists, and always 1 on the
	/// headless: it renders nothing and EFT hit detection there reads the same bone transforms, so it presents the latest batch.
	/// </summary>
	internal float PresentationAlpha(bool headless)
	{
		if (headless || _latestBatchSeconds <= 0f) return 1f;
		float alpha = 1f + _presentedOffset / _latestBatchSeconds;
		return alpha <= 0f ? 0f : alpha >= 1f ? 1f : alpha;
	}

	internal void Reset()
	{
		_accumulator = _sinceLatestBatch = _presentedOffset = _latestBatchSeconds = 0f;
		DroppedSeconds = 0d;
		DroppedFrames = 0;
	}
}
