using APIs.Wayland;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

/// <summary>
/// Pushing windows (upstream's AvatarWindowMoveController, for Hyprland): a floating window the user drops over her while
/// she stands hides her; she peeks out from behind its nearer side, pushes it a little away and waves. Tiled windows are
/// never moved. While the window is dragged over her she is already behind it (the occluder quad covers its area).
/// Few desktops tell about other windows' drags (niri does: FloatingWindow.DroppedAt): elsewhere one is a floating window that keeps its size and moves
/// along with the pointer, and it is dropped when it has stayed put for a moment. Should the user still hold it, or take
/// it again, she stops: she only goes on while the window is where she last put it.
/// </summary>
public partial class AvatarWindowHandler
{
    enum PushPhase { Drag, Released, Peek, Push }

    sealed class PushedWindow
    {
        public PushPhase Phase;
        public IntPtr Window;
        public RectInt Client;          // as last seen
        public Rect Frame;              // ... with its border and title bar
        public Rect Work;               // the part of its monitor that bars leave free
        public float MovedAt;           // when it last moved (unscaled time)
        public Vector2Int PointerFrom;  // where the pointer was before
        public bool WithPointer;        // the pointer moved too, and is on it
        public IntPtr StoodOn;          // the window she stands on (zero: none), and where it was at the drop
        public Vector2Int StoodOnAt;
        public float BackSince = -100f; // it wasn't dropped after all: when she stopped peeking (back to Idle in a moment)
        // dropped:
        public float PhaseStart;
        public Vector2Int Dropped;      // where it was
        public Rect DroppedFrame;
        public int Side;                // she comes out on its left (-1) or right (+1), and pushes it the other way
        public int Limit, Requested, Confirmed; // how far it goes at most, was asked to go, and went (px)
        public float RequestedAt;
        public float Unit;              // her size: how high her hips are when she stands, about (px)
        public Vector2 From, To;        // where she stands (her model's root, desktop px): before, and to push
        public bool Waved;
    }

    const float DropSeconds = 0.4f, PushCooldownSeconds = 12f;
    const int MaxPushPx = 280;
    // of the clips (PET_WINDOW_PEEK, PET_WINDOW_PUSH_WAVE): how far from the window's side her root is, how deep her
    // palms are (both in her size), when her hands are on the window and when she starts waving (s)
    const float PeekOffset = 0.178f, PalmDepth = 0.016f, ContactStart = 0.88f, ContactEnd = 1.53f, WaveStart = 1.84f;

    static readonly int peekLeftParam = Animator.StringToHash("WindowPeekLeft");
    static readonly int peekRightParam = Animator.StringToHash("WindowPeekRight");
    static readonly int pushParam = Animator.StringToHash("WindowPush");
    static readonly int[] peekStates = { Animator.StringToHash("Base Layer.Window Peek Left"), Animator.StringToHash("Base Layer.Window Peek Right") };
    static readonly int[] pushStates = { Animator.StringToHash("Base Layer.Window Push Left"), Animator.StringToHash("Base Layer.Window Push Right") };
    static readonly string[] PushBlockers =
    {
        "isDragging", "isDancing", "isCustomDancing", "isWaitingForDancing", "isSitting", "isWindowSit", "isTaskbarSit", "isBigScreen",
        "isBigScreenAlarm", "isBigScreenSaver", "IsSleeping", "isTalking", "isEating", "isDrinking", "HideLeft", "HideRight", "isWalking",
        "Headpat", "IntimeRegion", "HairStroke",
    };

    PushedWindow _push;
    static AvatarWindowHandler _pusher;
    int _windowsSeen = -1;
    List<WindowManager.FloatingWindow> _floating = new List<WindowManager.FloatingWindow>();
    readonly Dictionary<IntPtr, RectInt> _floatingBefore = new Dictionary<IntPtr, RectInt>();
    // (kept while a window isn't in the list, as during a drag)
    readonly Dictionary<IntPtr, DateTime> _dropsSeen = new Dictionary<IntPtr, DateTime>();
    float _nextPushAt;
    // where the pointer was a moment ago (0.3-0.6 s): a drag shows in the window list only after it began
    Vector2Int _pointerAgo, _pointerLately;
    float _pointerNotedAt = -1f;
    bool? _hasPushStates;
    int[] _pushBlockers;

    /// <summary>She is about to peek out from behind a window dropped on her, or is pushing it.</summary>
    public bool Pushing => _push != null && _push.Phase != PushPhase.Drag;

