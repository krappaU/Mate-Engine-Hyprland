using UnityEngine;
using MateEngine.Mmd;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class AvatarWindowHandler : MonoBehaviour
{
    [Header("Snap Safety")]
    public float minDragHoldSecondsToSit = 1f;
    public float unsnapCooldownSeconds = 0.3f;
    float _dragStartTime = -1f;
    bool _canSitHold;
    float _unsnapCooldownUntil = -1f;

    [Header("Snap Probe Offset")]
    public float probeZoneYOffsetLocal = 0f;
    Vector3 GetProbeWorld() => GetHipWorld() + transform.up * (probeZoneYOffsetLocal * transform.lossyScale.y);

    [Header("Snap Probe")]
    public float probeRadiusPx = 24f;
    public bool showProbeGizmo = true;
    public Color probeGizmoColor = Color.magenta;
    bool _guardZoneActive;
    Vector2 _guardCenterDesktop;

    [Header("Snap Guard Zone")]
    public bool useGuardZone;
    public float probeGuardPx = 240f;
    public Color probeGuardGizmoColor = Color.cyan;

    [Header("Sit Blockers")]
    public List<string> blockSitIfBoolTrue = new List<string>();
    readonly List<string> _blockSitValidNames = new List<string>();

    [Header("Window Sit BlendTree")]
    public int totalWindowSitAnimations = 4;
    /// <summary>The sit poses' blend tree's size: the catalog's (AddMoveStates adds poses), at least the scene's count.</summary>
    int SitPoseCount => AnimationPrefs.Count(AnimationPrefs.Animations.sitPoses, totalWindowSitAnimations);
    static readonly int windowSitIndexParam = Animator.StringToHash("WindowSitIndex");
    bool wasSitting;

    [Header("Seat Alignment")]
    [Range(-256f, 256f)] public float seatOffsetPx = 0f;
    [Range(-0.05f, 0.05f)] public float windowSitYOffset = 0f;

    [Header("Occluder")]
    public Material occluderMaterial;
    public Camera targetCamera;
    public float targetQuadZOffset = 0.001f;
    public float othersQuadZOffset = 0.002f;
    public int maxOtherQuads = 12;
    [Tooltip("Also hide the avatar behind windows stacked above the one it sits on (needs reliable stacking order)")]
    public bool occludeOtherWindows = false;

    [Header("Occluder Pool")]
    public bool precreateQuadsOnStart = true;
    public int prewarmOtherQuads = 6;

    [Header("Target Quad Z Auto-Scale")]
    public bool autoScaleTargetZ = true;
    public float targetZBase = 3.2f;
    public float targetZRefScale = 1.0f;
    public float targetZSensitivity = 3.0f;
    public float targetZMin = 0.05f;
    public float targetZMax = 10f;

    [Header("Snap Smoothing")]
    public bool enableSnapSmoothing = true;
    [Range(0.01f, 0.5f)] public float snapSmoothingTime = 0.12f;
    public float snapSmoothingMaxSpeed = 6000f;
    bool _snapSmoothingActive;
    float _snapVelX, _snapVelY;
    bool _havePrevSnapRect;
    RECT _prevSnapRect;
    Vector3 _prevLossyScale;

    [Header("Snap Trigger")]
    public int minDragPixelsToSnap = 4;
    int _dragStartCursorX, _dragStartCursorY;
    bool _postSettleRecalib;
    int _postSettleFrames;

    [Header("Snap Guard")]
    public int snapGuardFrames = 8;
    public int snapLatchFrames = 18;
    public int unsnapVerticalBand = 16;

    [Header("Performance")]
    public float windowEnumFPS = 15f;
    public float windowEnumIdleFPS = 8f;

    float snapFraction;
    int _snapCursorY;
    bool wasDragging;
    
    // X11 Handles are IntPtr, just like HWND
    IntPtr snappedHWND = IntPtr.Zero, unityHWND = IntPtr.Zero;
    
    Vector2 lastDesktopPosition;
    readonly List<WindowEntry> cachedWindows = new List<WindowEntry>(128);
    readonly List<WindowEntry> activeOccluders = new List<WindowEntry>(16);
    
    // We cache the stacking list to avoid querying X11 multiple times per frame
    List<IntPtr> _currentStackingList = new List<IntPtr>();

    Animator animator;
    AvatarAnimatorController controller;
    
    Transform occluderRoot;
    GameObject targetQuadGO;
    Mesh targetMesh;
    readonly List<GameObject> otherQuadGOs = new List<GameObject>(16);
    readonly List<Mesh> otherMeshes = new List<Mesh>(16);
    Material _occluderSharedMat;

    int _guard;
    int _latch;
    float _nextEnumTime;
    RECT _lastUnityCli;
    bool _haveUnityCli;

    static readonly int[] TRI = { 0, 1, 2, 0, 2, 3 };
    readonly Vector3[] verts4 = new Vector3[4];
    readonly Vector3[] verts4Other = new Vector3[4];

    Transform boneHips, boneLUL, boneRUL, boneLFoot, boneRFoot, boneHead;
    SkinnedMeshRenderer[] skinned;
    bool _skinnedCached;
    bool seatCalibrated;
    Vector3 seatLocalAtSnap;
    Vector3 boundsMinSnapLocal;
    Vector3 boundsSizeSnapLocal;
    float seatNormY;
    bool _recentUnsnap;
    int _lastSnapTopY;
    int _currentPid;
    float _guardRadiusSq;

    // Helper struct to match original logic's reliance on Left/Top/Right/Bottom
    public struct RECT { 
        public int Left, Top, Right, Bottom; 
        public static RECT FromRect(RectInt r) => new RECT { 
            Left = (int)r.x, 
            Top = (int)r.y, 
            Right = (int)(r.x + r.width), 
            Bottom = (int)(r.y + r.height) 
        };
    }

    struct WindowEntry { public IntPtr hwnd; public RECT rect; public bool isTaskbar; }

    // (before anything plays: this resets the animator)
    void Awake() => PrivateClips.FillSlots(GetComponent<Animator>());

    void Start()
    {
        unityHWND = WindowManager.Instance.UnityWindow;
        _currentPid = System.Diagnostics.Process.GetCurrentProcess().Id;

        animator = GetComponent<Animator>();
        controller = GetComponent<AvatarAnimatorController>();
        if (targetCamera == null) targetCamera = Camera.main;

        CacheRigRefs(); 
        BuildBlockSitCache(); 
        EnsureOccluderRoot();

        if (occluderMaterial != null) _occluderSharedMat = new Material(occluderMaterial);
        
        if (precreateQuadsOnStart)
        {
            EnsureTargetQuad();
            int pre = Mathf.Clamp(prewarmOtherQuads, 0, Mathf.Max(maxOtherQuads, 0));
            for (int i = 0; i < pre; i++) EnsureOtherQuad(i);
            SetTargetQuadActive(false); SetOtherQuadsActive(0);
        }

        // X11 TopMost
        WindowManager.Instance.SetTopmost(SaveLoadHandler.Instance != null ? SaveLoadHandler.Instance.data.isTopmost : true);

        _nextEnumTime = 0f;
        _prevLossyScale = transform.lossyScale;
        _lastSnapTopY = int.MinValue;
        cachedWindows.Capacity = Mathf.Max(cachedWindows.Capacity, 128);
        activeOccluders.Capacity = Mathf.Max(activeOccluders.Capacity, maxOtherQuads);
    }

    void OnDisable()
    {
        EndTrip(false);
        EndPush("she is gone");
        EndLean("she is gone");
        EndFollow("she is gone");
        EndSqueeze("she is gone");
        EndHanging();
        RestoreScale();
        _squish = 1f;
        _squishVel = 0f;
        _leanSeen.Clear();
        _leanMoved.Clear();
        EndPreview();
        ClearSnapAndHide();
    }

    void OnDestroy()
    {
        CleanupOccluderArtifacts();
        _poseHandler?.Dispose();
        _poseHandler = null;
    }

    void BuildBlockSitCache()
    {
        _blockSitValidNames.Clear();
        if (animator == null || blockSitIfBoolTrue == null || blockSitIfBoolTrue.Count == 0) return;
        var wanted = new HashSet<string>(blockSitIfBoolTrue);
        var ps = animator.parameters;
        for (int i = 0; i < ps.Length; i++)
            if (ps[i].type == AnimatorControllerParameterType.Bool && wanted.Contains(ps[i].name))
                _blockSitValidNames.Add(ps[i].name);
    }

    bool IsSitBlocked()
    {
        if (animator == null || _blockSitValidNames.Count == 0) return false;
        for (int i = 0; i < _blockSitValidNames.Count; i++)
            if (animator.GetBool(_blockSitValidNames[i])) return true;
        return false;
    }

    void Update()
    {
        if (WindowManager.Instance == null || unityHWND == IntPtr.Zero || animator == null || controller == null) return;
        RestoreScale();
        TrackSize();
        UpdateSpawn();
        UpdateTrip();
        UpdateStand();
        UpdateGround();
        UpdateHanging();
        UpdateSqueeze();
        UpdateLean();
        UpdateFollow();
        UpdateIdleGestures();
        
        if (snappedHWND != IntPtr.Zero)
        {
            if ((transform.lossyScale - _prevLossyScale).sqrMagnitude > 1e-8f) { _snapSmoothingActive = false; _snapVelX = _snapVelY = 0f; }
            _prevLossyScale = transform.lossyScale;
        }

        if (!SaveLoadHandler.Instance.data.enableWindowSitting)
        {
            wasDragging = false;
            // (a sit pose's preview shows it where she stands)
            if (_preview != null && snappedHWND == IntPtr.Zero) return;
            if (snappedHWND != IntPtr.Zero || wasSitting || animator.GetBool("isWindowSit")) ClearSnapAndHide();
            wasSitting = false;
            return;
        }
        if (IsSitBlocked()) { if (snappedHWND != IntPtr.Zero) ClearSnapAndHide(); return; }

        bool isWindowSitNow = animator.GetBool("isWindowSit");
        if (isWindowSitNow && !wasSitting) animator.SetFloat(windowSitIndexParam, PickSitPose());
        wasSitting = isWindowSitNow;
        UpdatePoseSwitch();

        float enumHz = (controller.isDragging || snappedHWND != IntPtr.Zero) ? Mathf.Max(1f, windowEnumFPS) : Mathf.Max(1f, windowEnumIdleFPS);
        if (Time.unscaledTime >= _nextEnumTime)
        {
            UpdateCachedWindows();
            if (snappedHWND != IntPtr.Zero) RebuildActiveOccluders();
            _nextEnumTime = Time.unscaledTime + 1f / enumHz;
        }

        // Drag Logic using X11 Mouse Position
        if (controller.isDragging && !wasDragging)
        {
            var cp = WindowManager.Instance.GetMousePosition();
            _dragStartCursorX = (int)cp.x; 
            _dragStartCursorY = (int)cp.y;
            if (snappedHWND != IntPtr.Zero && isWindowSitNow) _snapCursorY = (int)cp.y;

            _dragStartTime = Time.unscaledTime;
            _canSitHold = false;
        }

        if (controller.isDragging)
        {
            if (!_canSitHold && _dragStartTime >= 0f && Time.unscaledTime - _dragStartTime >= minDragHoldSecondsToSit) _canSitHold = true;
        }
        else
        {
            _canSitHold = false;
            _dragStartTime = -1f;
        }

        if (_recentUnsnap)
        {
            if (!controller.isDragging) _recentUnsnap = false;
            else if (ComputeZoneDesktop(out _, out float py))
            {
                int vBand = Mathf.Max(unsnapVerticalBand, ScaledProbeRadiusI());
                if (Mathf.Abs(py - _lastSnapTopY) >= vBand) _recentUnsnap = false;
            }
        }

        if (snappedHWND != IntPtr.Zero)
        {
            bool handled = false;
            // Validate snapped window existence
            bool found = false;
            for(int i=0; i<cachedWindows.Count; i++) { if(cachedWindows[i].hwnd == snappedHWND) { found=true; break; }}
            
            if (!found || WindowManager.Instance.IsWindowMaximized(snappedHWND) || WindowManager.Instance.IsWindowFullscreen(snappedHWND)) 
            { 
                ClearSnapAndHide(); 
                handled = true; 
                BeginFall("what she sat on is gone", sat: true);
            }
            // Check visibility directly via X11
            if (!handled && !WindowManager.Instance.IsWindowVisible(snappedHWND, true)) { ClearSnapAndHide(); BeginFall("what she sat on isn't shown", sat: true); }
        }

        if (controller.isDragging)
        {
            // (not while she hides at a side edge)
            if (snappedHWND == IntPtr.Zero) { if (_canSitHold && DraggedPastSnapThreshold() && Hide is not { Peeking: true }) TrySnap(); }
            else if (!IsStillNearSnappedWindow()) { SetGuardZoneFromCurrent(); ClearSnapAndHide(true); }
            else FollowSnapped(true);
        }
        else if (!controller.isDragging && snappedHWND != IntPtr.Zero) FollowSnapped(false);
        
        if ((snappedHWND != IntPtr.Zero || isWindowSitNow) && animator.GetBool("isBigScreenAlarm"))
        {
            if (isWindowSitNow) animator.SetBool("isWindowSit", false);
            ClearSnapAndHide();
        }

        if (snappedHWND != IntPtr.Zero && _postSettleRecalib)
        {
            if (_postSettleFrames > 0) _postSettleFrames--;
            else
            {
                if (WindowManager.Instance.GetWindowRect(snappedHWND, out RectInt r))
                {
                    RECT tr = RECT.FromRect(r);
                    CalibrateSeatAnchorToDesktopY(tr.Top + seatOffsetPx);
                    if (ComputeSeatDesktop(out float px2, out _))
                    {
                        float w = Mathf.Max(1, tr.Right - tr.Left);
                        snapFraction = Mathf.Clamp01((px2 - tr.Left) / w);
                    }
                    _snapSmoothingActive = enableSnapSmoothing;
                    _snapVelX = _snapVelY = 0f;
                    _havePrevSnapRect = false;
                    PinToTarget(tr);
                }
                _postSettleRecalib = false;
            }
        }

        KeepLandingSeat();

        // once released and the sit animation has settled, the body part that pose rests on goes on the edge
        if (snappedHWND != IntPtr.Zero && !_postSettleRecalib && _seatSettleAt >= 0f && Time.unscaledTime >= _seatSettleAt &&
            !controller.isDragging && !animator.IsInTransition(0) && !LandingInSeat)
        {
            _seatSettleAt = -1f;
            SettleSeatOnPose();
        }
        wasDragging = controller.isDragging;
    }

    void LateUpdate()
    {
        bool ready = WindowManager.Instance != null && unityHWND != IntPtr.Zero && animator != null && controller != null;
        if (ready) HoldGrip();
        ApplyPoseBlend();
        if (ready) UpdatePush();
        UpdateOccluderQuadsFrameSync();
        if (ready) ApplySqueeze();
    }

    // --- switching the sit pose (the radial menu's button, or by herself: AvatarAutoMove) ---
    // The poses are the WindowSit blend tree's clips, some of them more than once (more likely to be picked at random).
    // A switch steps WindowSitIndex until another clip plays (a frame per step, while the old pose is held), then
    // blends from the old pose to the new one and settles the seat on it.
    sealed class PoseSwitch
    {
        public string From;
        public bool Random;
        public int Steps;
        public int StepFrame; // the frame of the last step: the animator plays it after this frame's Updates
    }

    PoseSwitch _poseSwitch;
    // the poses shown since the cycle of "next pose" started: next is one not shown yet
    readonly HashSet<string> _posesShown = new HashSet<string>();
    HumanPoseHandler _poseHandler;
    Avatar _poseHandlerAvatar;
    HumanPose _poseFrom, _poseNow;
    float _poseBlendStart = -1f; // < 0: no blend; infinity: holding the old pose
    const float PoseBlendSeconds = 0.6f;
    float _poseBlendSeconds = PoseBlendSeconds;

    /// <summary>She sits on a window, a bar or the screen's edge, and isn't being dragged.</summary>
    public bool IsSitting => snappedHWND != IntPtr.Zero && animator != null && controller != null && !controller.isDragging &&
                             animator.GetBool("isWindowSit");

    /// <summary>The handler of the avatar that is shown (null: none).</summary>
    public static AvatarWindowHandler Active
    {
        get
        {
            foreach (var h in FindObjectsByType<AvatarWindowHandler>(FindObjectsSortMode.None))
                if (h.isActiveAndEnabled && h.animator != null && h.animator.isActiveAndEnabled) return h;
            return null;
        }
    }

    /// <summary>
    /// Switches to another sit pose while she sits: the next one not shown yet, or with <paramref name="random"/> any
    /// other. False when she doesn't sit, or a switch is already on its way.
    /// </summary>
    public bool SwitchSitPose(bool random)
    {
        if (!IsSitting || _poseSwitch != null || SitPoseCount < 2 || animator.IsInTransition(0)) return false;
        string from = CurrentSitClip();
        if (from == null) return false;
        _poseSwitch = new PoseSwitch { From = from, Random = random };
        _posesShown.Add(from);
        BeginPoseBlend();
        StepSitPose();
        return true;
    }

    void StepSitPose()
    {
        int n = Mathf.Max(1, SitPoseCount);
        int current = Mathf.Clamp(Mathf.RoundToInt(animator.GetFloat(windowSitIndexParam)), 0, n - 1);
        // (only the poses that are on for this model)
        var on = AnimationPrefs.OnIndices(AnimationPrefs.Animations.sitPoses, n);
        int next;
        if (_poseSwitch.Random)
        {
            var others = on.FindAll(i => i != current);
            next = others.Count > 0 ? others[UnityEngine.Random.Range(0, others.Count)] : current;
        }
        else
        {
            next = on.Find(i => i > current);
            if (next <= current) next = on[0];
        }
        animator.SetFloat(windowSitIndexParam, next);
        _poseSwitch.Steps++;
        _poseSwitch.StepFrame = Time.frameCount;
    }

    /// <summary>Once the animator has played the last step: another step, or the new pose.</summary>
    void UpdatePoseSwitch()
    {
        if (_poseSwitch == null) return;
        if (!IsSitting)
        {
            _poseSwitch = null;
            _poseBlendStart = -1f;
            return;
        }
        // (the step isn't played yet: e.g. the radial menu's click came before this Update in the same frame)
        if (Time.frameCount <= _poseSwitch.StepFrame) return;
        int n = Mathf.Max(1, SitPoseCount);
        string clip = CurrentSitClip();
        bool other = clip != null && clip != _poseSwitch.From;
        if (!_poseSwitch.Random && other && _posesShown.Contains(clip))
        {
            // all of them shown (a whole round without a new one): start the cycle again
            if (_poseSwitch.Steps >= n)
            {
                _posesShown.Clear();
                _posesShown.Add(_poseSwitch.From);
            }
            else other = false;
        }
        if (!other && _poseSwitch.Steps < 3 * n)
        {
            StepSitPose();
            return;
        }
        if (clip != null) _posesShown.Add(clip);
        SitDebug($"pose switched: {_poseSwitch.From} -> {clip} (index {animator.GetFloat(windowSitIndexParam):F0})", false);
        _poseSwitch = null;
        // blend to it, then put what it rests on on the edge
        if (!float.IsInfinity(_poseBlendStart)) _poseBlendStart = -1f;
        else _poseBlendStart = Time.unscaledTime;
        _seatSettleAt = Time.unscaledTime + Mathf.Max(seatSettleSeconds, PoseBlendSeconds + 0.2f);
    }

    /// <summary>Her pose is blending into another one.</summary>
    public bool Blending => _poseBlendStart >= 0f;

    void BeginPoseBlend()
    {
        if (!animator.isHuman || animator.avatar == null) return;
        if (_poseHandler == null || _poseHandlerAvatar != animator.avatar)
        {
            _poseHandler?.Dispose();
            _poseHandler = new HumanPoseHandler(animator.avatar, animator.transform);
            _poseHandlerAvatar = animator.avatar;
        }
        _poseHandler.GetHumanPose(ref _poseFrom);
        _poseBlendStart = float.PositiveInfinity;
        _poseBlendSeconds = PoseBlendSeconds;
    }

    /// <summary>
    /// The animation is about to change at once (another clip of a blend tree): she goes over to it from the pose she
    /// has now, in <paramref name="seconds"/>.
    /// </summary>
    public void BlendFromPose(float seconds)
    {
        if (_poseSwitch != null || animator == null) return;
        BeginPoseBlend();
        if (float.IsInfinity(_poseBlendStart)) _poseBlendStart = Time.unscaledTime;
        _poseBlendSeconds = Mathf.Max(0.05f, seconds);
    }

    /// <summary>After the animator: her pose between the old pose and the animator's (a crossfade the blend tree can't do).</summary>
    void ApplyPoseBlend()
    {
        if (_poseBlendStart < 0f || _poseHandler == null || _poseHandlerAvatar != animator.avatar) { _poseBlendStart = -1f; return; }
        float t = float.IsInfinity(_poseBlendStart) ? 0f : (Time.unscaledTime - _poseBlendStart) / _poseBlendSeconds;
        if (t >= 1f) { _poseBlendStart = -1f; return; }
        t = t * t * (3f - 2f * t);
        _poseHandler.GetHumanPose(ref _poseNow);
        _poseNow.bodyPosition = Vector3.Lerp(_poseFrom.bodyPosition, _poseNow.bodyPosition, t);
        _poseNow.bodyRotation = Quaternion.Slerp(_poseFrom.bodyRotation, _poseNow.bodyRotation, t);
        int muscles = Mathf.Min(_poseNow.muscles.Length, _poseFrom.muscles.Length);
        for (int i = 0; i < muscles; i++) _poseNow.muscles[i] = Mathf.Lerp(_poseFrom.muscles[i], _poseNow.muscles[i], t);
        _poseHandler.SetHumanPose(ref _poseNow);
    }

    bool DraggedPastSnapThreshold()
    {
        var cp = WindowManager.Instance.GetMousePosition();
        return Mathf.Abs(cp.x - _dragStartCursorX) >= minDragPixelsToSnap || Mathf.Abs(cp.y - _dragStartCursorY) >= minDragPixelsToSnap;
    }

    void SetGuardZoneFromCurrent()
    {
        if (!useGuardZone) return;
        if (ComputeZoneDesktop(out float gx, out float gy))
        {
            _guardCenterDesktop = new Vector2(gx, gy);
            _guardZoneActive = true;
            float r = ScaledGuardRadiusF();
            _guardRadiusSq = r * r;
        }
    }

    float ScaleFactor() => boneHips != null ? boneHips.lossyScale.magnitude : Mathf.Max(0.0001f, transform.lossyScale.magnitude);
    int ScaledProbeRadiusI() => Mathf.Max(1, Mathf.RoundToInt(probeRadiusPx * ScaleFactor()));
    float ScaledProbeRadiusF() => probeRadiusPx * ScaleFactor();
    float ScaledGuardRadiusF() => probeGuardPx * ScaleFactor();
    Vector3 GetHipWorld() => boneHips != null ? boneHips.position : transform.position;
    bool ComputeZoneDesktop(out float px, out float py) => ComputeDesktopFromWorld(GetProbeWorld(), out px, out py);
    bool ComputeSeatDesktop(out float px, out float py) => ComputeDesktopFromWorld(GetSeatWorldCurrent(), out px, out py);

    /// <summary>
    /// Her window as this frame will show it. While it grows or shrinks (<see cref="WindowRoom"/>), the camera has the new
    /// height a frame or two before the layer surface does: its bottom stays in place (but for the room below), so the new top is known already.
    /// </summary>
    bool DrawnWindowRect(out RectInt rect)
    {
        if (!WindowManager.Instance.GetWindowRect(unityHWND, out rect)) return false;
        if (APIs.Wayland.WaylandLayerHost.Active && targetCamera != null && rect.width == targetCamera.pixelWidth && rect.height != targetCamera.pixelHeight)
        {
            rect.y += rect.height - targetCamera.pixelHeight + WindowRoom.Below - WindowRoom.BelowBefore;
            rect.height = targetCamera.pixelHeight;
        }
        return true;
    }

    bool ComputeDesktopFromWorld(Vector3 wp, out float px, out float py)
    {
        px = py = 0f;
        if (targetCamera == null) return false;
        
        // On X11, Unity Window Client Rect is basically the window rect (decorations are handled by WM)
        // But for screen mapping, we need the window's position on screen.
        if (!DrawnWindowRect(out RectInt uRect)) return false;
        
        RECT uCli = RECT.FromRect(uRect);
        _haveUnityCli = true; _lastUnityCli = uCli;
        
        Vector3 sp = targetCamera.WorldToScreenPoint(wp);
        if (sp.z < 0.01f) return false;
        
        // Unity Screen Space: 0,0 is Bottom-Left.
        // X11 Desktop Space: 0,0 is Top-Left.
        
        float clientW = Mathf.Max(1f, uRect.width);
        float clientH = Mathf.Max(1f, uRect.height);
        
        // X coord: Unity Screen X + Window Left
        px = uCli.Left + Mathf.Clamp(sp.x, 0, targetCamera.pixelWidth) * (clientW / Mathf.Max(1, targetCamera.pixelWidth));
        
        // Y coord: Invert Unity Y, add to Window Top
        // sp.y is from bottom. (Height - sp.y) is from top.
        float yFromTop = targetCamera.pixelHeight - Mathf.Clamp(sp.y, 0, targetCamera.pixelHeight);
        py = uCli.Top + yFromTop * (clientH / Mathf.Max(1, targetCamera.pixelHeight));
        
        return true;
    }

    void CacheRigRefs()
    {
        if (animator != null && animator.isHuman)
        {
            boneHips = animator.GetBoneTransform(HumanBodyBones.Hips);
            boneLUL = animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg);
            boneRUL = animator.GetBoneTransform(HumanBodyBones.RightUpperLeg);
            boneLFoot = animator.GetBoneTransform(HumanBodyBones.LeftFoot);
            boneRFoot = animator.GetBoneTransform(HumanBodyBones.RightFoot);
            boneHead = animator.GetBoneTransform(HumanBodyBones.Head);
        }
        if (!_skinnedCached)
        {
            skinned = GetComponentsInChildren<SkinnedMeshRenderer>(true);
            _skinnedCached = true;
        }
    }
    
    // Simplification for Linux: We trust WindowManager's visible list and Type check.
    bool IsSameProcessWindow(IntPtr hWnd)
    {
        int pid = WindowManager.Instance.GetWindowPid(hWnd);
        return pid == _currentPid;
    }

    void ClearSnapAndHide(bool fromUnsnap = false)
    {
        if (_sitDebug && snappedHWND != IntPtr.Zero)
            SitDebug($"stands up ({(fromUnsnap ? "dragged away" : "called from " + new System.Diagnostics.StackFrame(1).GetMethod()?.Name)})", false);
        _havePrevSnapRect = false;
        _snapSmoothingActive = false;
        _snapVelX = _snapVelY = 0f;
        if (controller != null && controller.isDragging) _recentUnsnap = true;
        if (fromUnsnap) _unsnapCooldownUntil = Time.unscaledTime + Mathf.Max(0f, unsnapCooldownSeconds);
        snappedHWND = IntPtr.Zero;
        seatCalibrated = false;
        _seatSettleAt = -1f;
        SetStuckAboveSnapped(false);
        if (animator != null) { animator.SetBool("isWindowSit", false); animator.SetBool("isTaskbarSit", false); }
        SetTargetQuadActive(false); SetOtherQuadsActive(0);
        _guard = _latch = 0;
        activeOccluders.Clear();
    }

    void UpdateCachedWindows()
    {
        // Get Z-ordered list (bottom to top usually in X11 stacking lists)
        _currentStackingList = WindowManager.Instance.GetClientStackingList(); 
        FillWindows(cachedWindows, _currentStackingList);
    }

    /// <summary>The windows of <paramref name="stacking"/> one can sit on, and the bars, in that order.</summary>
    void FillWindows(List<WindowEntry> into, List<IntPtr> stacking)
    {
        into.Clear();
        // We will store them in order so we can check occlusion later
        foreach(var hWnd in stacking)
        {
            if (hWnd == unityHWND) continue;
            if (!WindowManager.Instance.GetWindowRect(hWnd, out RectInt r)) continue;
            if (!WindowManager.Instance.IsWindowVisible(hWnd, !SaveLoadHandler.Instance.data.isTopmost)) continue;
            
            if (IsSameProcessWindow(hWnd)) continue;

            bool isDock = WindowManager.Instance.IsDock(hWnd);
            // On Linux "Taskbar" is usually a Dock type window
            if (isDock) 
            { 
                into.Add(new WindowEntry { hwnd = hWnd, rect = RECT.FromRect(r), isTaskbar = true }); 
                continue; 
            }

            if (!IsSitEligibleWindow(hWnd, r)) continue;
            
            into.Add(new WindowEntry { hwnd = hWnd, rect = RECT.FromRect(r), isTaskbar = false });
        }
    }

    void RebuildActiveOccluders()
    {
        activeOccluders.Clear();
        for (int i = 0; i < cachedWindows.Count && activeOccluders.Count < maxOtherQuads; i++)
        {
            var w = cachedWindows[i];
            if (w.hwnd == unityHWND || w.hwnd == snappedHWND || IsSameProcessWindow(w.hwnd)) continue;
            
            // X11 Occlusion Check: Is 'w' above 'snappedHWND'?
            if (!(w.isTaskbar || IsAboveInZOrder(w.hwnd, snappedHWND))) continue;
            
            activeOccluders.Add(w);
        }
    }

    bool IsSitEligibleWindow(IntPtr hWnd, RectInt r)
    {
        if (r.width < 200 || r.height < 60) return false;
        
        // Filter out Desktop windows (wallpapers)
        if (WindowManager.Instance.IsDesktop(hWnd)) return false;
        
        string cls = WindowManager.Instance.GetClassName(hWnd);
        if (string.IsNullOrEmpty(cls)) return false;

        // Common Linux desktop component classes to ignore
        if (cls == "conky" || cls == "plank" || cls.Contains("panel")) return false;

        return true;
    }

    // MATEENGINE_LAYER_DEBUG=1: why the avatar does or doesn't sit down
    static readonly bool _sitDebug = APIs.Wayland.WaylandLayerHost.DebugLog;
    float _nextSitDebug;
    void SitDebug(string message, bool throttled = true)
    {
        if (!_sitDebug) return;
        if (throttled)
        {
            if (Time.unscaledTime < _nextSitDebug) return;
            _nextSitDebug = Time.unscaledTime + 0.25f;
        }
        APIs.Wayland.WaylandLayerHost.Log("[sit] " + message);
    }

    void TrySnap()
    {
        if (Time.unscaledTime < _unsnapCooldownUntil) { SitDebug("cooldown"); return; }
        if (IsSitBlocked()) { SitDebug("blocked by animator"); return; }
        
        if (useGuardZone && _guardZoneActive && ComputeZoneDesktop(out float gx, out float gy))
        {
            float dx = gx - _guardCenterDesktop.x;
            float dy = gy - _guardCenterDesktop.y;
            if (dx * dx + dy * dy < _guardRadiusSq) { SitDebug($"inside the guard zone around {_guardCenterDesktop}"); return; }
            _guardZoneActive = false;
        }

        if (!ComputeZoneDesktop(out float px, out float py)) { SitDebug("no probe point"); return; }
        
        if (_recentUnsnap)
        {
            int vBlock = Mathf.Max(unsnapVerticalBand, ScaledProbeRadiusI());
            if (Mathf.Abs(py - _lastSnapTopY) < vBlock) { SitDebug($"just left a window at y {_lastSnapTopY}"); return; }
        }

        if (_sitDebug)
        {
            var near = new System.Text.StringBuilder();
            for (int i = cachedWindows.Count - 1; i >= 0; i--)
            {
                var w = cachedWindows[i];
                if (w.rect.Left <= px && px <= w.rect.Right && Mathf.Abs(py - w.rect.Top) < 400)
                    near.Append($" [{WindowManager.Instance.GetClassName(w.hwnd)} top {w.rect.Top} x {w.rect.Left}..{w.rect.Right}{(IsOccludedByHigherWindowsAtPoint(w.hwnd, Mathf.RoundToInt(px), Mathf.RoundToInt(py)) ? " occluded" : "")}]");
            }
            SitDebug($"probe {px:F0},{py:F0} radius {ScaledProbeRadiusF():F0}, windows near:{near}");
        }

        int spr = ScaledProbeRadiusI();
        float sprF = spr;

        // Iterate Cached Windows (which are sorted by stacking order roughly)
        // Ideally we want to snap to the TOP most window under cursor.
        // GetClientStackingList returns Bottom -> Top.
        // So we iterate cachedWindows backwards (if it was populated from StackingList directly)
        
        for (int i = cachedWindows.Count - 1; i >= 0; i--)
        {
            var win = cachedWindows[i];
            if (win.hwnd == unityHWND) continue;
            
            int left = win.rect.Left, right = win.rect.Right, top = win.rect.Top;
            
            if (!(px >= left && px <= right)) continue;
            if (Mathf.Abs(py - top) > sprF) continue;
            
            if (IsSameProcessWindow(win.hwnd)) continue;
            
            // Occlusion Check on cursor point
            if (IsOccludedByHigherWindowsAtPoint(win.hwnd, Mathf.RoundToInt(px), Mathf.RoundToInt(py))) continue;

            SnapTo(win);
            return;
        }
    }

    /// <summary>
    /// Sits down on <paramref name="win"/>: the body point at its top edge now (the probe, near the edge) becomes the
    /// seat, and the sit animation starts; once it has settled, the pose's contact is put on the edge.
    /// </summary>
    void SnapTo(WindowEntry win)
    {
        int left = win.rect.Left, right = win.rect.Right, top = win.rect.Top;
        SitDebug($"sits on {WindowManager.Instance.GetClassName(win.hwnd)} (top {top})", false);
        lastDesktopPosition = WindowManager.Instance.GetWindowPosition();
        snappedHWND = win.hwnd;
        _guardZoneActive = false;

        animator.SetBool("isWindowSit", true);
        // "taskbar sit" leaves only "jump off" in the radial menu (Windows' taskbar). Here docks are bars and the
        // screen's bottom edge, where the avatar is used like on a window: keep the whole menu
        animator.SetBool("isTaskbarSit", false);
        animator.Update(0f);
        CalibrateSeatAnchorToDesktopY(top + seatOffsetPx);

        _postSettleFrames = 1; _postSettleRecalib = true;
        _seatSettleAt = Time.unscaledTime + seatSettleSeconds;
        _occluderDepthFromHips = 0f;

        if (ComputeSeatDesktop(out float px2, out _))
        {
            float w = Mathf.Max(1, right - left);
            snapFraction = Mathf.Clamp01((px2 - left) / w);
        }

        _lastSnapTopY = top;
        _recentUnsnap = false;
        SetStuckAboveSnapped(true);

        var cp = WindowManager.Instance.GetMousePosition();
        _snapCursorY = (int)cp.y;
        
        _guard = Mathf.Max(1, snapGuardFrames);
        _latch = Mathf.Max(1, snapLatchFrames);

        _snapSmoothingActive = enableSnapSmoothing;
        _snapVelX = _snapVelY = 0f;
        _havePrevSnapRect = false;

        RebuildActiveOccluders(); 
        UpdateOccluderQuadsFrameSync();
        
        if (WindowManager.Instance.GetWindowRect(win.hwnd, out RectInt tr)) PinToTarget(RECT.FromRect(tr)); 
        else PinToTarget(win.rect);
    }

    void CancelSnapSmoothingIfTargetMoved(RECT tr)
    {
        if (!_havePrevSnapRect) { _prevSnapRect = tr; _havePrevSnapRect = true; return; }
        if (tr.Left != _prevSnapRect.Left || tr.Top != _prevSnapRect.Top || tr.Right != _prevSnapRect.Right || tr.Bottom != _prevSnapRect.Bottom)
        {
            _snapSmoothingActive = false; _snapVelX = _snapVelY = 0f;
        }
        _prevSnapRect = tr;
    }

    bool CalibrateSeatAnchorToDesktopY(float targetDesktopY)
    {
        if (targetCamera == null || !WindowManager.Instance.GetWindowRect(unityHWND, out RectInt uRect)) return false;
        RECT uCli = RECT.FromRect(uRect);

        Matrix4x4 inv = transform.worldToLocalMatrix;
        float yMinW = float.PositiveInfinity, yMaxW = float.NegativeInfinity;

        if (animator != null && animator.isHuman)
        {
            if (boneHead != null) { var p = boneHead.position.y; if (p < yMinW) yMinW = p; if (p > yMaxW) yMaxW = p; }
            if (boneHips != null) { var p = boneHips.position.y; if (p < yMinW) yMinW = p; if (p > yMaxW) yMaxW = p; }
            if (boneLUL != null) { var p = boneLUL.position.y; if (p < yMinW) yMinW = p; if (p > yMaxW) yMaxW = p; }
            if (boneRUL != null) { var p = boneRUL.position.y; if (p < yMinW) yMinW = p; if (p > yMaxW) yMaxW = p; }
            if (boneLFoot != null) { var p = boneLFoot.position.y; if (p < yMinW) yMinW = p; if (p > yMaxW) yMaxW = p; }
            if (boneRFoot != null) { var p = boneRFoot.position.y; if (p < yMinW) yMinW = p; if (p > yMaxW) yMaxW = p; }
        }
        float low, high;
        if (float.IsInfinity(yMinW) || float.IsInfinity(yMaxW))
        {
            Bounds lb = WorldBoundsToRootLocal(GetCombinedWorldBounds());
            float h = Mathf.Max(0.0001f, lb.size.y);
            low = lb.min.y - 0.5f * h - 0.25f;
            high = lb.max.y + 0.5f * h + 0.25f;
            boundsMinSnapLocal = lb.min;
            boundsSizeSnapLocal = lb.size;
        }
        else
        {
            Vector3 lmin = inv.MultiplyPoint3x4(new Vector3(transform.position.x, yMinW, transform.position.z));
            Vector3 lmax = inv.MultiplyPoint3x4(new Vector3(transform.position.x, yMaxW, transform.position.z));
            float ymin = Mathf.Min(lmin.y, lmax.y), ymax = Mathf.Max(lmin.y, lmax.y);
            float pad = Mathf.Max(0.05f, (ymax - ymin) * 0.2f);
            low = ymin - pad; high = ymax + pad;
            Bounds worldB = GetCombinedWorldBounds();
            Bounds localB = WorldBoundsToRootLocal(worldB);
            boundsMinSnapLocal = localB.min;
            boundsSizeSnapLocal = localB.size;
        }
        Vector3 guessL = transform.worldToLocalMatrix.MultiplyPoint3x4(SeatWorldGuess());
        float bestY = guessL.y, bestErr = float.MaxValue;

        for (int i = 0; i < 20; i++)
        {
            float mid = 0.5f * (low + high);
            Vector3 lp = new Vector3(guessL.x, mid, guessL.z);
            Vector3 sp = targetCamera.WorldToScreenPoint(transform.localToWorldMatrix.MultiplyPoint3x4(lp));
            if (sp.z < 0.01f) break;
            
            float clientH = Mathf.Max(1f, uCli.Bottom - uCli.Top);
            float py = uCli.Top + (targetCamera.pixelHeight - Mathf.Clamp(sp.y, 0, targetCamera.pixelHeight)) * (clientH / Mathf.Max(1, targetCamera.pixelHeight));
            
            float err = py - targetDesktopY;
            if (Mathf.Abs(err) < Mathf.Abs(bestErr)) { bestErr = err; bestY = mid; }
            // higher in the model is higher on screen (smaller desktop Y): below the target means search higher
            if (err > 0f) low = mid; else high = mid;
        }
        seatLocalAtSnap = new Vector3(guessL.x, bestY, guessL.z);
        float denom = Mathf.Max(0.0001f, boundsSizeSnapLocal.y);
        seatNormY = Mathf.Clamp01((bestY - boundsMinSnapLocal.y) / denom);
        seatCalibrated = true;
        return true;
    }

    // --- where each sit animation rests ---
    // At the snap, the seat is whatever point of the body is at the edge at that moment (anywhere within the probe
    // radius), and the sit animation then moves the body relative to it: how deep the avatar sat depended on the
    // drag and on the model. Once the animation has settled, the lowest point of the body part that pose rests on
    // (seat, belly, folded legs...) is put on the edge instead, measured on the skinned mesh so the model's own
    // shape (a puffy dress, thick thighs) counts. windowSitYOffset still shifts it.
    [Header("Seat Per Sit Animation")]
    [Tooltip("Seconds after sitting down (and being released) until the sit animation has settled")]
    public float seatSettleSeconds = 0.5f;
    float _seatSettleAt = -1f;

    // what leaning touches the window with (AvatarWindowHandler.Lean.cs); not her forearms: they are in front of her
    static readonly HumanBodyBones[] LeanContact =
    {
        HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.LeftShoulder, HumanBodyBones.RightShoulder,
        HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm,
    };

    enum SeatContact { Pelvis, Torso, Thighs, Shins, Feet, Arms }

    static readonly HumanBodyBones[][] _contactBones =
    {
        new[] { HumanBodyBones.Hips },
        new[] { HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest },
        new[] { HumanBodyBones.LeftUpperLeg, HumanBodyBones.RightUpperLeg },
        new[] { HumanBodyBones.LeftLowerLeg, HumanBodyBones.RightLowerLeg },
        new[] { HumanBodyBones.LeftFoot, HumanBodyBones.RightFoot, HumanBodyBones.LeftToes, HumanBodyBones.RightToes },
        new[] { HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm, HumanBodyBones.LeftHand, HumanBodyBones.RightHand },
    };

    /// <summary>
    /// How a window sit animation rests on the window: the lowest point of <see cref="Contact"/> goes on the edge,
    /// and the window's front face (what is behind it and inside the window is hidden) is at the front, or with
    /// <see cref="FaceBehind"/> at the back, of <see cref="Face"/>.
    /// </summary>
    sealed class SeatRule
    {
        public SeatContact[] Contact;
        public SeatContact[] Face;
        public bool FaceBehind;
    }

    // per clip of the WindowSit blend tree; other clips (e.g. from mods) keep the seat taken at the snap
    static readonly Dictionary<string, SeatRule> _seatRuleByClip = BuildSeatRules();

    /// <summary>A clip of the WindowSit blend tree (the catalog's; by its name for others, e.g. from mods).</summary>
    static bool IsSitClip(string name) =>
        name.Contains("SIT") || name.Contains("LAY") || AnimationPrefs.Animations.sitPoses.Exists(e => e.clip == name);

    static Dictionary<string, SeatRule> BuildSeatRules()
    {
        // sitting with the legs hanging down (or crossed, or raised to the side): on the seat; the edge is under the
        // knees, so the face is behind the shins and what hangs in front stays visible
        var sitting = new SeatRule { Contact = new[] { SeatContact.Pelvis }, Face = new[] { SeatContact.Shins }, FaceBehind = true };
        // lying on the side, propped on an arm: on the legs and that arm
        var side = new[] { SeatContact.Shins, SeatContact.Feet, SeatContact.Arms };
        // cross-legged: on the seat and the folded legs
        var crossLegged = new[] { SeatContact.Pelvis, SeatContact.Thighs, SeatContact.Shins, SeatContact.Feet };
        // lying on the belly, legs up: on the thighs and the forearms
        var belly = new[] { SeatContact.Thighs, SeatContact.Arms };
        // stretched out flat (on the side, or reclined with the legs along the edge): on whatever is lowest
        var flat = new[] { SeatContact.Torso, SeatContact.Thighs, SeatContact.Shins, SeatContact.Feet, SeatContact.Arms };
        // reclined, legs stretched along the edge (the feet may hang over): on the seat and the legs
        var legsAlong = new[] { SeatContact.Pelvis, SeatContact.Thighs, SeatContact.Shins };
        return new Dictionary<string, SeatRule>
        {
            { "PET_SIT_01", sitting },
            { "PET_SIT_02", sitting },
            { "PET_SIT_03", sitting },
            { "PET_SIT_05", sitting },
            { "PET_SIT_06", new SeatRule { Contact = side, Face = side } },
            { "PET_SIT_07", new SeatRule { Contact = crossLegged, Face = crossLegged } },
            { "BETA_PET_WINDOW_LAY", new SeatRule { Contact = belly, Face = belly } },
            // the upstream poses AddMoveStates adds
            { "PET_SIT_04", sitting },
            { "PET_SIT_SMOOTHIE_01", sitting },
            { "sit 1", sitting },
            { "WINDOW_LAY_10", sitting },
            { "WINDOW_LAY_9", new SeatRule { Contact = legsAlong, Face = legsAlong } },
            { "BETA_PET_WINDOW_LAY_2", new SeatRule { Contact = flat, Face = flat } },
            { "BETA_PET_WINDOW_LAY_3", new SeatRule { Contact = crossLegged, Face = crossLegged } },
            { "BETA_PET_WINDOW_LAY_4", new SeatRule { Contact = crossLegged, Face = crossLegged } },
            { "suwari1", sitting },
            { "suwari3", new SeatRule { Contact = flat, Face = flat } },
            { "WINDOW_LAY_8", new SeatRule { Contact = flat, Face = flat } },
        };
    }

    // MATEENGINE_SIT_POSE=<index>: always use that window sit animation (for checking how each one sits)
    static readonly int _sitPoseOverride =
        int.TryParse(Environment.GetEnvironmentVariable("MATEENGINE_SIT_POSE"), out var pose) ? pose : -1;

    float PickSitPose()
    {
        if (_sitPoseOverride >= 0) return _sitPoseOverride;
        // one of the poses that are on for this model (Settings > Animations)
        var on = AnimationPrefs.OnIndices(AnimationPrefs.Animations.sitPoses, SitPoseCount);
        return on[UnityEngine.Random.Range(0, on.Count)];
    }

    /// <summary>The window the avatar sits on (zero when it doesn't).</summary>
    public IntPtr SnappedWindow => snappedHWND;

    /// <summary>The window sit clip playing with the most weight (null when not sitting).</summary>
    public string SitClipName => animator != null && snappedHWND != IntPtr.Zero ? CurrentSitClip() : null;

    /// <summary>The window sit clip playing with the most weight.</summary>
    string CurrentSitClip()
    {
        string best = null;
        float bestWeight = 0f;
        for (int layer = 0; layer < animator.layerCount; layer++)
        {
            float layerWeight = layer == 0 ? 1f : animator.GetLayerWeight(layer);
            foreach (var info in animator.GetCurrentAnimatorClipInfo(layer))
            {
                if (info.clip == null) continue;
                string name = info.clip.name;
                if (!IsSitClip(name)) continue;
                float weight = info.weight * layerWeight;
                if (weight > bestWeight) { bestWeight = weight; best = name; }
            }
        }
        return best;
    }

    readonly List<Vector3> _meshVertices = new List<Vector3>();

    /// <summary>Desktop Y of the lowest point on screen of the mesh skinned (mostly) to these body parts.</summary>
    bool LowestContactDesktopY(SeatContact[] parts, out float desktopY) => LowestContactDesktopY(parts, out desktopY, out _);

    bool LowestContactDesktopY(SeatContact[] parts, out float desktopY, out float frontDepth) =>
        LowestContactDesktopY(parts, out desktopY, out frontDepth, out _);

    /// <param name="frontDepth">camera distance of the parts' point nearest to the camera</param>
    /// <param name="backDepth">camera distance of the parts' point furthest from the camera</param>
    bool LowestContactDesktopY(SeatContact[] parts, out float desktopY, out float frontDepth, out float backDepth)
    {
        bool found = ContactExtent(parts.SelectMany(p => _contactBones[(int)p]), out var extent);
        desktopY = extent.Bottom;
        frontDepth = extent.Front;
        backDepth = extent.Back;
        return found;
    }

    /// <summary>Where a part of her mesh is on screen: desktop px, and distances from the camera.</summary>
    struct Extent { public float Left, Right, Bottom, Front, Back; }

    /// <summary>How far the mesh skinned (mostly) to these bones reaches.</summary>
    bool ContactExtent(IEnumerable<HumanBodyBones> humanBones, out Extent extent)
    {
        extent = new Extent { Front = float.PositiveInfinity, Back = float.NegativeInfinity };
        if (targetCamera == null || animator == null || !animator.isHuman) return false;
        if (!WindowManager.Instance.GetWindowRect(unityHWND, out RectInt uRect)) return false;
        var bones = new HashSet<Transform>();
        foreach (var hb in humanBones)
        {
            var t = animator.GetBoneTransform(hb);
            if (t != null) bones.Add(t);
        }
        if (bones.Count == 0) return false;
        var pmx = animator.GetComponent<PmxRig>();
        if (!_skinnedCached || skinned == null) { skinned = GetComponentsInChildren<SkinnedMeshRenderer>(true); _skinnedCached = true; }

        float lowestScreenY = float.PositiveInfinity, leftScreenX = float.PositiveInfinity, rightScreenX = float.NegativeInfinity;
        foreach (var smr in skinned)
        {
            if (smr == null || !smr.enabled || !smr.gameObject.activeInHierarchy) continue;
            var mesh = smr.sharedMesh;
            var smrBones = smr.bones;
            if (mesh == null || !mesh.isReadable || smrBones == null || smrBones.Length == 0) continue;
            bool[] wanted = null;
            for (int i = 0; i < smrBones.Length; i++)
                if (smrBones[i] != null && bones.Contains(PmxRig.AvatarBone(pmx, smrBones[i]))) { wanted ??= new bool[smrBones.Length]; wanted[i] = true; }
            if (wanted == null) continue;
            var weights = mesh.boneWeights;
            var bindposes = mesh.bindposes;
            if (weights == null || weights.Length == 0 || bindposes == null || bindposes.Length < smrBones.Length) continue;
            // skin the vertices here (linear blend skinning with the current bone poses), straight to world space
            var skin = new Matrix4x4[smrBones.Length];
            for (int i = 0; i < smrBones.Length; i++)
                skin[i] = smrBones[i] != null ? smrBones[i].localToWorldMatrix * bindposes[i] : Matrix4x4.zero;
            // (an MMD model's copies of leg bones only get their pose at the end of the frame)
            if (pmx != null)
                for (int i = 0; i < smrBones.Length; i++)
                {
                    int of = Array.IndexOf(smrBones, PmxRig.AvatarBone(pmx, smrBones[i]));
                    if (of >= 0 && of != i) skin[i] = smrBones[of].localToWorldMatrix * bindposes[of];
                }
            mesh.GetVertices(_meshVertices);
            int n = Mathf.Min(_meshVertices.Count, weights.Length);
            for (int v = 0; v < n; v++)
            {
                // the bone with the most weight (glTF doesn't sort them)
                var w = weights[v];
                int b = w.boneIndex0; float bw = w.weight0;
                if (w.weight1 > bw) { b = w.boneIndex1; bw = w.weight1; }
                if (w.weight2 > bw) { b = w.boneIndex2; bw = w.weight2; }
                if (w.weight3 > bw) { b = w.boneIndex3; }
                if (b < 0 || b >= wanted.Length || !wanted[b]) continue;
                Vector3 local = _meshVertices[v];
                Vector3 world = skin[w.boneIndex0].MultiplyPoint3x4(local) * w.weight0;
                if (w.weight1 > 0f) world += skin[w.boneIndex1].MultiplyPoint3x4(local) * w.weight1;
                if (w.weight2 > 0f) world += skin[w.boneIndex2].MultiplyPoint3x4(local) * w.weight2;
                if (w.weight3 > 0f) world += skin[w.boneIndex3].MultiplyPoint3x4(local) * w.weight3;
                float total = w.weight0 + w.weight1 + w.weight2 + w.weight3;
                if (total > 0.0001f && Mathf.Abs(total - 1f) > 0.001f) world /= total;
                Vector3 sp = targetCamera.WorldToScreenPoint(world);
                if (sp.z < 0.01f) continue;
                if (sp.y < lowestScreenY) lowestScreenY = sp.y;
                if (sp.x < leftScreenX) leftScreenX = sp.x;
                if (sp.x > rightScreenX) rightScreenX = sp.x;
                if (sp.z < extent.Front) extent.Front = sp.z;
                if (sp.z > extent.Back) extent.Back = sp.z;
            }
        }
        if (float.IsPositiveInfinity(lowestScreenY)) return false;
        float clientH = Mathf.Max(1f, uRect.height);
        extent.Bottom = uRect.y + (targetCamera.pixelHeight - lowestScreenY) * (clientH / Mathf.Max(1, targetCamera.pixelHeight));
        float perPixel = Mathf.Max(1f, uRect.width) / Mathf.Max(1, targetCamera.pixelWidth);
        extent.Left = uRect.x + leftScreenX * perPixel;
        extent.Right = uRect.x + rightScreenX * perPixel;
        return true;
    }

    void SettleSeatOnPose()
    {
        if (!WindowManager.Instance.GetWindowRect(snappedHWND, out RectInt r)) return;
        RECT tr = RECT.FromRect(r);
        string clip = CurrentSitClip();

        if (_sitDebug)
        {
            var parts = new System.Text.StringBuilder();
            foreach (SeatContact part in Enum.GetValues(typeof(SeatContact)))
                if (LowestContactDesktopY(new[] { part }, out float y)) parts.Append($" {part} {y - tr.Top:+0;-0}");
            float height = 0f;
            if (boneHead != null && boneLFoot != null && ComputeDesktopFromWorld(boneHead.position, out _, out float hy) &&
                ComputeDesktopFromWorld(boneLFoot.position, out _, out float fy)) height = Mathf.Abs(fy - hy);
            float hipsBone = boneHips != null && ComputeDesktopFromWorld(boneHips.position, out _, out float hb) ? hb - tr.Top : float.NaN;
            SitDebug($"pose {clip ?? "?"} (index {animator.GetFloat(windowSitIndexParam):F0}), lowest points below the edge in px:{parts} (hips bone {hipsBone:+0;-0}, head to foot {height:F0} px)", false);
        }

        if (clip == null || !_seatRuleByClip.TryGetValue(clip, out var rule)) return;
        var contact = rule.Contact;
        if (!LowestContactDesktopY(contact, out float contactY)) return;
        if (boneHips != null && LowestContactDesktopY(rule.Face, out _, out float faceFront, out float faceBack))
            _occluderDepthFromHips = (rule.FaceBehind ? faceBack : faceFront) - targetCamera.WorldToScreenPoint(boneHips.position).z;
        // the point now at the contact's height becomes the seat, which PinToTarget keeps on the edge
        CalibrateSeatAnchorToDesktopY(contactY);
        if (ComputeSeatDesktop(out float px, out _))
            snapFraction = Mathf.Clamp01((px - tr.Left) / (float)Mathf.Max(1, tr.Right - tr.Left));
        SitDebug($"{clip} rests on {string.Join("+", contact)}: moving {tr.Top + seatOffsetPx - contactY:+0;-0} px", false);
        _snapSmoothingActive = enableSnapSmoothing;
        _snapVelX = _snapVelY = 0f;
        _havePrevSnapRect = false;
    }

    void FollowSnapped(bool dragging)
    {
        if (snappedHWND == IntPtr.Zero || !WindowManager.Instance.GetWindowRect(snappedHWND, out RectInt r))
        {
            // (closed: noticed here before the window list, which is refreshed less often)
            bool sat = snappedHWND != IntPtr.Zero;
            ClearSnapAndHide();
            if (sat) BeginFall("what she sat on is gone", sat: true);
            return;
        }
        RECT tr = RECT.FromRect(r);
        
        CancelSnapSmoothingIfTargetMoved(tr);
        if (dragging && ComputeSeatDesktop(out float px, out _))
        {
            float ww = Mathf.Max(1, tr.Right - tr.Left);
            snapFraction = Mathf.Clamp01((px - tr.Left) / ww);
        }
        PinToTarget(tr); 
        SetStuckAboveSnapped(true);
    }

    void PinToTarget(RECT r)
    {
        if (!ComputeSeatDesktop(out float px, out float py)) return;
        int left = r.Left, right = r.Right, top = r.Top;
        float desiredPX = left + snapFraction * Mathf.Max(1, right - left);
        float desiredPY = top + seatOffsetPx;
        int dx = Mathf.RoundToInt(desiredPX - px);
        int dy = Mathf.RoundToInt(desiredPY - py);

        WindowManager.Instance.GetWindowRect(unityHWND, out RectInt urRect);
        RECT ur = RECT.FromRect(urRect);
        
        int w = ur.Right - ur.Left, h = ur.Bottom - ur.Top;
        int targetX = ur.Left + dx, targetY = ur.Top + dy;

        if (!_snapSmoothingActive || !enableSnapSmoothing)
        {
            if (dx != 0 || dy != 0) WindowManager.Instance.SetWindowPosition(targetX, targetY);
            return;
        }
        float dt = Time.unscaledDeltaTime;
        float nextX = Mathf.SmoothDamp(ur.Left, targetX, ref _snapVelX, snapSmoothingTime, snapSmoothingMaxSpeed, dt);
        float nextY = Mathf.SmoothDamp(ur.Top, targetY, ref _snapVelY, snapSmoothingTime, snapSmoothingMaxSpeed, dt);

        if (controller != null && controller.isDragging)
        {
            float predictedSeatY = py + (nextY - ur.Top);
            float afterError = predictedSeatY - desiredPY;
            if (afterError > 0f)
            {
                float maxStep = snapSmoothingMaxSpeed * dt;
                float need = Mathf.Max(0f, afterError - 1f);
                nextY -= Mathf.Min(maxStep, need);
            }
        }

        int nx = Mathf.RoundToInt(nextX), ny = Mathf.RoundToInt(nextY);
        if (Mathf.Abs(targetX - nx) <= 1 && Mathf.Abs(targetY - ny) <= 1) { nx = targetX; ny = targetY; _snapSmoothingActive = false; _snapVelX = _snapVelY = 0f; }
        if (nx != ur.Left || ny != ur.Top) WindowManager.Instance.SetWindowPosition(nx, ny);
    }

    bool IsStillNearSnappedWindow()
    {
        if (_latch > 0) { _latch--; return true; }
        if (_guard > 0) { _guard--; return true; }
        
        // Find if snapped window is still valid and in cached list
        bool found = false;
        WindowEntry win = default;
        for(int i=0; i<cachedWindows.Count; i++) { if(cachedWindows[i].hwnd == snappedHWND) { win = cachedWindows[i]; found = true; break; } }
        if (!found) return false; // Window gone

        // Re-query rect to be safe or use cached? Better use cached from enum for consistency or query fresh if needed.
        // Let's query fresh for "StillNear" check to be responsive.
        if (WindowManager.Instance.GetWindowRect(snappedHWND, out RectInt r)) win.rect = RECT.FromRect(r);
        else return false;

        if (!ComputeZoneDesktop(out float px, out float py)) return true;
        // seated: the seat point is what's kept on the edge (the probe moves with the sit animation, and once the seat
        // is put on the pose's contact it can be further from the edge than the probe radius)
        if (seatCalibrated && ComputeSeatDesktop(out _, out float seatY)) py = seatY - seatOffsetPx;
        int left = win.rect.Left, right = win.rect.Right, top = win.rect.Top;
        
        bool hitHoriz = px >= left && px <= right;
        bool hitVert = Mathf.Abs(py - top) <= Mathf.Max(unsnapVerticalBand, ScaledProbeRadiusI());
        if (!hitHoriz || !hitVert) { SitDebug($"probe {px:F0},{py:F0} left the window's top {top} x {left}..{right}", false); return false; }

        if (controller.isDragging && animator.GetBool("isWindowSit"))
        {
            var cp = WindowManager.Instance.GetMousePosition();
            int vBand = Mathf.Max(unsnapVerticalBand, ScaledProbeRadiusI());
            if (Mathf.Abs(cp.y - _snapCursorY) > vBand) { SitDebug($"cursor moved {cp.y - _snapCursorY} px vertically", false); return false; }
        }
        return true;
    }
    
    void SetStuckAboveSnapped(bool enable)
    {
        if (unityHWND == IntPtr.Zero) return;
        IntPtr target = enable ? snappedHWND : IntPtr.Zero;
        
        WindowManager.Instance.SetTransientFor(target);
    }
    
    // Check if 'hwnd' is occluded by any window that is HIGHER in the z-order
    bool IsOccludedByHigherWindowsAtPoint(IntPtr hwnd, int x, int y, List<IntPtr> stacking = null)
    {
        // the stacking list is Bottom -> Top.
        stacking ??= _currentStackingList;
        int myIndex = stacking.IndexOf(hwnd);
        if (myIndex == -1) return false; // Should not happen if it's visible
        
        // Iterate windows ABOVE 'hwnd'
        for (int i = myIndex + 1; i < stacking.Count; i++)
        {
            IntPtr h = stacking[i];
            if (h == unityHWND || IsSameProcessWindow(h)) continue;
            
            if (!WindowManager.Instance.GetWindowRect(h, out RectInt r)) continue;
            if (!WindowManager.Instance.IsWindowVisible(h)) continue;

            // X11 Rect is (x, y, w, h). 
            // Simple point in rect check
            bool hit = x >= r.x && x <= r.x + r.width && y >= r.y && y <= r.y + r.height;
            if (!hit) continue;
            
            // On Windows there were complex alpha checks here. 
            // For X11, if it's in the stacking list and visible, it's likely occluding.
            return true;
        }
        return false;
    }
    
    // Uses X11 stacking list to check relative order
    bool IsAboveInZOrder(IntPtr a, IntPtr b)
    {
        int idxA = _currentStackingList.IndexOf(a);
        int idxB = _currentStackingList.IndexOf(b);
        return idxA > idxB;
    }
    
    // ... [Rig calculation methods identical to original, omitted for brevity] ...
    Vector3 GetSeatWorldCurrent()
    {
        if (!seatCalibrated) return GetHipWorld();
        float yFrac = Mathf.Clamp(seatNormY + windowSitYOffset, -0.5f, 1.5f);
        float yLocal = boundsMinSnapLocal.y + yFrac * boundsSizeSnapLocal.y;
        Vector3 localSeat = new Vector3(seatLocalAtSnap.x, yLocal, seatLocalAtSnap.z);
        return transform.localToWorldMatrix.MultiplyPoint3x4(localSeat);
    }
    
    Vector3 SeatWorldGuess() { /* Same as original */ 
        if (animator != null && animator.isHuman) {
            Vector3 pelvis = boneHips != null ? boneHips.position : transform.position;
            Vector3 thighAvg = (boneLUL != null && boneRUL != null) ? (boneLUL.position + boneRUL.position) * 0.5f : pelvis;
            float headY = boneHead != null ? boneHead.position.y : pelvis.y + 0.5f;
            float footY = pelvis.y;
            if (boneLFoot != null) footY = boneLFoot.position.y;
            if (boneRFoot != null) footY = Mathf.Min(footY, boneRFoot.position.y);
            float h = Mathf.Max(0.1f, headY - footY);
            float down = Mathf.Clamp(h * 0.12f, 0.01f, h * 0.5f);
            return thighAvg + Vector3.down * down;
        }
        Bounds b = GetCombinedWorldBounds();
        return new Vector3(b.center.x, Mathf.Lerp(b.min.y, b.center.y, 0.2f), b.center.z);
    }
    Bounds GetCombinedWorldBounds() { /* Same as original */ 
        Bounds b = new Bounds(transform.position, Vector3.zero);
        bool has = false;
        if (!_skinnedCached || skinned == null || skinned.Length == 0) { skinned = GetComponentsInChildren<SkinnedMeshRenderer>(true); _skinnedCached = true; }
        if (skinned != null) {
            for (int i = 0; i < skinned.Length; i++) {
                var s = skinned[i];
                if (s == null || !s.enabled) continue;
                if (!has) { b = s.bounds; has = true; } else b.Encapsulate(s.bounds);
            }
        }
        if (!has) {
            var rs = GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < rs.Length; i++) {
                var r = rs[i];
                if (r == null || !r.enabled) continue;
                if (!has) { b = r.bounds; has = true; } else b.Encapsulate(r.bounds);
            }
        }
        if (!has) b = new Bounds(transform.position, Vector3.one * 0.5f);
        return b;
    }
    Bounds WorldBoundsToRootLocal(Bounds wb) { /* Same as original */ 
        Matrix4x4 inv = transform.worldToLocalMatrix;
        Vector3 min = wb.min, max = wb.max;
        Vector3[] c = new Vector3[8];
        c[0] = inv.MultiplyPoint3x4(new Vector3(min.x, min.y, min.z));
        c[1] = inv.MultiplyPoint3x4(new Vector3(max.x, min.y, min.z));
        c[2] = inv.MultiplyPoint3x4(new Vector3(min.x, max.y, min.z));
        c[3] = inv.MultiplyPoint3x4(new Vector3(min.x, min.y, max.z));
        c[4] = inv.MultiplyPoint3x4(new Vector3(max.x, max.y, min.z));
        c[5] = inv.MultiplyPoint3x4(new Vector3(max.x, min.y, max.z));
        c[6] = inv.MultiplyPoint3x4(new Vector3(min.x, max.y, max.z));
        c[7] = inv.MultiplyPoint3x4(new Vector3(max.x, max.y, max.z));
        Vector3 lmin = c[0], lmax = c[0];
        for (int i = 1; i < 8; i++) { lmin = Vector3.Min(lmin, c[i]); lmax = Vector3.Max(lmax, c[i]); }
        return new Bounds((lmin + lmax) * 0.5f, lmax - lmin);
    }

    void UpdateOccluderQuadsFrameSync()
    {
        if (UpdateCoverOccluder()) return;
        if (_occluderSharedMat == null || targetCamera == null || snappedHWND == IntPtr.Zero) { SetTargetQuadActive(false); SetOtherQuadsActive(0); return; }
        if (!_haveUnityCli && !WindowManager.Instance.GetWindowRect(unityHWND, out RectInt uRect)) { SetTargetQuadActive(false); SetOtherQuadsActive(0); return; }
        if (!_haveUnityCli) _lastUnityCli = RECT.FromRect(WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r) ? r : new RectInt());

        RECT uCli = _lastUnityCli;
        Rect unityClient = new Rect(uCli.Left, uCli.Top, uCli.Right - uCli.Left, uCli.Bottom - uCli.Top);

        if (snappedHWND != unityHWND && WindowManager.Instance.GetFullWindowRect(snappedHWND, out RectInt rTr))
        {
            RECT tr = RECT.FromRect(rTr);
            Rect tInter = Intersect(new Rect(tr.Left, tr.Top, tr.Right - tr.Left, tr.Bottom - tr.Top), unityClient);
            if (tInter.width > 0 && tInter.height > 0)
            {
                EnsureTargetQuad();
                float z = TargetQuadDepth();
                UpdateQuadLocalFast(tInter, unityClient, z, targetMesh, targetQuadGO, verts4);
                SetTargetQuadActive(true);
            }
            else SetTargetQuadActive(false);
        }
        else SetTargetQuadActive(false);

        int outCount = 0;
        for (int i = 0; occludeOtherWindows && i < activeOccluders.Count && outCount < maxOtherQuads; i++)
        {
            var w = activeOccluders[i];
            if (!WindowManager.Instance.GetWindowRect(w.hwnd, out RectInt wrct)) continue;
            
            // w.hwnd Rect is x,y,w,h
            Rect inter = Intersect(new Rect(wrct.x, wrct.y, wrct.width, wrct.height), unityClient);
            if (inter.width <= 0 || inter.height <= 0) continue;
            EnsureOtherQuad(outCount);
            UpdateQuadLocalFast(inter, unityClient, othersQuadZOffset, otherMeshes[outCount], otherQuadGOs[outCount], verts4Other);
            outCount++;
        }
        SetOtherQuadsActive(outCount);
    }
    
    // The window's front face: what of the avatar is inside the window's rectangle and further from the camera is
    // hidden, so she rests on the window instead of floating in front of it. It is put at the front of the body part
    // the pose rests on (measured when the sit animation has settled), following the hips; parts in front of it, like
    // dangling legs, stay visible.
    float _occluderDepthFromHips;

    float TargetQuadDepth()
    {
        if (boneHips == null) return autoScaleTargetZ ? GetAutoTargetZ() : targetQuadZOffset;
        float hipsDepth = targetCamera.WorldToScreenPoint(boneHips.position).z;
        return Mathf.Max(0.001f, hipsDepth + _occluderDepthFromHips - targetCamera.nearClipPlane);
    }

    float GetAutoTargetZ() { 
        float s = Mathf.Max(0.0001f, transform.lossyScale.y);
        float z = targetZBase + (s - targetZRefScale) * targetZSensitivity;
        return Mathf.Clamp(z, targetZMin, targetZMax);
    }
    void EnsureOccluderRoot() {
        if (occluderRoot != null) return;
        var root = new GameObject("OccluderRoot");
        root.layer = targetCamera != null ? targetCamera.gameObject.layer : 0;
        root.transform.SetParent(targetCamera != null ? targetCamera.transform : null, false);
        occluderRoot = root.transform;
    }
    void EnsureTargetQuad() {
        if (targetQuadGO != null) return;
        targetQuadGO = new GameObject("TargetWindowQuad");
        targetQuadGO.layer = targetCamera.gameObject.layer;
        targetQuadGO.transform.SetParent(occluderRoot, false);
        var mf = targetQuadGO.AddComponent<MeshFilter>();
        var mr = targetQuadGO.AddComponent<MeshRenderer>();
        targetMesh = new Mesh(); targetMesh.MarkDynamic();
        mf.sharedMesh = targetMesh;
        mr.sharedMaterial = _occluderSharedMat;
        targetMesh.vertices = verts4;
        targetMesh.triangles = TRI;
        targetMesh.bounds = new Bounds(Vector3.zero, Vector3.one * 10000f);
        targetQuadGO.SetActive(false);
    }
    void EnsureOtherQuad(int index) {
        while (otherQuadGOs.Count <= index) {
            var go = new GameObject("OtherWindowQuad_" + otherQuadGOs.Count);
            go.layer = targetCamera.gameObject.layer;
            go.transform.SetParent(occluderRoot, false);
            var mf = go.AddComponent<MeshFilter>();
            var mr = go.AddComponent<MeshRenderer>();
            var mesh = new Mesh(); mesh.MarkDynamic();
            mf.sharedMesh = mesh;
            mr.sharedMaterial = _occluderSharedMat;
            mesh.vertices = verts4Other;
            mesh.triangles = TRI;
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 10000f);
            otherQuadGOs.Add(go);
            otherMeshes.Add(mesh);
            go.SetActive(false);
        }
    }
    void SetTargetQuadActive(bool on) { if (targetQuadGO != null && targetQuadGO.activeSelf != on) targetQuadGO.SetActive(on); }
    void SetOtherQuadsActive(int activeCount) {
        for (int i = 0; i < otherQuadGOs.Count; i++) {
            bool on = i < activeCount;
            if (otherQuadGOs[i] && otherQuadGOs[i].activeSelf != on) otherQuadGOs[i].SetActive(on);
        }
    }
    void CleanupOccluderArtifacts() {
        if (targetQuadGO) { Destroy(targetQuadGO); targetQuadGO = null; targetMesh = null; }
        for (int i = 0; i < otherQuadGOs.Count; i++) if (otherQuadGOs[i]) Destroy(otherQuadGOs[i]);
        otherQuadGOs.Clear(); otherMeshes.Clear(); activeOccluders.Clear(); _haveUnityCli = false;
        if (_occluderSharedMat) { Destroy(_occluderSharedMat); _occluderSharedMat = null; }
    }
    void UpdateQuadLocalFast(Rect desktopRect, Rect unityDesktopRect, float zOffset, Mesh mesh, GameObject go, Vector3[] buffer) {
        float clientW = Mathf.Max(1f, unityDesktopRect.width);
        float clientH = Mathf.Max(1f, unityDesktopRect.height);
        float pxW = Mathf.Max(1, targetCamera.pixelWidth);
        float pxH = Mathf.Max(1, targetCamera.pixelHeight);
        float sx0 = (desktopRect.xMin - unityDesktopRect.xMin) * (pxW / clientW);
        float sx1 = (desktopRect.xMax - unityDesktopRect.xMin) * (pxW / clientW);
        float sy0 = pxH - (desktopRect.yMax - unityDesktopRect.yMin) * (pxH / clientH);
        float sy1 = pxH - (desktopRect.yMin - unityDesktopRect.yMin) * (pxH / clientH);
        float z = targetCamera.nearClipPlane + zOffset;

        Vector3 blW = targetCamera.ScreenToWorldPoint(new Vector3(sx0, sy0, z));
        Vector3 tlW = targetCamera.ScreenToWorldPoint(new Vector3(sx0, sy1, z));
        Vector3 trW = targetCamera.ScreenToWorldPoint(new Vector3(sx1, sy1, z));
        Vector3 brW = targetCamera.ScreenToWorldPoint(new Vector3(sx1, sy0, z));
        buffer[0] = targetCamera.transform.InverseTransformPoint(blW);
        buffer[1] = targetCamera.transform.InverseTransformPoint(tlW);
        buffer[2] = targetCamera.transform.InverseTransformPoint(trW);
        buffer[3] = targetCamera.transform.InverseTransformPoint(brW);

        mesh.vertices = buffer;
        go.transform.localPosition = Vector3.zero;
        go.transform.localRotation = Quaternion.identity;
        go.transform.localScale = Vector3.one;
    }
    static Rect Intersect(Rect a, Rect b) {
        float xMin = Mathf.Max(a.xMin, b.xMin);
        float yMin = Mathf.Max(a.yMin, b.yMin);
        float xMax = Mathf.Min(a.xMax, b.xMax);
        float yMax = Mathf.Max(Mathf.Min(a.yMax, b.yMax), yMin);
        if (xMax <= xMin || yMax <= yMin) return new Rect(0, 0, 0, 0);
        return new Rect(xMin, yMin, xMax - xMin, yMax - yMin);
    }
    
    // Gizmos
    void OnDrawGizmos()
    {
        if (!showProbeGizmo || targetCamera == null) return;
        Vector3 hip = GetProbeWorld();
        Vector3 sp = targetCamera.WorldToScreenPoint(hip);
        if (sp.z <= 0f) return;
        Vector3 sp2 = sp + new Vector3(ScaledProbeRadiusF(), 0f, 0f);
        Vector3 w1 = targetCamera.ScreenToWorldPoint(new Vector3(sp.x, sp.y, sp.z));
        Vector3 w2 = targetCamera.ScreenToWorldPoint(new Vector3(sp2.x, sp2.y, sp2.z));
        float worldR = Vector3.Distance(w1, w2);
        Gizmos.color = probeGizmoColor; Gizmos.DrawWireSphere(hip, worldR);
        Vector3 spg2 = sp + new Vector3(ScaledGuardRadiusF(), 0f, 0f);
        Vector3 wg2a = targetCamera.ScreenToWorldPoint(new Vector3(spg2.x, spg2.y, spg2.z));
        float worldRGuard = Vector3.Distance(w1, wg2a);
        Gizmos.color = probeGuardGizmoColor; Gizmos.DrawWireSphere(hip, worldRGuard);
    }
    
    public void ForceExitWindowSitting() { ClearSnapAndHide(); }
    public void SetBaseOffset(float v) { }
    public void SetBaseScale(float v) { }
    public float GetBaseOffset() => 0f; public float GetBaseScale() => 1f; public float GetScaleCompPx() => 0f;
}