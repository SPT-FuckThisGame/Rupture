using System;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace Rupture;

/// <summary>
/// Rupture's only per-frame component; a <c>BasePlugin</c> receives no Unity messages. Runs after every other script
/// of the frame, so it sees the poses and hits they produced.
/// </summary>
[Il2CppAttribute<DefaultExecutionOrder>(32000)]
internal sealed class RuptureHost : MonoBehaviour
{
    public RuptureHost(IntPtr pointer) : base(pointer) { }

    private void Start() => RupturePlugin.Instance.OnStart();
    private void Update() => RupturePlugin.Instance.OnUpdate();
    private void LateUpdate() => RupturePlugin.Instance.OnLateUpdate();
    private void OnDestroy() => RupturePlugin.Instance.OnShutdown();
}
