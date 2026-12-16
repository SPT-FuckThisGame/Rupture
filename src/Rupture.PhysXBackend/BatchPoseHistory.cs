using UnityEngine;

namespace Rupture.PhysXBackend;

/// <summary>
/// The pose one body had at the end of the batch before the one that last published it, so presentation can draw it between
/// the previous and the latest completed batch. Main thread only, allocation-free.
/// </summary>
/// <remarks>
/// The previous pose is valid only while the publishing batch is still the latest completed one: a body that the next batch
/// does not republish (asleep or unchanged) reads as collapsed without any per-batch sweep over idle bodies.
/// </remarks>
internal struct BatchPoseHistory
{
	/// <summary>Batch sequence that recorded <see cref="_previousPosition"/>; zero when collapsed (sequences start at one).</summary>
	private long _batch;
	private Vector3 _previousPosition;
	private Quaternion _previousRotation;

	/// <summary>
	/// Records the pose a body leaves behind when <paramref name="batch"/> publishes its new pose. The outgoing pose is the
	/// body's pose at the end of the preceding batch: either that batch published it or the body did not move since.
	/// </summary>
	internal void Publish(Vector3 outgoingPosition, Quaternion outgoingRotation, long batch)
	{
		_previousPosition = outgoingPosition;
		_previousRotation = outgoingRotation;
		_batch = batch;
	}

	/// <summary>Drops the previous pose after an explicit pose write, so presentation draws the new pose without sweeping to it.</summary>
	internal void Collapse() => _batch = 0;

	/// <summary>
	/// The previous-batch pose for presentation while <paramref name="completedBatch"/> is the batch that recorded it;
	/// otherwise the latest pose (collapsed).
	/// </summary>
	internal void GetPrevious(long completedBatch, Vector3 latestPosition, Quaternion latestRotation,
		out Vector3 position, out Quaternion rotation)
	{
		if (_batch != 0 && _batch == completedBatch)
		{
			position = _previousPosition;
			rotation = _previousRotation;
			return;
		}
		position = latestPosition;
		rotation = latestRotation;
	}
}
