using System;
using UnityEngine;

namespace Rupture.Casings
{
    /// <summary>
    /// Cell of an integer grid, usable as a key. The interop <see cref="Vector3Int"/> has no equality of its own, so
    /// collections compare and hash it by reflection and allocate on every lookup.
    /// </summary>
    internal readonly struct GridCell : IEquatable<GridCell>
    {
        internal readonly int X, Y, Z;

        internal GridCell(int x, int y, int z) { X = x; Y = y; Z = z; }

        /// <summary>The cell of a grid with unit-sized cells that holds <paramref name="point"/>.</summary>
        internal static GridCell Containing(Vector3 point) =>
            new GridCell(Mathf.FloorToInt(point.x), Mathf.FloorToInt(point.y), Mathf.FloorToInt(point.z));

        internal Vector3 Center => new Vector3(X + .5f, Y + .5f, Z + .5f);

        public bool Equals(GridCell other) => X == other.X && Y == other.Y && Z == other.Z;
        public override bool Equals(object other) => other is GridCell cell && Equals(cell);
        public override int GetHashCode() => HashCode.Combine(X, Y, Z);
    }
}
