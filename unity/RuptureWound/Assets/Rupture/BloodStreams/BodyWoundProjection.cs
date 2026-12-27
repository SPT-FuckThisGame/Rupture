using UnityEngine;

namespace Rupture.Dismemberment.Classes.BloodStreams
{
/// <summary>One bullet or blood splash in world space, before it is placed on a mesh.</summary>
internal struct BodyWoundHit
{
    internal BodyWoundKind Kind;
    /// <summary>The collider hit, which lies near the visible surface but not on it.</summary>
    internal Vector3 Point;
    internal Vector3 Direction;
    internal float Volume;
    internal float Time;
    internal uint Seed;
    /// <summary>
    /// When the shot passes beside the mesh, still draw the blood that reaches over its edge: a hit on a jacket hem
    /// also stains the trousers.
    /// </summary>
    internal bool ReachNeighbours;
}

/// <summary>
/// Places a hit on the rest pose of a mesh. One bone's pose turns the shot into rest space; the skin weights of the
/// surface found there then correct it. No mesh is baked, and nothing here touches a Unity object, so it runs on a worker
/// with a pose captured at the moment of the hit.
/// </summary>
internal static class BodyWoundProjection
{
    /// <summary>How far the visible surface may lie in front of or behind the collider hit (metres).</summary>
    private const float SurfaceReach = 0.12f;
    private const float MinimumThickness = 0.05f;
    private const float MaximumThickness = 0.45f;
    private const float NeighbourReach = 0.09f;
    private const float ExactRadius = 0.05f;
    /// <summary>No garment, head or armour triangle has a longer edge.</summary>
    private const float LongestEdge = 0.2f;
    private const int NearestBones = 3;
    private const int Refinements = 3;

    /// <param name="pose">Bone to world for every bone of the mesh, or the renderer's own matrix for a rigid mesh.</param>
    /// <param name="bone">The bone that was hit, or -1 when unknown.</param>
    /// <param name="woundBone">The bone whose pose placed the wound; 0 for a rigid mesh.</param>
    internal static bool TryPlace(BodyWoundMesh mesh, Matrix4x4[] pose, int bone, in BodyWoundHit hit, out BodyWound wound, out int woundBone)
    {
        woundBone = 0;
        if (mesh.Bindposes.Length == 0) return Place(mesh, pose[0].inverse, hit, out wound, out _);
        if (bone >= 0 && Refine(mesh, pose, bone, hit, out wound, out woundBone)) return true;
        float tried = -1f;
        for (int attempt = 0; attempt < NearestBones; attempt++)
        {
            // The next nearest bone each time.
            int nearest = -1;
            float distance = float.MaxValue;
            for (int i = 0; i < mesh.Bindposes.Length; i++)
            {
                if (!IsUsable(pose[i])) continue;
                float candidate = ((Vector3)pose[i].GetColumn(3) - hit.Point).sqrMagnitude;
                if (candidate <= tried || candidate >= distance) continue;
                distance = candidate;
                nearest = i;
            }
            if (nearest < 0) break;
            tried = distance;
            if (nearest != bone && Refine(mesh, pose, nearest, hit, out wound, out woundBone)) return true;
        }
        wound = default;
        return false;
    }

    private static bool Refine(BodyWoundMesh mesh, Matrix4x4[] pose, int bone, in BodyWoundHit hit, out BodyWound wound, out int woundBone)
    {
        wound = default;
        woundBone = bone;
        if (!IsUsable(pose[bone])) return false;
        Matrix4x4 toWorld = pose[bone] * mesh.Bindposes[bone];
        int last = -1;
        for (int i = 0; i < Refinements && Place(mesh, toWorld.inverse, hit, out BodyWound placed, out int vertex); i++)
        {
            wound = placed;
            woundBone = mesh.DominantBone(vertex);
            if (vertex == last) break;
            last = vertex;
            if (!TryBlend(mesh, pose, vertex, out toWorld)) return true;
        }
        if (last < 0) return false;
        if (CrossPosed(mesh, pose, wound.Center, hit, out int exact, out Vector3 center, out Vector3 normal) && TryBlend(mesh, pose, exact, out toWorld))
        {
            wound = Create(toWorld.inverse, hit, center, normal);
            woundBone = mesh.DominantBone(exact);
        }
        return true;
    }

