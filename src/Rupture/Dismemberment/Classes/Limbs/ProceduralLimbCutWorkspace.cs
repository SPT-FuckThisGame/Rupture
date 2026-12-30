using System;
using System.Collections.Generic;
using UnityEngine;

namespace Rupture.Dismemberment.Classes.Limbs;

internal static partial class ProceduralLimbCutGeometry
{
	/// <summary>
	/// Everything a cut builds with and throws away. Rented for one build, because regrowing these lists costs tens of
	/// megabytes per severed limb. The geometry worker and the main thread both build, hence the lock.
	/// </summary>
	private sealed class Workspace
	{
		private const int MaximumPooled = 2;
		private static readonly Stack<Workspace> Free = new Stack<Workspace>(MaximumPooled);

		internal readonly IndexedBuilder Body = new IndexedBuilder();
		internal readonly IndexedBuilder Distal = new IndexedBuilder();
		internal readonly IndexedBuilder Socket = new IndexedBuilder();
		/// <summary>Position of every output vertex, and the vertex it is welded to.</summary>
		internal Vector3[] Positions = Array.Empty<Vector3>();
		internal int[] Canonical = Array.Empty<int>();
		internal readonly PositionWelder Welder = new PositionWelder();
		internal readonly Dictionary<BoundaryEdge, EdgeUse> Edges = new Dictionary<BoundaryEdge, EdgeUse>();

		internal static Workspace Rent()
		{
			lock (Free)
				if (Free.Count > 0) return Free.Pop();
			return new Workspace();
		}

		internal static void Return(Workspace workspace)
		{
			workspace.Body.Release();
			workspace.Distal.Release();
			workspace.Socket.Release();
			lock (Free)
				if (Free.Count < MaximumPooled) Free.Push(workspace);
		}

		/// <summary>Drops the pooled instances at raid teardown.</summary>
		internal static void Clear()
		{
			lock (Free) Free.Clear();
		}

		internal void EnsureVertices(int count)
		{
			if (Positions.Length >= count) return;
			Positions = new Vector3[count + count / 2];
			Canonical = new int[Positions.Length];
		}
	}

	/// <summary>How many output triangles use a welded edge, and the last one's own vertices.</summary>
	private readonly struct EdgeUse
	{
		internal readonly int Count;
		internal readonly BoundaryEdge Actual;

		internal EdgeUse(int count, BoundaryEdge actual)
		{
			Count = count;
			Actual = actual;
		}
	}

	/// <summary>Maps every position to the first earlier one within a tolerance. Keeps its storage between calls.</summary>
	private sealed class PositionWelder
	{
		private readonly Dictionary<PositionKey, int> _cells = new Dictionary<PositionKey, int>();
		/// <summary>The next representative in the same cell, -1 at the end.</summary>
		private int[] _next = Array.Empty<int>();

		internal void Weld(Vector3[] positions, int count, float tolerance, int[] canonical)
		{
			float cellSize = Mathf.Max(0.0000001f, tolerance);
			float toleranceSquared = cellSize * cellSize;
			_cells.Clear();
			_cells.EnsureCapacity(count);
			if (_next.Length < count) _next = new int[canonical.Length];
			for (int vertex = 0; vertex < count; vertex++)
			{
				PositionKey key = new PositionKey(positions[vertex], cellSize);
				int representative = Find(positions, positions[vertex], key, toleranceSquared);
				if (representative < 0)
				{
					representative = vertex;
					_next[vertex] = -1;
					if (_cells.TryGetValue(key, out int last))
					{
						// Append, so that the earliest match keeps winning.
						while (_next[last] >= 0) last = _next[last];
						_next[last] = vertex;
					}
					else _cells.Add(key, vertex);
				}
				canonical[vertex] = representative;
			}
		}

		private int Find(Vector3[] positions, Vector3 position, PositionKey key, float toleranceSquared)
		{
			for (int x = -1; x <= 1; x++)
				for (int y = -1; y <= 1; y++)
					for (int z = -1; z <= 1; z++)
					{
						if (!_cells.TryGetValue(new PositionKey(key.X + x, key.Y + y, key.Z + z), out int candidate)) continue;
						for (; candidate >= 0; candidate = _next[candidate])
							if ((positions[candidate] - position).sqrMagnitude <= toleranceSquared) return candidate;
					}
			return -1;
		}
	}

	/// <summary>The source triangles on every welded edge, chained through one array instead of one list per edge.</summary>
	private sealed class EdgeOwners
	{
		/// <summary>First and last slot of an edge's chain. A slot is three times the triangle's index plus the corner.</summary>
		internal struct Chain
		{
			internal int First, Last, Count;
		}

		private readonly Dictionary<BoundaryEdge, Chain> _chains;
		private readonly int[] _next;

