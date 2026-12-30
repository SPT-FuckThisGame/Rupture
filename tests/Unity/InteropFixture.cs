#if UNITY_EDITOR
// The IL2CPP interop names that production sources use. The editor runs those sources on Mono,
// so each double is the plain managed equivalent.
using System;
using System.Collections.Generic;

namespace Il2CppInterop.Runtime.InteropTypes
{
    public class Il2CppObjectBase { public IntPtr Pointer; }
}
namespace Il2CppInterop.Runtime.InteropTypes.Arrays
{
    public sealed class Il2CppReferenceArray<T>
    {
        private readonly T[] _values;
        public Il2CppReferenceArray(long length) { _values = new T[length]; }
        public Il2CppReferenceArray(T[] values) { _values = values; }
        public int Length => _values.Length;
        public T this[int index] { get => _values[index]; set => _values[index] = value; }
        public static implicit operator T[](Il2CppReferenceArray<T> array) => array?._values;
        public static implicit operator Il2CppReferenceArray<T>(T[] values) => values == null ? null : new Il2CppReferenceArray<T>(values);
    }
}
namespace Il2CppSystem
{
    public delegate void Action<in T>(T value);
}
namespace Il2CppSystem.Collections.Generic
{
    public class List<T> : System.Collections.Generic.List<T> { }
}
namespace SPTushonka.Reflection.Il2Cpp
{
    // A pool thread needs no attachment on Mono.
    internal static class MainThread
    {
        internal readonly struct Scope : IDisposable { public void Dispose() { } }
        internal static Scope AttachToIl2Cpp() => default;
    }
}
namespace Rupture
{
    internal sealed class WrapperMap<TKey, TValue> where TKey : class
    {
        private readonly Dictionary<TKey, TValue> _entries = new Dictionary<TKey, TValue>();
        internal int Count => _entries.Count;
        internal bool TryGetValue(TKey key, out TValue value) => _entries.TryGetValue(key, out value);
        internal void Set(TKey key, TValue value) => _entries[key] = value;
        internal bool Remove(TKey key) => _entries.Remove(key);
        internal void Clear() => _entries.Clear();
    }
}
#endif
