using UnityEngine;
using System;

/// <summary>
/// Hiding at a screen's outer side edge, peeking out (the Hide Left / Hide Right states): dragged against the edge,
/// she stays there until dragged away. Moving on her own she goes there too (PeekFrom) and comes out by herself.
/// </summary>
public class AvatarHideHandler : MonoBehaviour
{
    [Tooltip("Dragged with the cursor this close to an outer side edge, she hides there")]
    public int snapThresholdPx = 12;
    [Tooltip("Dragged this far back in from there, she comes out")]
    public int releaseDragPx = 90;
    [Tooltip("How far inside the edge her hands are (1 = her hip height; more shows more of her)")]
    [Range(-0.5f, 0.5f)] public float gripInset = -0.05f;
    public bool enableSmoothing = true;
    [Range(0.01f, 0.5f)] public float smoothingTime = 0.10f;
    public float smoothingMaxSpeed = 6000f;
    public bool keepTopmostWhileSnapped = true;
    public float unsnapGraceTime = 0.12f;

    Animator animator;
    AvatarAnimatorController controller;
    IntPtr unityHWND;

    Transform leftHand;
    Transform rightHand;
    Transform hips;
    Camera cam;

    enum Side { None, Left, Right }
    Side snappedSide = Side.None;

    int cursorOffsetY;
    int windowW, windowH;
    int velX, velY;
    bool smoothingActive;
    bool wasDragging;
    float snappedAt;
    int referenceInward;    // how far in the cursor was when she hid, or was taken hold of while hiding
    bool ignoreHips;        // just dragged out from the edge: her hips swing past it again as the pose changes

    // what is kept on the edge: a point of hers, fixed once she is in the pose (her hands move in the clip, the window doesn't)
    bool gripFixed;
    Vector3 grip;

    /// <summary>She peeks out from a side edge.</summary>
    public bool Peeking => snappedSide != Side.None;

    /// <summary>She went to peek by herself (AvatarAutoMove), not dragged there: she comes out by herself too.</summary>
    public bool PeekingByHerself { get; private set; }

    // peeking by herself: where the window was before (she steps back out there), and while she does
    Vector2Int peekedFrom;
    bool comingOut;
    float comingOutSince;

    /// <summary>
    /// She hides at the side edge of the monitor she is on, peeking out, as if dragged there; the window slides her
    /// hand onto the edge. False when she can't now (held, or hiding already).
    /// </summary>
    public bool PeekFrom(bool left)
    {
        if (snappedSide != Side.None || animator == null || controller == null || controller.isDragging || AnyOn(EndsHiding)) return false;
        if (!WindowManager.Instance.GetWindowRect(unityHWND, out RectInt wr)) return false;
        peekedFrom = wr.position;
        comingOut = false;
        snappedSide = left ? Side.Left : Side.Right;
        gripFixed = false;
        SetHide(left, !left);
        // (the controller enters the hiding states only from Drag: dragged against the edge)
        animator.CrossFadeInFixedTime(left ? HideLeftState : HideRightState, 0.3f);
        smoothingActive = enableSmoothing;
        velX = velY = 0;
        snappedAt = Time.unscaledTime;
        PeekingByHerself = true;
        if (keepTopmostWhileSnapped) SetTopMost(true);
        return true;
    }

    /// <summary>She comes out from the edge (and stays where she is).</summary>
    public void StopPeeking()
    {
        if (snappedSide == Side.None) return;
        bool byHerself = PeekingByHerself;
        Unsnap();
        // (the hiding states go back to Drag: not carried, she just stands up straight, and steps back out to where
        // she was)
        if (!byHerself) return;
        animator.CrossFadeInFixedTime(IdleState, 0.3f);
        ComeIn();
    }

    /// <summary>She is stepping back out from a side edge (peeked by herself).</summary>
    public bool ComingOut => comingOut;

    static readonly int HideLeftState = Animator.StringToHash("Base Layer.Hide Left");
    static readonly int HideRightState = Animator.StringToHash("Base Layer.Hide Right");
    static readonly int IdleState = Animator.StringToHash("Base Layer.Idle");

    /// <summary>The monitor's left (or right) edge is an outer one: no monitor beyond it, so she can hide there.</summary>
    public static bool IsOuterSide(RectInt monitor, bool left) =>
        !HasNeighbour(monitor, left ? Side.Left : Side.Right, monitor.y + monitor.height / 2);