    /// <summary>A window is held or was dropped over her, and she is behind it: the pointer over it isn't on her.</summary>
    public static bool BehindWindow => _pusher != null && _pusher._push != null;

    bool HasPushStates => _hasPushStates ??= animator.HasState(0, peekStates[0]) && animator.HasState(0, peekStates[1]) &&
                                             animator.HasState(0, pushStates[0]) && animator.HasState(0, pushStates[1]);

    /// <summary>After the animation (LateUpdate): where her hands are is what moves the window.</summary>
    void UpdatePush()
    {
        var wm = WindowManager.Instance;
        if (!SaveLoadHandler.Instance.data.pushWindows || !wm.CanMoveOtherWindows || !HasPushStates)
        {
            EndPush("turned off");
            _floatingBefore.Clear();
            _windowsSeen = -1;
            return;
        }
        int version = wm.WindowsVersion;
        bool fresh = version != _windowsSeen;
        if (fresh)
        {
            _windowsSeen = version;
            _floating = wm.GetFloatingWindows();
        }
        float now = Time.unscaledTime;
        var pointer = wm.GetMousePosition();
        if (_push == null && now - _pointerNotedAt > 0.3f)
        {
            _pointerAgo = _pointerNotedAt < 0f ? pointer : _pointerLately;
            _pointerLately = pointer;
            _pointerNotedAt = now;
        }
        if (fresh) LookForDraggedWindow(now);
        if (_push == null) return;
        var p = _push;
        if (!CanPush(p.Phase, now - p.BackSince < DropSeconds - 0.05f)) { EndPush("she is busy"); return; }
        int at = _floating.FindIndex(w => w.Id == p.Window);
        if (at < 0 || _floating[at].Client.size != p.Client.size) { EndPush("the window is gone or changed"); return; }
        p.Client = _floating[at].Client;
        p.Frame = _floating[at].Frame;
        p.Work = _floating[at].Work;
        // (she may come out from behind it anywhere)
        WaylandLayerHost.RequestFullReadback();

        if (p.Phase == PushPhase.Drag)
        {
            // (the pointer and the window are asked for one after the other: not exactly together)
            var near = p.Frame;
            near.xMin -= 60f; near.yMin -= 60f; near.xMax += 60f; near.yMax += 60f;
            p.WithPointer |= near.Contains(pointer) && (pointer - p.PointerFrom).sqrMagnitude > 16;
            if (now - p.MovedAt < DropSeconds || !SizeSettled) return;
            string why = PlanPush(p);
            if (why != null) { EndPush(why); return; }
            p.Phase = PushPhase.Released;
            p.PhaseStart = now;
            wm.WatchWindows(true);
            return;
        }
        // where she put it, or where it was dropped; anything else is the user's (they still hold it, or took it again)
        int gone = p.Side * (p.Dropped.x - p.Client.x);
        if (Mathf.Abs(p.Client.y - p.Dropped.y) > 1 || gone < p.Confirmed - 1 || gone > p.Requested + 1)
        {
            // only held still for a moment: the drag goes on, with her behind it
            if (p.Requested == 0)
            {
                SitDebug("push: still dragged", false);
                SetPushBools(false, false, false);
                p.Phase = PushPhase.Drag;
                p.MovedAt = p.BackSince = now;
                return;
            }
            EndPush("the user moves it");
            return;
        }
        p.Confirmed = gone;
        if (p.Requested - p.Confirmed > 1 && now - p.RequestedAt > 0.6f) { EndPush("it doesn't move"); return; }
        // (she goes with the window she stands on)
        if (p.StoodOn != IntPtr.Zero && (_stand == null || _stand.Window != p.StoodOn || !wm.GetWindowRect(p.StoodOn, out RectInt under) ||
                                         under.position != p.StoodOnAt)) { EndPush("what she stands on moved"); return; }
        if (SizeDiffers(p.Unit, out bool changed))
        {
            if (changed) EndPush("her size changed");
            return;
        }

        if (p.Phase == PushPhase.Released)
        {
            // (a turn or a jump of her idle first, if it is about over)
            if ((Blending || controller.Performing) && now - p.PhaseStart < 1.5f) return;
            SetPushBools(p.Side < 0, p.Side > 0, false);
            p.Phase = PushPhase.Peek;
            p.PhaseStart = now;
            return;
        }
        string done = p.Phase == PushPhase.Peek ? PeekFromBehind(p, now) : PushAway(p, now);
        if (done != null) EndPush(done);
    }

