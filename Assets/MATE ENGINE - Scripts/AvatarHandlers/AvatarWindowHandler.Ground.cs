using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using MateEngine.Mmd;

/// <summary>
/// Keeping her soles on what she stands on (the bottom of a monitor, or a window's top edge) while she stands idle,
/// gestures or leans on a window: her idles and gestures don't all have their feet at the same height (up to ~4 px between idles, ~16 px in
/// the bow), and a walk keeps the height it starts at. The window follows, a pixel at a time.
/// </summary>
public partial class AvatarWindowHandler
{
    // how far off her soles may be (px) to be taken for standing on it, when she starts standing
    const float GroundReach = 24f;
    // feet off the ground for a shorter time than this are a hop: left alone
    const float GroundHopSeconds = 0.25f;
    // higher than this (of her hips' height) they are off the ground in a jump of the animation, up to this long
    const float JumpHeight = 0.12f, JumpSeconds = 1f, JumpLandSeconds = 0.15f;

    struct SolePoint
    {
        public Transform Bone;
        public Vector3 Local;
    }

    List<SolePoint> _solePoints;
    bool _grounded;
    // on the bottom of a monitor, and nothing took her off it since (a dance or the big screen don't): she goes back onto it
    // however far off her soles are, as when the chibi effect came or went meanwhile
    bool _onBottom;
    RectInt _groundMonitor;
    float _nextGroundLook, _groundVel, _groundRest;
    float _hipsHeight, _jumpSince = -1f, _jumpLanded = -1f;
    bool _groundMoving;
    // her soles below the window's bottom over the last moments (time, px): WindowRoom moves the top, not the bottom
    readonly Queue<(float At, float Y)> _soleHeights = new Queue<(float, float)>();
    static int _groundMovedFrame = -10;

    /// <summary>The window just moved to keep her soles on the ground (she doesn't move: her hair doesn't fly).</summary>
    public static bool GroundMoved => Time.frameCount - _groundMovedFrame <= 1;

    void UpdateGround()
    {
        var state = animator.GetCurrentAnimatorStateInfo(0);
        bool stands = _trip == null && _preview == null && !controller.isDragging && snappedHWND == IntPtr.Zero && _hanging == null &&
                      (_stand == null || _stand.Settled) && !_spawnSettle && !OnBed &&
                      (state.IsName("Idle") || state.fullPathHash == gestureState || IsLeanOrStumble(state) || IsBraceOrRecover(state)) &&
                      !(BigScreen != null && BigScreen.IsBigScreenActive);
        // (blending into something else than idling or gesturing: her feet are leaving)
        if (stands && animator.IsInTransition(0))
        {
            var next = animator.GetNextAnimatorStateInfo(0);
            stands = next.IsName("Idle") || next.fullPathHash == gestureState || IsLeanOrStumble(next) || IsBraceOrRecover(next);
        }
        var wm = WindowManager.Instance;
        if (_trip != null || _preview != null || controller.isDragging || snappedHWND != IntPtr.Zero || _hanging != null ||
            _stand != null && _stand.Window != IntPtr.Zero || OnBed)
            _onBottom = false;
        if (!stands || !wm.GetWindowRect(unityHWND, out RectInt win))
        {
            LeaveGround();
            return;
        }
        if (!_grounded)
        {
            if (Time.unscaledTime < _nextGroundLook) return;
            _nextGroundLook = Time.unscaledTime + 0.3f;
            if (!SoleDesktopY(out float at)) return;
            if (_stand == null)
            {
                if (!ComputeZoneDesktop(out float hx, out float hy) ||
                    MonitorAt(wm.GetAllMonitors().Values.ToList(), hx, hy) is not { } on ||
                    (!_onBottom && Mathf.Abs(at - on.yMax) > GroundReach)) return;
                _groundMonitor = on;
                _onBottom = true;
            }
            _grounded = true;
            _hipsHeight = ComputeDesktopFromWorld(GetHipWorld(), out _, out float hipsY) ? Mathf.Max(0f, at - hipsY) : 0f;
        }
        float top = _groundMonitor.yMax;
        if (_stand != null)
        {
            if (!wm.GetWindowRect(_stand.Window, out RectInt under)) return;
            top = under.y;
        }
        if (!SoleDesktopY(out float soleY)) return;

        // the lowest they were in the last moments
        float now = Time.unscaledTime;
        if (InJump(top - soleY, now))
        {
            _soleHeights.Clear();
            _groundMoving = false;
            _groundVel = _groundRest = 0f;
            return;
        }
        // (from the size setting's bottom: the window may grow below it meanwhile, WindowRoom)
        int bottom = win.yMax - (targetCamera != null && win.height != targetCamera.pixelHeight ? WindowRoom.BelowBefore : WindowRoom.Below);
        _soleHeights.Enqueue((now, soleY - bottom));
        while (_soleHeights.Peek().At < now - GroundHopSeconds) _soleHeights.Dequeue();
        float lowest = float.MinValue;
        foreach (var h in _soleHeights) lowest = Mathf.Max(lowest, h.Y);
        float error = top - (bottom + lowest);
        // (small swaying doesn't move the window back and forth)
        if (Mathf.Abs(error) < (_groundMoving ? 0.6f : 1.5f))
        {
            _groundMoving = false;
            _groundVel = _groundRest = 0f;
            return;
        }
        _groundMoving = true;
        _groundRest += Mathf.SmoothDamp(0f, error, ref _groundVel, 0.12f, 2000f, Time.unscaledDeltaTime);
        int dy = (int)_groundRest;
        if (dy == 0) return;
        _groundRest -= dy;
        wm.SetWindowPosition(new Vector2Int(win.x, win.y + dy));
        _groundMovedFrame = Time.frameCount;
    }