    /// <summary>
    /// The same search against the posed triangles around <paramref name="near"/>. One matrix cannot follow the skin through a
    /// bend; this does, and among close layers of cloth it takes the outer one, which is the one that shows.
    /// </summary>
    private static bool CrossPosed(BodyWoundMesh mesh, Matrix4x4[] pose, Vector3 near, in BodyWoundHit hit, out int vertex, out Vector3 center, out Vector3 normal)
    {
        int[] triangles = mesh.Triangles;
        Vector3[] positions = mesh.Positions;
        Vector3 direction = hit.Direction.normalized;
        bool leaving = hit.Kind == BodyWoundKind.Exit;
        float low = leaving ? MinimumThickness : -SurfaceReach, high = leaving ? MaximumThickness : SurfaceReach;
        float best = leaving ? float.MinValue : float.MaxValue;
        vertex = -1;
        center = normal = default;
        for (int i = 0; i < triangles.Length; i += 3)
        {
            int va = triangles[i], vb = triangles[i + 1], vc = triangles[i + 2];
            if ((positions[va] - near).sqrMagnitude > ExactRadius * ExactRadius) continue;
            if (!TryBlend(mesh, pose, va, out Matrix4x4 ma) || !TryBlend(mesh, pose, vb, out Matrix4x4 mb) || !TryBlend(mesh, pose, vc, out Matrix4x4 mc)) continue;
            Vector3 a = ma.MultiplyPoint3x4(positions[va]);
            if (!Intersect(hit.Point, direction, a, mb.MultiplyPoint3x4(positions[vb]) - a, mc.MultiplyPoint3x4(positions[vc]) - a, leaving,
                out float t, out float u, out float v) || t < low || t > high || (leaving ? t <= best : t >= best)) continue;
            best = t;
            float w = 1f - u - v;
            vertex = w >= u && w >= v ? va : u >= v ? vb : vc;
            center = positions[va] * w + positions[vb] * u + positions[vc] * v;
            normal = mesh.Normals[va] * w + mesh.Normals[vb] * u + mesh.Normals[vc] * v;
        }
        return vertex >= 0 && normal.sqrMagnitude > 1e-6f;
    }

    /// <summary>The exact skinning matrix of one vertex.</summary>
    private static bool TryBlend(BodyWoundMesh mesh, Matrix4x4[] pose, int vertex, out Matrix4x4 toWorld)
    {
        toWorld = Matrix4x4.zero;
        for (int i = mesh.FirstWeight[vertex]; i < mesh.FirstWeight[vertex + 1]; i++)
        {
            int bone = mesh.Weights[i].boneIndex;
            if (!IsUsable(pose[bone])) return false;
            Matrix4x4 matrix = pose[bone] * mesh.Bindposes[bone];
            float weight = mesh.Weights[i].weight;
            for (int column = 0; column < 4; column++) toWorld.SetColumn(column, toWorld.GetColumn(column) + matrix.GetColumn(column) * weight);
        }
        return toWorld.m33 > 0.99f;
    }

    /// <summary>A destroyed or missing bone is captured as a zero matrix.</summary>
    private static bool IsUsable(in Matrix4x4 bone) => bone.m33 != 0f;

    private static bool Place(BodyWoundMesh mesh, Matrix4x4 toRest, in BodyWoundHit hit, out BodyWound wound, out int vertex)
    {
        Vector3 origin = toRest.MultiplyPoint3x4(hit.Point);
        Vector3 direction = toRest.MultiplyVector(hit.Direction).normalized;
        wound = default;
        if (!Cross(mesh, origin, direction, hit.Kind == BodyWoundKind.Exit, out vertex, out Vector3 center, out Vector3 normal) &&
            !(hit.ReachNeighbours && Pass(mesh, origin, direction, out vertex, out center, out normal))) return false;
        wound = Create(toRest, hit, center, normal);
        return true;
    }

