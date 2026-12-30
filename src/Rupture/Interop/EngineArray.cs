using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppList = Il2CppSystem.Collections.Generic;

namespace Rupture.Interop;

/// <summary>
/// One reused IL2CPP array per element type, for engine calls that copy their input. Passing a managed array to such a
/// call creates a new IL2CPP array every time, which only the game's collector can free. Main thread only; the content is
/// valid until the next <see cref="Fill"/>.
/// </summary>
internal static class EngineArray<T> where T : unmanaged
{
    private static Il2CppStructArray<T> _array;
    private static Il2CppList.List<T> _list;

    /// <summary>The array holds <paramref name="values"/> at its start; it is usually longer.</summary>
    internal static Il2CppStructArray<T> Fill(ReadOnlySpan<T> values)
    {
        if (_array == null || _array.Length < values.Length)
            _array = new Il2CppStructArray<T>(Math.Max(256, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)values.Length)));
        values.CopyTo(_array.AsSpan());
        return _array;
    }

    /// <summary>A reused list for engine getters; copy the result out with <see cref="CopyTo"/>.</summary>
    internal static Il2CppList.List<T> List => _list ??= new Il2CppList.List<T>();

    /// <summary>Replaces the content of <paramref name="target"/> with that of <see cref="List"/>.</summary>
    internal static void CopyTo(List<T> target)
    {
        int count = _list._size;
        CollectionsMarshal.SetCount(target, count);
        _list._items.Cast<Il2CppStructArray<T>>().AsSpan().Slice(0, count).CopyTo(CollectionsMarshal.AsSpan(target));
    }
}