    /// <summary>A floating window moved with its size unchanged since the last look: maybe dragged by the user.</summary>
    void LookForDraggedWindow(float now)
    {
        foreach (var w in _floating)
        {
            bool moved = _floatingBefore.TryGetValue(w.Id, out var before) && before.size == w.Client.size && before.position != w.Client.position;
            // (a window from another monitor or workspace is seen here for the first time when it is dropped)
            _dropsSeen.TryGetValue(w.Id, out var seen);
            bool dropped = w.DroppedAt != seen && (DateTime.UtcNow - w.DroppedAt).TotalSeconds < 1;
            _dropsSeen[w.Id] = w.DroppedAt;
            if (!moved && !dropped) continue;
            if (_push == null && now >= _nextPushAt && CanPush(PushPhase.Drag))
            {
                _push = new PushedWindow { Window = w.Id, Client = w.Client, PointerFrom = _pointerAgo };
                _pusher = this;
            }
            if (_push != null && _push.Window == w.Id && _push.Phase == PushPhase.Drag)
            {
                _push.MovedAt = now;
                _push.WithPointer |= dropped;
            }
        }
        _floatingBefore.Clear();
        foreach (var w in _floating) _floatingBefore[w.Id] = w.Client;
    }

    /// <summary>Nothing else is going on (from peeking on, or with <paramref name="goingBack"/>, she needn't be in Idle).</summary>
    bool CanPush(PushPhase phase, bool goingBack = false)
    {
        if (animator == null || controller == null || targetCamera == null || _occluderSharedMat == null || unityHWND == IntPtr.Zero) return false;
        if (_trip != null || Traveling || _preview != null || _hanging != null || _lean != null || _squeeze != null || OnBed || snappedHWND != IntPtr.Zero || _spawnSettle ||
            _stand is { Settled: false } || controller.isDragging || controller.BlockDraggingOverride ||
            BigScreen != null && BigScreen.IsBigScreenActive || Hide is { Peeking: true } or { ComingOut: true } ||
            MenuActions.IsMovementBlocked() || MenuActions.IsAnyMenuOpen()) return false;
        // (her arms are too short for the clips then)
        if (animator.TryGetComponent(out ChibiToggle chibi) && chibi.IsChibi) return false;
        _pushBlockers ??= animator.parameters.Where(p => p.type == AnimatorControllerParameterType.Bool && PushBlockers.Contains(p.name))
            .Select(p => p.nameHash).ToArray();
        foreach (int id in _pushBlockers)
            if (animator.GetBool(id)) return false;
        return phase >= PushPhase.Peek || goingBack ||
               !animator.IsInTransition(0) && animator.GetCurrentAnimatorStateInfo(0).fullPathHash == idleState;
    }

    /// <summary>Her size in px, what upstream's distances are measured in.</summary>
    float PushUnitPx() => animator.humanScale * Mathf.Abs(animator.transform.lossyScale.y) * PxPerWorldUnit();

    float _sizeDiffersSince = -1f, _sizeSeen, _sizeSeenSince;

    void TrackSize()
    {
        float unit = PushUnitPx();
        if (Mathf.Abs(unit - _sizeSeen) <= unit * 0.01f) return;
        _sizeSeen = unit;
        _sizeSeenSince = Time.unscaledTime;
    }

    /// <summary>Her size on screen has been the same for a moment: it can be taken for her size (see <see cref="SizeDiffers"/>).</summary>
    bool SizeSettled => Time.unscaledTime - _sizeSeenSince > 0.2f;

    /// <summary>
    /// Her size on screen isn't <paramref name="unit"/>. For a moment that happens while her window grows or shrinks
    /// (WindowRoom: the window and the camera change a frame apart): nothing measured then is right.
    /// <paramref name="lasting"/>: it stays so, her size was changed.
    /// </summary>
    bool SizeDiffers(float unit, out bool lasting)
    {
        bool differs = Mathf.Abs(PushUnitPx() - unit) > unit * 0.02f;
        if (!differs) _sizeDiffersSince = -1f;
        else if (_sizeDiffersSince < 0f) _sizeDiffersSince = Time.unscaledTime;
        lasting = differs && Time.unscaledTime - _sizeDiffersSince > 1f;
        return differs;
    }