    void Start()
    {
        unityHWND = WindowManager.Instance.UnityWindow;
        animator = GetComponent<Animator>();
        controller = GetComponent<AvatarAnimatorController>();
        if (animator != null && animator.isHuman && animator.avatar != null)
        {
            leftHand = animator.GetBoneTransform(HumanBodyBones.LeftHand);
            rightHand = animator.GetBoneTransform(HumanBodyBones.RightHand);
            hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        }
        cam = Camera.main;
        if (cam == null) cam = FindObjectOfType<Camera>();
    }

    void OnDisable()
    {
        SetHide(false, false);
        snappedSide = Side.None;
        // (the built-in model is only switched off, and comes back with this)
        PeekingByHerself = comingOut = comeInLater = smoothingActive = gripFixed = ignoreHips = false;
        HoldDrag(false);
    }

    // what ends hiding when it starts (and she can't be hidden while it is on)
    static readonly string[] EndsHiding = { "isBigScreen", "isBigScreenAlarm", "isWindowSit", "isSitting", "IsSleeping", "isCustomDancing", "isWaitingForDancing" };
    // these put the window back where she hid when they end: she comes in then
    static readonly string[] BigScreen = { "isBigScreen", "isBigScreenAlarm" };
    // the controller gets her to these from hiding
    static readonly string[] Sits = { "isWindowSit", "isSitting" };
    bool comeInLater;

    bool AnyOn(string[] bools)
    {
        foreach (var name in bools)
            if (animator.GetBool(name)) return true;
        return false;
    }

    /// <summary>Something else started while she hides (the big screen, a dance, sleep...): she comes out.</summary>
    void ReleaseForOthers()
    {
        bool big = AnyOn(BigScreen);
        if (comeInLater && !big)
        {
            comeInLater = false;
            if (!controller.isDragging) ComeIn();
        }
        if (snappedSide == Side.None || !big && !AnyOn(EndsHiding)) return;
        bool left = snappedSide == Side.Left, byHerself = PeekingByHerself;
        Unsnap();
        if (controller.isDragging) return;
        if (!big && !AnyOn(Sits) && !animator.IsInTransition(0)) animator.CrossFadeInFixedTime(IdleState, 0.3f);
        if (!WindowManager.Instance.GetWindowRect(unityHWND, out RectInt wr)) return;
        if (!byHerself)
        {
            // dragged there: far enough in for all of her to show (from where she stands: hiding, she leans in from there)
            var head = animator.GetBoneTransform(HumanBodyBones.Head);
            if (DesktopX(transform.position) is not { } standsX || hips == null || head == null || !GetUnityClientRect(out RectInt client)) return;
            float px = client.height / Mathf.Max(1f, cam.pixelHeight);
            int room = Mathf.RoundToInt(Mathf.Abs(cam.WorldToScreenPoint(head.position).y - cam.WorldToScreenPoint(hips.position).y) * px);
            RectInt mon = GetMonitorFromWindow(unityHWND);
            peekedFrom = new Vector2Int(wr.x + (left ? mon.x + room : mon.xMax - room) - standsX, wr.y);
        }
        if (big) comeInLater = true;
        else ComeIn();
    }

    /// <summary>The window slides sideways to peekedFrom.</summary>
    void ComeIn()
    {
        comingOut = true;
        comingOutSince = Time.unscaledTime;
        smoothingActive = enableSmoothing;
        velX = velY = 0;
    }

    /// <summary>She stops hiding (or coming out), and something else moves the window now.</summary>
    public void LetGo()
    {
        comingOut = comeInLater = false;
        if (snappedSide != Side.None) Unsnap();
    }

    static void HoldDrag(bool on)
    {
        if (WindowManager.Instance != null) WindowManager.Instance.HoldDragX = on;
    }

