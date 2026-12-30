using UnityEngine;

namespace Rupture.Dismemberment.Classes.BloodStreams
{
/// <summary>
/// Sits on a wounded renderer and notes which camera is about to draw it. <c>Renderer.isVisible</c> is not enough: it covers
/// every camera of the frame, and a scope can show another LOD than the main camera does.
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
internal sealed class BodyWoundVisibility : MonoBehaviour
{
    private Camera _camera;
    private int _pass = -1;

#if !UNITY_5_3_OR_NEWER
    public BodyWoundVisibility(System.IntPtr pointer) : base(pointer) { }

#endif
    /// <summary>Counts camera renders; <see cref="BodyWoundCameras"/> advances it before each one culls.</summary>
    internal static int Pass { get; set; }

    internal bool IsSeenBy(Camera camera, int pass) => _pass == pass && _camera == camera;

    /// <summary>Unity calls this per camera, after culling and LOD selection and before <see cref="Camera.onPreRender"/>.</summary>
    private void OnWillRenderObject()
    {
        _camera = Camera.current;
        _pass = Pass;
    }
}
}