		/// <param name="skipDegenerate">Leaves out triangles that weld into a line, instead of only their empty edges.</param>
		internal EdgeOwners(List<SourceTriangle> triangles, int[] canonical, bool skipDegenerate)
		{
			// A closed mesh has three edges for every two triangles; garments add their open rims.
			_chains = new Dictionary<BoundaryEdge, Chain>(triangles.Count * 2);
			_next = new int[triangles.Count * 3];
			for (int index = 0; index < triangles.Count; index++)
			{
				int a = canonical[triangles[index].A], b = canonical[triangles[index].B], c = canonical[triangles[index].C];
				if (skipDegenerate && (a == b || b == c || c == a)) continue;
				Add(a, b, index * 3);
				Add(b, c, index * 3 + 1);
				Add(c, a, index * 3 + 2);
			}
		}

		internal Dictionary<BoundaryEdge, Chain>.ValueCollection Chains => _chains.Values;
		internal bool TryGet(BoundaryEdge edge, out Chain chain) => _chains.TryGetValue(edge, out chain);
		internal int Next(int slot) => _next[slot];

		internal bool AnyIn(in Chain chain, HashSet<int> triangles)
		{
			for (int slot = chain.First; slot >= 0; slot = _next[slot])
				if (triangles.Contains(slot / 3)) return true;
			return false;
		}

		private void Add(int a, int b, int slot)
		{
			if (a == b) return;
			_next[slot] = -1;
			BoundaryEdge edge = new BoundaryEdge(a, b);
			if (_chains.TryGetValue(edge, out Chain chain))
			{
				_next[chain.Last] = slot;
				chain.Last = slot;
				chain.Count++;
			}
			else chain = new Chain { First = slot, Last = slot, Count = 1 };
			_chains[edge] = chain;
		}
	}

	/// <summary>The triangles that share an edge with each triangle, back to back in one array.</summary>
	private sealed class TriangleAdjacency
	{
		/// <summary>Index of each triangle's first entry in <see cref="Neighbors"/>, plus the total.</summary>
		internal readonly int[] First;
		internal readonly int[] Neighbors;

		internal TriangleAdjacency(List<SourceTriangle> triangles, int[] canonical)
		{
			EdgeOwners owners = new EdgeOwners(triangles, canonical, skipDegenerate: false);
			First = new int[triangles.Count + 1];
			foreach (EdgeOwners.Chain chain in owners.Chains)
				for (int slot = chain.First; slot >= 0; slot = owners.Next(slot)) First[slot / 3 + 1] += chain.Count - 1;
			for (int index = 0; index < triangles.Count; index++) First[index + 1] += First[index];
			Neighbors = new int[First[triangles.Count]];
			int[] end = new int[triangles.Count];
			Array.Copy(First, end, end.Length);
			foreach (EdgeOwners.Chain chain in owners.Chains)
				for (int left = chain.First; left >= 0; left = owners.Next(left))
					for (int right = owners.Next(left); right >= 0; right = owners.Next(right))
					{
						Neighbors[end[left / 3]++] = right / 3;
						Neighbors[end[right / 3]++] = left / 3;
					}
		}
	}

	/// <summary>Sums bone influences on the caller's stack and keeps the four largest.</summary>
	private ref struct WeightSum
	{
		/// <summary>The influences of three blended vertices.</summary>
		internal const int Capacity = 12;
		private readonly Span<int> _bones;
		private readonly Span<float> _values;
		private int _count;

		internal WeightSum(Span<int> bones, Span<float> values)
		{
			_bones = bones;
			_values = values;
			_count = 0;
		}

		internal void Add(BoneWeight weight, float scale)
		{
			Add(weight.boneIndex0, weight.weight0 * scale);
			Add(weight.boneIndex1, weight.weight1 * scale);
			Add(weight.boneIndex2, weight.weight2 * scale);
			Add(weight.boneIndex3, weight.weight3 * scale);
		}

		/// <summary>The largest influences first, normalized. Equal ones keep the order they were added in.</summary>
		internal BoneWeight ToBoneWeight()
		{
			int kept = Mathf.Min(_count, 4);
			for (int rank = 0; rank < kept; rank++)
			{
				int largest = rank;
				for (int index = rank + 1; index < _count; index++)
					if (_values[index] > _values[largest]) largest = index;
				int bone = _bones[largest];
				float value = _values[largest];
				for (int index = largest; index > rank; index--)
				{
					_bones[index] = _bones[index - 1];
					_values[index] = _values[index - 1];
				}
				_bones[rank] = bone;
				_values[rank] = value;
			}
			double sum = 0d;
			for (int index = 0; index < kept; index++) sum += _values[index];
			float total = (float)sum;
			if (kept == 0 || total <= 0.000001f) return default;
			BoneWeight result = new BoneWeight { boneIndex0 = _bones[0], weight0 = _values[0] / total };
			if (kept > 1) { result.boneIndex1 = _bones[1]; result.weight1 = _values[1] / total; }
			if (kept > 2) { result.boneIndex2 = _bones[2]; result.weight2 = _values[2] / total; }
			if (kept > 3) { result.boneIndex3 = _bones[3]; result.weight3 = _values[3] / total; }
			return result;
		}

		private void Add(int bone, float value)
		{
			if (value <= 0f) return;
			for (int index = 0; index < _count; index++)
				if (_bones[index] == bone)
				{
					_values[index] += value;
					return;
				}
			_bones[_count] = bone;
			_values[_count++] = value;
		}
	}
}