    void Update()
    {
        if (unityHWND == IntPtr.Zero || animator == null || controller == null) return;
        ReleaseForOthers();

        if (controller.isDragging && !wasDragging)
        {
            PeekingByHerself = false;
            comingOut = false;
            if (WindowManager.Instance.GetWindowRect(unityHWND, out RectInt wr) && WindowManager.Instance.GetMousePosition(out Vector2Int cp))
            {
                windowW = Math.Max(1, wr.width);
                windowH = Math.Max(1, wr.height);
                cursorOffsetY = cp.y - wr.y;
                smoothingActive = false;
                velX = velY = 0;
                if (snappedSide != Side.None) referenceInward = Inward(cp, GetCurrentMonitorRect(cp), snappedSide);
            }
        }

        if (controller.isDragging)
        {
            if (!WindowManager.Instance.GetMousePosition(out Vector2Int cp)) { wasDragging = controller.isDragging; return; }
            RectInt mon = GetCurrentMonitorRect(cp);
            if (mon.width <= 0 || mon.height <= 0) { wasDragging = controller.isDragging; return; }

            // the cursor at the edge, or her hips past it.
            // Only outer edges hide the avatar; between two monitors it just moves on to the next one
            int? hipsX = DesktopX(hips);
            if (hipsX > mon.x + releaseDragPx && hipsX < mon.xMax - releaseDragPx) ignoreHips = false;
            if (ignoreHips) hipsX = null;
            bool nearLeft = (Inward(cp, mon, Side.Left) <= snapThresholdPx || hipsX < mon.x) && !HasNeighbour(mon, Side.Left, cp.y);
            bool nearRight = (Inward(cp, mon, Side.Right) <= snapThresholdPx || hipsX > mon.xMax) && !HasNeighbour(mon, Side.Right, cp.y);
            if (snappedSide == Side.None)
            {
                if (AnyOn(EndsHiding)) { } // (not now)
                else if (nearLeft) SnapTo(Side.Left, cp, mon);
                else if (nearRight) SnapTo(Side.Right, cp, mon);
            }
            else
            {
                if (Time.unscaledTime >= snappedAt + unsnapGraceTime && Inward(cp, mon, snappedSide) - referenceInward > releaseDragPx)
                {
                    Unsnap();
                    ignoreHips = true;
                }
            }

            if (snappedSide != Side.None)
            {
                if (!WindowManager.Instance.GetWindowRect(unityHWND, out RectInt wr2)) { wasDragging = controller.isDragging; return; }
                RectInt monNow = GetCurrentMonitorRect(cp);

                int tx = GripAtEdge(wr2, monNow);

                int ty = cp.y - cursorOffsetY;

                MoveSmooth(wr2.x, wr2.y, tx, ty, wr2.width, wr2.height);
                if (keepTopmostWhileSnapped) SetTopMost(true);
            }
        }
        else
        {
            ignoreHips = false;
            if (comingOut && snappedSide == Side.None && WindowManager.Instance.GetWindowRect(unityHWND, out RectInt now))
            {
                MoveSmooth(now.x, now.y, peekedFrom.x, now.y, now.width, now.height);
                // (there, or as near as the window gets)
                if (Mathf.Abs(now.x - peekedFrom.x) <= 3 || Time.unscaledTime - comingOutSince > 1.5f) comingOut = false;
            }
            if (snappedSide != Side.None)
            {
                if (!WindowManager.Instance.GetWindowRect(unityHWND, out RectInt wr)) return;
                RectInt mon = GetMonitorFromWindow(unityHWND);

                int tx = GripAtEdge(wr, mon);

                int ty = wr.y;

                MoveSmooth(wr.x, wr.y, tx, ty, wr.width, wr.height);
                if (keepTopmostWhileSnapped) SetTopMost(true);
            }
        }

        wasDragging = controller.isDragging;
        // (this script moves the window sideways then, not the drag)
        HoldDrag(snappedSide != Side.None);
    }

    /// <summary>How far in from that side of the monitor the cursor is.</summary>
    static int Inward(Vector2Int cp, RectInt mon, Side side) => side == Side.Left ? cp.x - mon.x : mon.xMax - 1 - cp.x;

    /// <summary>The window's x that puts what she holds on to on the edge.</summary>
    int GripAtEdge(RectInt win, RectInt mon)
    {
        if (!gripFixed)
        {
            // between her hands, wherever they are while she gets into the pose
            Vector3 hands = leftHand != null && rightHand != null ? (leftHand.position + rightHand.position) * 0.5f
                : leftHand != null ? leftHand.position : rightHand != null ? rightHand.position : transform.position;
            float unit = animator.humanScale * Mathf.Abs(transform.lossyScale.x);
            Vector3 inward = cam != null ? cam.transform.right * (snappedSide == Side.Left ? 1f : -1f) : Vector3.zero;
            grip = transform.InverseTransformPoint(hands - inward * (gripInset * unit));
            gripFixed = !animator.IsInTransition(0) &&
                        animator.GetCurrentAnimatorStateInfo(0).fullPathHash == (snappedSide == Side.Left ? HideLeftState : HideRightState);
        }
        int inWindow = DesktopX(transform.TransformPoint(grip)) is { } at ? Mathf.Clamp(at - win.x, 0, Math.Max(1, win.width)) : win.width / 2;
        return (snappedSide == Side.Left ? mon.x : mon.xMax) - inWindow;
    }

    int? DesktopX(Transform t) => t != null ? DesktopX(t.position) : null;