    /// <summary>
    /// Both feet well off the ground, <paramref name="above"/> px, for a moment: some idles jump. The window stays, or it
    /// would sink after her and come up again when she lands.
    /// </summary>
    bool InJump(float above, float now)
    {
        if (_hipsHeight > 0f && above > _hipsHeight * JumpHeight)
        {
            if (_jumpSince < 0f) _jumpSince = now;
            // (that long: it isn't a jump, she stands too high)
            if (now - _jumpSince > JumpSeconds) return false;
            _jumpLanded = now;
            return true;
        }
        _jumpSince = -1f;
        return _jumpLanded >= 0f && now - _jumpLanded < JumpLandSeconds;
    }

    void LeaveGround()
    {
        _jumpSince = _jumpLanded = -1f;
        _grounded = _groundMoving = false;
        _groundVel = _groundRest = 0f;
        if (_soleHeights.Count > 0) _soleHeights.Clear();
    }

    /// <summary>
    /// Where her soles are (desktop y; the lower foot), from a few points of them that go with the foot bones: cheap
    /// enough for every frame, unlike <see cref="LowestContactDesktopY(SeatContact[], out float)"/>.
    /// </summary>
    bool SoleDesktopY(out float y)
    {
        y = 0f;
        _solePoints ??= FindSolePoints();
        if (_solePoints.Count == 0 || targetCamera == null) return LowestContactDesktopY(new[] { SeatContact.Feet }, out y);
        var up = targetCamera.transform.up;
        float lowest = float.MaxValue;
        Vector3 at = default;
        foreach (var p in _solePoints)
        {
            if (p.Bone == null) { _solePoints = null; return false; }
            var world = p.Bone.TransformPoint(p.Local);
            float h = Vector3.Dot(world, up);
            if (h < lowest) { lowest = h; at = world; }
        }
        return ComputeDesktopFromWorld(at, out _, out y);
    }

    /// <summary>
    /// The outline of her soles: for each foot and toe bone, the furthest points of its part of the meshes to the sides,
    /// ends and corners, among the lowest ones.
    /// </summary>
    List<SolePoint> FindSolePoints()
    {
        var points = new List<SolePoint>();
        var feet = new[] { HumanBodyBones.LeftFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightFoot, HumanBodyBones.RightToes }
            .Select(b => animator.GetBoneTransform(b)).Where(b => b != null).ToList();
        var byBone = feet.ToDictionary(b => b, _ => new List<Vector3>()); // in the bone's space
        var ups = new Dictionary<Transform, Vector3>();                    // the model's up, in the bone's space at rest
        var pmx = animator.GetComponent<PmxRig>();
        foreach (var smr in GetComponentsInChildren<SkinnedMeshRenderer>(true))
        {
            var mesh = smr != null && smr.enabled && smr.gameObject.activeInHierarchy ? smr.sharedMesh : null;
            var bones = smr != null ? smr.bones : null;
            // (an MMD model's feet may hang on copies of the foot bones)
            var of = bones?.Select((b, i) => pmx != null && Array.IndexOf(bones, PmxRig.AvatarBone(pmx, b)) is >= 0 and var at ? at : i).ToArray();
            if (mesh == null || !mesh.isReadable || bones == null || !of.Select(i => bones[i]).Any(b => b != null && byBone.ContainsKey(b))) continue;
            var weights = mesh.boneWeights;
            var bind = mesh.bindposes;
            var vertices = mesh.vertices;
            for (int v = 0; v < Mathf.Min(vertices.Length, weights.Length); v++)
            {
                // (the bone with the most weight: glTF doesn't sort them)
                var w = weights[v];
                int b = w.boneIndex0; float bw = w.weight0;
                if (w.weight1 > bw) { b = w.boneIndex1; bw = w.weight1; }
                if (w.weight2 > bw) { b = w.boneIndex2; bw = w.weight2; }
                if (w.weight3 > bw) b = w.boneIndex3;
                if (b < of.Length) b = of[b];
                if (b >= bones.Length || b >= bind.Length || bones[b] == null || !byBone.TryGetValue(bones[b], out var list)) continue;
                list.Add(bind[b].MultiplyPoint3x4(vertices[v]));
                if (!ups.ContainsKey(bones[b])) ups[bones[b]] = bind[b].MultiplyVector(Vector3.up).normalized;
            }
        }
        foreach (var (bone, list) in byBone.Select(kv => (kv.Key, kv.Value)))
        {
            if (list.Count == 0) continue;
            var up = ups[bone];
            var side = Vector3.Cross(up, Mathf.Abs(up.x) < 0.9f ? Vector3.right : Vector3.forward).normalized;
            var ahead = Vector3.Cross(up, side);
            // the points furthest down, straight and tilted every way: those that can touch the ground
            for (int tilt = 0; tilt < 3; tilt++)
                for (int k = 0; k < (tilt == 0 ? 1 : 12); k++)
                {
                    float a = k * Mathf.PI / 6f;
                    var down = -up + (side * Mathf.Cos(a) + ahead * Mathf.Sin(a)) * (tilt * 0.5f);
                    var best = list[0];
                    float most = float.MinValue;
                    foreach (var p in list)
                    {
                        float d = Vector3.Dot(p, down);
                        if (d > most) { most = d; best = p; }
                    }
                    points.Add(new SolePoint { Bone = bone, Local = best });
                }
        }
        return points;
    }
}