    /// <summary>The window was dropped: is it over her, and which way does she push it? What is in the way, or null.</summary>
    string PlanPush(PushedWindow p)
    {
        if (!p.WithPointer) return "it wasn't dragged";
        var torso = animator.GetBoneTransform(HumanBodyBones.Chest) ?? animator.GetBoneTransform(HumanBodyBones.Spine);
        if (torso == null || animator.GetBoneTransform(HumanBodyBones.LeftHand) == null || animator.GetBoneTransform(HumanBodyBones.RightHand) == null ||
            !ComputeDesktopFromWorld(torso.position, out float cx, out float cy) ||
            !ComputeDesktopFromWorld(animator.transform.position, out float rx, out float ry)) return "she can't";
        float unit = p.Unit = PushUnitPx();
        var frame = p.Frame;
        var work = p.Work;
        if (unit < 12f || !frame.Contains(new Vector2(cx, cy))) return "it isn't over her";
        if (frame.width < unit * 0.85f || frame.height < unit * 1.12f) return "it is too small to hide her";
        const float slack = 4f;
        if (frame.xMin < work.xMin - slack || frame.xMax > work.xMax + slack || frame.yMin < work.yMin - slack || frame.yMax > work.yMax + slack)
            return "it is partly off the screen";

        // how high she stands: on what she is on, or in mid-air where the window's side is by her hands
        bool onWindow = StandsOnWindow(out var under);
        if (onWindow && under == p.Window) return "she stands on it";
        float y = ry;
        // (grounded: also while her idle has her feet in the air)
        if (onWindow || _grounded || StandsOnBottom(out _))
        {
            if (ry < frame.yMin + 1.56f * unit || ry > frame.yMax + 0.8f * unit) return "its side isn't by her hands";
        }
        else
        {
            float least = Mathf.Max(work.yMin + 1.65f * unit, frame.yMin + 1.56f * unit), most = Mathf.Min(work.yMax, frame.yMax + 0.8f * unit);
            if (most < least) return "its side isn't by her hands";
            y = Mathf.Clamp(ry, Mathf.Min(most, Mathf.Max(work.yMin + 1.95f * unit, frame.yMin + 1.9f * unit)), most);
        }

        // out on the nearer side if there is room for her there, and for the window to go on the other
        bool Try(int side)
        {
            float left = frame.xMin - work.xMin, right = work.xMax - frame.xMax;
            float outside = side < 0 ? left : right, travel = side < 0 ? right : left;
            if (outside < unit * 0.64f || travel < unit * 0.31f) return false;
            float x = (side < 0 ? frame.xMin : frame.xMax) + side * PeekOffset * unit;
            // (not off the window she stands on)
            if (onWindow && WindowManager.Instance.GetWindowRect(under, out RectInt u) && (x < u.xMin || x > u.xMax)) return false;
            p.Side = side;
            p.Limit = Mathf.Min(MaxPushPx, Mathf.FloorToInt(Mathf.Min(travel, unit * 0.36f)));
            p.To = new Vector2(x, y);
            return true;
        }
        int near = rx < frame.center.x ? -1 : 1;
        if (!Try(near) && !Try(-near)) return "no room beside it";
        if (onWindow && WindowManager.Instance.GetWindowRect(under, out RectInt on))
        {
            p.StoodOn = under;
            p.StoodOnAt = on.position;
        }
        p.From = new Vector2(rx, ry);
        p.Dropped = p.Client.position;
        p.DroppedFrame = frame;
        SitDebug($"push: {WindowManager.Instance.GetClassName(p.Window)} dropped over her at {frame}: out on its {(p.Side < 0 ? "left" : "right")}, up to {p.Limit} px", false);
        return null;
    }

