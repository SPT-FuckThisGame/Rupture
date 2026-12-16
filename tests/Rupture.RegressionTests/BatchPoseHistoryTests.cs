using System;
using Rupture.PhysXBackend;
using UnityEngine;

// BatchPoseHistory.cs is compiled into this assembly; it decides which pose a body is drawn from between two completed batches.
internal static class BatchPoseHistoryTests
{
	private static readonly Vector3 Outgoing = new Vector3(1f, 2f, 3f);
	private static readonly Quaternion OutgoingRotation = new Quaternion(0f, 0.6f, 0f, 0.8f);
	private static readonly Vector3 Latest = new Vector3(4f, 5f, 6f);
	private static readonly Quaternion LatestRotation = new Quaternion(0f, 0f, 0f, 1f);

	private static void Check(bool value, string message)
	{
		if (!value) throw new InvalidOperationException("FAIL: " + message);
		Console.WriteLine("PASS: " + message);
	}

	internal static void Run()
	{
		var history = new BatchPoseHistory();
		Check(IsLatest(history, completedBatch: 0), "a body that no batch has published (completed sequence still 0) draws its latest pose");

		history.Publish(Outgoing, OutgoingRotation, batch: 7);
		Check(IsPrevious(history, completedBatch: 7), "a body published by the latest completed batch blends from the pose it left behind");
		Check(IsLatest(history, completedBatch: 8), "a body the next batch did not republish (asleep or unchanged) stops blending");

		history.Publish(Outgoing, OutgoingRotation, batch: 9);
		history.Collapse();
		Check(IsLatest(history, completedBatch: 9), "a pose write after publication draws the written pose without sweeping to it");

		history.Publish(Outgoing, OutgoingRotation, batch: 10);
		Check(IsPrevious(history, completedBatch: 10), "the next publication after a pose write blends again");
	}

	private static bool IsPrevious(BatchPoseHistory history, long completedBatch)
	{
		history.GetPrevious(completedBatch, Latest, LatestRotation, out Vector3 position, out Quaternion rotation);
		return Same(position, Outgoing) && Same(rotation, OutgoingRotation);
	}

	private static bool IsLatest(BatchPoseHistory history, long completedBatch)
	{
		history.GetPrevious(completedBatch, Latest, LatestRotation, out Vector3 position, out Quaternion rotation);
		return Same(position, Latest) && Same(rotation, LatestRotation);
	}

	private static bool Same(Vector3 left, Vector3 right) => left.x == right.x && left.y == right.y && left.z == right.z;

	private static bool Same(Quaternion left, Quaternion right) =>
		left.x == right.x && left.y == right.y && left.z == right.z && left.w == right.w;
}