    private static BodyWound Create(in Matrix4x4 toRest, in BodyWoundHit hit, Vector3 center, Vector3 normal) => BodyWound.Create(hit.Kind, center,
        toRest.MultiplyVector(hit.Direction).normalized, normal, toRest.MultiplyVector(Vector3.down).normalized, hit.Volume, hit.Time, hit.Seed);

    /// <summary>One ray against one triangle, entering or leaving only.</summary>
    private static bool Intersect(Vector3 origin, Vector3 direction, Vector3 a, Vector3 e1, Vector3 e2, bool leaving, out float t, out float u, out float v)
    {
        t = u = v = 0f;
        Vector3 p = Vector3.Cross(direction, e2);
        float det = Vector3.Dot(e1, p);
        // With Unity's winding det is positive where the shot enters.
        if (leaving ? det > -1e-12f : det < 1e-12f) return false;
        Vector3 s = origin - a;
        u = Vector3.Dot(s, p) / det;
        if (u < 0f || u > 1f) return false;
        Vector3 q = Vector3.Cross(s, e1);
        v = Vector3.Dot(direction, q) / det;
        if (v < 0f || u + v > 1f) return false;
        t = Vector3.Dot(e2, q) / det;
        return true;
    }

    /// <summary>
    /// The surface the shot enters nearest to the collider hit, or for <paramref name="leaving"/> the last one it leaves
    /// within the thickness of a body.
    /// </summary>
    private static bool Cross(BodyWoundMesh mesh, Vector3 origin, Vector3 direction, bool leaving, out int vertex, out Vector3 center, out Vector3 normal)
    {
        int[] triangles = mesh.Triangles;
        Vector3[] positions = mesh.Positions;
        float low = leaving ? MinimumThickness : -SurfaceReach, high = leaving ? MaximumThickness : SurfaceReach;
        float best = float.MaxValue, distance = 0f, bestU = 0f, bestV = 0f;
        int found = -1;
        for (int i = 0; i < triangles.Length; i += 3)
        {
            ref readonly Vector3 a = ref positions[triangles[i]];
            // Most triangles are nowhere near the line of the shot.
            float x = a.x - origin.x, y = a.y - origin.y, z = a.z - origin.z;
            float along = x * direction.x + y * direction.y + z * direction.z;
            if (along < low - LongestEdge || along > high + LongestEdge || x * x + y * y + z * z - along * along > LongestEdge * LongestEdge) continue;
            if (!Intersect(origin, direction, a, positions[triangles[i + 1]] - a, positions[triangles[i + 2]] - a, leaving, out float t, out float u, out float v) ||
                t < low || t > high) continue;
            float score = leaving ? -t : Mathf.Abs(t);
            if (score >= best) continue;
            best = score;
            distance = t;
            bestU = u;
            bestV = v;
            found = i;
        }
        vertex = 0;
        center = normal = default;
        if (found < 0) return false;
        float w = 1f - bestU - bestV;
        int va = triangles[found], vb = triangles[found + 1], vc = triangles[found + 2];
        vertex = w >= bestU && w >= bestV ? va : bestU >= bestV ? vb : vc;
        center = origin + direction * distance;
        normal = mesh.Normals[va] * w + mesh.Normals[vb] * bestU + mesh.Normals[vc] * bestV;
        return normal.sqrMagnitude > 1e-6f;
    }

    /// <summary>The nearest surface facing a shot that passes beside the mesh; the wound itself stays on the line of the shot.</summary>
    private static bool Pass(BodyWoundMesh mesh, Vector3 origin, Vector3 direction, out int vertex, out Vector3 center, out Vector3 normal)
    {
        float best = NeighbourReach * NeighbourReach;
        vertex = -1;
        for (int i = 0; i < mesh.Positions.Length; i++)
        {
            float distance = (mesh.Positions[i] - origin).sqrMagnitude;
            if (distance >= best || Vector3.Dot(mesh.Normals[i], direction) > -0.2f) continue;
            best = distance;
            vertex = i;
        }
        center = normal = default;
        if (vertex < 0) return false;
        center = origin + direction * Vector3.Dot(mesh.Positions[vertex] - origin, direction);
        normal = mesh.Normals[vertex];
        return true;
    }
}
}