    /// <summary>Out from behind its side, then on to pushing. Why it ends, or null to go on.</summary>
    string PeekFromBehind(PushedWindow p, float now)
    {
        float t = now - p.PhaseStart;
        int peek = peekStates[p.Side < 0 ? 0 : 1];
        var state = animator.GetCurrentAnimatorStateInfo(0);
        if (state.fullPathHash != peek && !(animator.IsInTransition(0) && animator.GetNextAnimatorStateInfo(0).fullPathHash == peek))
            return t < 0.55f && state.fullPathHash == idleState ? null : "she doesn't peek";
        MoveRootTo(Vector2.Lerp(p.From, p.To, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.07f, 0.46f, t))));
        if (state.fullPathHash == peek && state.normalizedTime >= 0.98f)
        {
            animator.SetBool(pushParam, true);
            p.Phase = PushPhase.Push;
            p.PhaseStart = now;
        }
        return null;
    }

    /// <summary>While her hands are on it the window stays ahead of them; then she waves. Why it ends, or null to go on.</summary>
    string PushAway(PushedWindow p, float now)
    {
        int side = p.Side < 0 ? 0 : 1;
        var state = animator.GetCurrentAnimatorStateInfo(0);
        if (state.fullPathHash != pushStates[side])
            return now - p.PhaseStart < 0.45f && state.fullPathHash == peekStates[side] ? null : "she doesn't push";
        MoveRootTo(p.To);
        float seconds = state.normalizedTime * state.length;
        if (seconds >= ContactStart && seconds <= ContactEnd && p.Requested - p.Confirmed <= 1)
        {
            var palms = (animator.GetBoneTransform(HumanBodyBones.LeftHand).position + animator.GetBoneTransform(HumanBodyBones.RightHand).position) * 0.5f;
            if (!ComputeDesktopFromWorld(palms, out float palmX, out _)) return "she can't";
            float edge = p.Side < 0 ? p.DroppedFrame.xMin : p.DroppedFrame.xMax;
            int shift = Mathf.Clamp(Mathf.RoundToInt(p.Side * (edge - palmX) + PalmDepth * p.Unit), 0, p.Limit);
            if (shift > p.Requested)
            {
                p.Requested = shift;
                p.RequestedAt = now;
                WindowManager.Instance.MoveOtherWindow(p.Window, new Vector2Int(p.Dropped.x - p.Side * shift, p.Dropped.y));
            }
        }
        if (!p.Waved && p.Confirmed > 0 && seconds >= WaveStart)
        {
            p.Waved = true;
            var reactions = GetComponent<PetVoiceReactionHandler>() ?? FindFirstObjectByType<PetVoiceReactionHandler>();
            if (reactions != null) reactions.PlayHeadEffect(targetCamera, AvatarHeartEffects.Reaction.WindowWave, p.Side);
        }
        return state.normalizedTime < 0.985f ? null : $"pushed it {p.Confirmed} px";
    }

    /// <summary>Moves the window so that her model's root is at <paramref name="p"/> (desktop px).</summary>
    void MoveRootTo(Vector2 p)
    {
        if (!ComputeDesktopFromWorld(animator.transform.position, out float x, out float y) ||
            !WindowManager.Instance.GetWindowRect(unityHWND, out RectInt r)) return;
        var by = Vector2Int.RoundToInt(p - new Vector2(x, y));
        if (by != Vector2Int.zero) WindowManager.Instance.SetWindowPosition(r.position + by);
    }

    void SetPushBools(bool peekLeft, bool peekRight, bool push)
    {
        if (animator == null || !animator.isInitialized) return;
        animator.SetBool(peekLeftParam, peekLeft);
        animator.SetBool(peekRightParam, peekRight);
        animator.SetBool(pushParam, push);
    }

    void EndPush(string why)
    {
        if (_push == null) return;
        SitDebug($"push: ends ({why})", false);
        if (_push.Phase >= PushPhase.Peek)
        {
            SetPushBools(false, false, false);
            // (called off before she pushed: the window may still be on its way to where it will be dropped)
            if (_push.Requested > 0) _nextPushAt = Time.unscaledTime + PushCooldownSeconds;
        }
        WindowManager.Instance?.WatchWindows(false);
        _push = null;
        if (_pusher == this) _pusher = null;
        WaylandLayerHost.RequestFullReadback();
    }

    /// <summary>In the air, from below <paramref name="edge"/> (not from a monitor above it: she'd be hidden there).</summary>
    static bool FliesUpTo(Trip trip, float edge) => trip.Phase == 42 && trip.Root0.y > edge || trip.Phase == 1 && trip.From.y > edge;

    /// <summary>What hides her at any depth: the window dragged or dropped over her, or a bar she hangs from (null: none).</summary>
    Rect? CoverRect()
    {
        if (_push != null) return _push.Frame;
        RectInt bar;
        if (_hanging != null) bar = _hanging.Bar;
        else if (_trip != null && _trip.Target.Hang && (_trip.Phase is >= 50 and <= 53 || _trip.Target.Upside && FliesUpTo(_trip, _trip.Target.Bar.yMax)))
            bar = _trip.Target.Bar;
        else return null;
        // (and all above it: while the window moves, a few px of her soles would show between the bar and the screen's top)
        const float above = 5000f;
        return new Rect(bar.x, bar.y - above, bar.width, bar.height + above);
    }
}