    /// <summary>Where it is on the desktop (left of the first monitor: negative), or null when it can't be told.</summary>
    int? DesktopX(Vector3 world)
    {
        if (cam == null) return null;
        if (!GetUnityClientRect(out RectInt uCli)) return null;

        Vector3 sp = cam.WorldToScreenPoint(world);
        if (sp.z < 0.01f) return null;

        float clientW = Mathf.Max(1f, uCli.x + uCli.width - uCli.x);
        int pxW = Mathf.Max(1, cam.pixelWidth);
        int sx = (int)(Mathf.Clamp(sp.x, 0, cam.pixelWidth) * (clientW / pxW));
        int desktopX = uCli.x + Mathf.RoundToInt(sx);
        return desktopX;
    }

    void SnapTo(Side side, Vector2Int cp, RectInt mon)
    {
        if (!WindowManager.Instance.GetWindowRect(unityHWND, out RectInt wr)) return;

        windowW = Math.Max(1, wr.width);
        windowH = Math.Max(1, wr.height);
        cursorOffsetY = cp.y - wr.y;
        snappedSide = side;
        SetHide(side == Side.Left, side == Side.Right);

        gripFixed = false;
        referenceInward = Inward(cp, mon, side);
        // (the window slides there while she gets into the pose)
        smoothingActive = enableSmoothing;
        velX = velY = 0;
        snappedAt = Time.unscaledTime;
        if (keepTopmostWhileSnapped) SetTopMost(true);
    }

    void Unsnap()
    {
        snappedSide = Side.None;
        gripFixed = false;
        PeekingByHerself = false;
        SetHide(false, false);
        smoothingActive = false;
        velX = velY = 0;
        // back to what the user chose (forcing "not topmost" sends the avatar below all windows on Wayland)
        SetTopMost(SaveLoadHandler.Instance == null || SaveLoadHandler.Instance.data.isTopmost);
    }

    void SetHide(bool left, bool right)
    {
        animator.SetBool("HideLeft", left);
        animator.SetBool("HideRight", right);
    }

    void MoveSmooth(int curX, int curY, int targetX, int targetY, int w, int h)
    {
        if (!enableSmoothing || !smoothingActive)
        {
            if (curX != targetX || curY != targetY)
            {
                WindowManager.Instance.SetWindowPosition(targetX, targetY);
                WindowManager.Instance.SetWindowSize(w, h);
            }
            return;
        }
        float dt = Time.unscaledDeltaTime;
        float velXa = velX;
        float velYa = velY;
        float nx = Mathf.SmoothDamp(curX, targetX, ref velXa, smoothingTime, smoothingMaxSpeed, dt);
        float ny = Mathf.SmoothDamp(curY, targetY, ref velYa, smoothingTime, smoothingMaxSpeed, dt);
        velX = (int)velXa;
        velY = (int)velYa;
        int ix = Mathf.RoundToInt(nx);
        int iy = Mathf.RoundToInt(ny);
        if (Mathf.Abs(targetX - ix) <= 1 && Mathf.Abs(targetY - iy) <= 1)
        {
            ix = targetX; iy = targetY; smoothingActive = false; velX = velY = 0;
        }

        if (ix != curX || iy != curY)
        {
            WindowManager.Instance.SetWindowPosition(ix, iy);
            WindowManager.Instance.SetWindowSize(w, h);
        }
    }

    /// <summary>Is there another monitor directly beyond this monitor's left/right edge at height y?</summary>
    static bool HasNeighbour(RectInt mon, Side side, int y)
    {
        foreach (var other in WindowManager.Instance.GetAllMonitors().Values)
        {
            if (other.Equals(mon) || y < other.y || y >= other.y + other.height) continue;
            if (side == Side.Left && Math.Abs(other.x + other.width - mon.x) <= 1) return true;
            if (side == Side.Right && Math.Abs(other.x - (mon.x + mon.width)) <= 1) return true;
        }
        return false;
    }

    RectInt GetCurrentMonitorRect(Vector2Int cp)
    {
        // a point just outside every monitor (pointer positions are fractional) must not count as an empty monitor
        // at 0,0: the avatar would be thrown to its "right edge"
        return WindowManager.Instance.GetNearestMonitorRect(cp);
    }

    RectInt GetMonitorFromWindow(IntPtr hwnd)
    {
        return WindowManager.Instance.GetMonitorRectFromWindow(hwnd);
    }

    Rect GetVirtualScreenRect()
    {
        return new Rect(Vector2.zero, WindowManager.Instance.GetTotalDisplaySize());
    }

    bool GetUnityClientRect(out RectInt r)
    {
        return WindowManager.Instance.GetWindowRect(out r);
    }

    void SetTopMost(bool on)
    {
        WindowManager.Instance.SetTopmost(on);
    }
}