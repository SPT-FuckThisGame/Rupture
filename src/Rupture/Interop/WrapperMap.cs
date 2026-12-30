using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes;

namespace Rupture.Interop;

/// <summary>
/// Data attached to game objects by identity. A wrapper can be collected and created again for the same object, so
/// neither the wrapper reference nor a <c>ConditionalWeakTable</c> identifies it; its pointer does, and the entry keeps
/// the wrapper so the object stays alive and the pointer cannot be reused. Entries stay until removed: clear the map at
/// raid end. Not thread-safe.
/// </summary>
internal sealed class WrapperMap<TKey, TValue> where TKey : Il2CppObjectBase
{
    private readonly Dictionary<IntPtr, (TKey Key, TValue Value)> _entries = new Dictionary<IntPtr, (TKey Key, TValue Value)>();

    internal int Count => _entries.Count;

    internal bool TryGetValue(TKey key, out TValue value)
    {
        bool found = _entries.TryGetValue(key.Pointer, out (TKey Key, TValue Value) entry);
        value = entry.Value;
        return found;
    }

    internal void Set(TKey key, TValue value) => _entries[key.Pointer] = (key, value);
    internal bool Remove(TKey key) => _entries.Remove(key.Pointer);
    internal void Clear() => _entries.Clear();
}
