using UnityEngine;
using System.Collections.Generic;
using System.Reflection;

[System.Serializable]
public class MenuEntry
{
    public GameObject menu;
    public bool blockMovement = true;
    public bool blockHandTracking = false;
    public bool blockReaction = false;
    public bool blockChibiMode = false;
}

public class MenuActions : MonoBehaviour
{
    [Header("Menus")]
    public List<MenuEntry> menuEntries = new();

    [Header("Lock Canvas")]
    public GameObject moveCanvas;

    [Header("Radial Menu")]
    public GameObject radialMenuObject;
    public bool radialBlockMovement = true;
    public bool radialBlockHandTracking = false;
    public bool radialBlockReaction = false;
    public bool radialBlockChibiMode = false;
    public KeyCode radialMenuKey = KeyCode.F1;
    public bool radialDraggingBlocks = true;

    [Header("Bone Follow")]
    public bool followBone = true;
    public HumanBodyBones targetBone = HumanBodyBones.Head;
    [Range(0f, 1f)] public float followSmoothness = 0.15f;

    [Header("Perf")]
    public float avatarScanInterval = 0.25f;

    private static readonly List<MenuActions> Instances = new();

    private Xamin.CircleSelector radialMenu;
    private RectTransform radialRect;
    private Camera mainCam;

    private Transform modelRoot;
    private GameObject currentModel;
    private Animator currentAnimator;

    private Vector3 screenPosition;

    private AvatarBigScreenHandler bigScreen;
    private FieldInfo bigScreenActiveField;
    private bool lastMoveCanvasState;
    private float nextAvatarScan;

    bool entryOpenPrevFrame;

    void OnEnable() { Instances.Add(this); }
    void OnDisable() { Instances.Remove(this); }

    void Start()
    {
        if (radialMenuObject != null)
        {
            radialMenu = radialMenuObject.GetComponent<Xamin.CircleSelector>();
            radialRect = radialMenuObject.GetComponent<RectTransform>();
        }

        modelRoot = GameObject.Find("Model")?.transform;
        mainCam = Camera.main;

        CacheBigScreen();
        nextAvatarScan = Time.unscaledTime;
        entryOpenPrevFrame = AnyEntryOpenLocal();
    }

    void Update()
    {
        if (Time.unscaledTime >= nextAvatarScan)
        {
            UpdateCurrentAvatar();
            nextAvatarScan = Time.unscaledTime + avatarScanInterval;
        }

        if (moveCanvas != null)
        {
            bool shouldBeActive = !IsBigScreenActive() && !IsMovementBlocked() && !TutorialMenu.IsActive;
            if (shouldBeActive != lastMoveCanvasState)
            {
                moveCanvas.SetActive(shouldBeActive);
                lastMoveCanvasState = shouldBeActive;
            }
        }

        HandleRadialMenu();
        entryOpenPrevFrame = AnyEntryOpenLocal();
    }

    void HandleRadialMenu()
    {
        if (radialMenu == null) return;

        bool keyDown = MEInput.GetKeyDown(radialMenuKey);
        if (!keyDown)
        {
            if (followBone && IsRadialOpen() && radialRect != null && currentAnimator != null)
            {
                var bone = currentAnimator.GetBoneTransform(targetBone);
                if (bone != null)
                {
                    Vector3 targetScreenPos = KeepRadialOnScreen(mainCam.WorldToScreenPoint(bone.position));
                    screenPosition = Vector3.Lerp(screenPosition, targetScreenPos, 1f - followSmoothness);
                    if (RectTransformUtility.ScreenPointToWorldPointInRectangle(radialRect.parent as RectTransform, screenPosition, mainCam, out Vector3 worldPos))
                        radialRect.position = worldPos;
                }
            }
            return;
        }

        if (radialDraggingBlocks && currentAnimator != null && currentAnimator.GetBool("isDragging"))
            return;

        bool entryOpenNow = AnyEntryOpenLocal();

        if (IsRadialOpen())
        {
            radialMenu.Close();
            PlayMenuCloseSound();
            return;
        }

        if (entryOpenNow)
        {
            CloseAllMenus();
            PlayMenuCloseSound();
            return;
        }

        if (entryOpenPrevFrame && !entryOpenNow)
            return;

        CloseOtherRadials();
        if (followBone && currentAnimator != null)
        {
            var bone = currentAnimator.GetBoneTransform(targetBone);
            if (bone != null)
            {
                screenPosition = KeepRadialOnScreen(mainCam.WorldToScreenPoint(bone.position));
                if (RectTransformUtility.ScreenPointToWorldPointInRectangle(radialRect.parent as RectTransform, screenPosition, mainCam, out Vector3 worldPos))
                    radialRect.position = worldPos;
            }
        }
        if (radialMenu.Open())
            PlayMenuOpenSound();
    }

    readonly Vector3[] _corners = new Vector3[4];
    float _radialRadiusPx; // the open menu's radius in screen pixels (measured while it is shown)

    /// <summary>
    /// The radial menu follows the head: keeps it inside the part of the window that is on its monitor (sitting or
    /// lying on the screen's bottom edge, the head can be close to it and the window reaches below the screen).
    /// </summary>
    Vector3 KeepRadialOnScreen(Vector3 screenPos)
    {
        if (radialRect == null || radialMenu == null || WindowManager.Instance == null) return screenPos;

        float scale = radialRect.localScale.x;
        if (scale > 0.05f)
        {
            var canvas = radialRect.GetComponentInParent<Canvas>();
            Camera cam = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : (canvas.worldCamera ? canvas.worldCamera : mainCam);
            radialRect.GetWorldCorners(_corners);
            float top = RectTransformUtility.WorldToScreenPoint(cam, _corners[1]).y;
            float bottom = RectTransformUtility.WorldToScreenPoint(cam, _corners[0]).y;
            _radialRadiusPx = Mathf.Abs(top - bottom) * 0.5f / scale * radialMenu.Size;
        }
        if (_radialRadiusPx <= 0f) return screenPos;

        if (!WindowManager.Instance.GetWindowRect(WindowManager.Instance.UnityWindow, out var win) || win.width <= 0 || win.height <= 0)
            return screenPos;
        var mon = WindowManager.Instance.GetNearestMonitorRect(new Vector2Int(win.x + win.width / 2, win.y + win.height / 2));
        if (mon.width <= 0 || mon.height <= 0) return screenPos;

        // the visible part of the window in Unity's screen pixels (y up)
        float sx = Screen.width / (float)win.width, sy = Screen.height / (float)win.height;
        float xMin = (Mathf.Max(win.x, mon.x) - win.x) * sx, xMax = (Mathf.Min(win.x + win.width, mon.x + mon.width) - win.x) * sx;
        float yMax = Screen.height - (Mathf.Max(win.y, mon.y) - win.y) * sy;
        float yMin = Screen.height - (Mathf.Min(win.y + win.height, mon.y + mon.height) - win.y) * sy;
        float r = _radialRadiusPx + 4f;
        if (xMax - xMin > 2f * r) screenPos.x = Mathf.Clamp(screenPos.x, xMin + r, xMax - r);
        if (yMax - yMin > 2f * r) screenPos.y = Mathf.Clamp(screenPos.y, yMin + r, yMax - r);
        return screenPos;
    }

    void CacheBigScreen()
    {
        bigScreen = FindFirstObjectByType<AvatarBigScreenHandler>();
        if (bigScreen != null)
            bigScreenActiveField = typeof(AvatarBigScreenHandler).GetField("isBigScreenActive", BindingFlags.NonPublic | BindingFlags.Instance);
    }

    bool IsBigScreenActive()
    {
        if (bigScreen == null || bigScreenActiveField == null) return false;
        object v = bigScreenActiveField.GetValue(bigScreen);
        return v is bool b && b;
    }

    void UpdateCurrentAvatar()
    {
        if (!modelRoot) return;

        for (int i = 0; i < modelRoot.childCount; i++)
        {
            var child = modelRoot.GetChild(i).gameObject;
            if (!child.activeInHierarchy) continue;
            if (currentModel == child) return;
            currentModel = child;
            currentAnimator = currentModel.GetComponent<Animator>();
            return;
        }
    }

    bool AnyEntryOpenLocal()
    {
        for (int i = 0; i < menuEntries.Count; i++)
        {
            var m = menuEntries[i].menu;
            if (m && m.activeInHierarchy) return true;
        }
        return false;
    }

    bool IsRadialOpen() => radialMenuObject && radialMenuObject.transform.localScale.x > 0.01f;

    void CloseOtherRadials()
    {
        for (int i = 0; i < Instances.Count; i++)
        {
            var inst = Instances[i];
            if (inst == null || inst == this) continue;
            if (inst.IsRadialOpen()) inst.radialMenu?.Close();
        }
    }

    public void CloseAllMenus()
    {
        for (int i = 0; i < menuEntries.Count; i++)
        {
            var m = menuEntries[i].menu;
            if (m) m.SetActive(false);
        }
        if (IsRadialOpen()) radialMenu?.Close();
    }

    public static bool IsMovementBlocked()
    {
        for (int i = 0; i < Instances.Count; i++)
        {
            var inst = Instances[i];
            if (inst == null) continue;
            if (inst.IsRadialOpen() && inst.radialBlockMovement) return true;
            var list = inst.menuEntries;
            for (int j = 0; j < list.Count; j++)
                if (list[j].menu && list[j].menu.activeInHierarchy && list[j].blockMovement)
                    return true;
        }
        return false;
    }

    public static bool IsHandTrackingBlocked()
    {
        for (int i = 0; i < Instances.Count; i++)
        {
            var inst = Instances[i];
            if (inst == null) continue;
            if (inst.IsRadialOpen() && inst.radialBlockHandTracking) return true;
            var list = inst.menuEntries;
            for (int j = 0; j < list.Count; j++)
                if (list[j].menu && list[j].menu.activeInHierarchy && list[j].blockHandTracking)
                    return true;
        }
        return false;
    }

    public static bool IsReactionBlocked()
    {
        for (int i = 0; i < Instances.Count; i++)
        {
            var inst = Instances[i];
            if (inst == null) continue;
            if (inst.IsRadialOpen() && inst.radialBlockReaction) return true;
            var list = inst.menuEntries;
            for (int j = 0; j < list.Count; j++)
                if (list[j].menu && list[j].menu.activeInHierarchy && list[j].blockReaction)
                    return true;
        }
        return false;
    }

    public static bool IsChibiModeBlocked()
    {
        for (int i = 0; i < Instances.Count; i++)
        {
            var inst = Instances[i];
            if (inst == null) continue;
            if (inst.IsRadialOpen() && inst.radialBlockChibiMode) return true;
            var list = inst.menuEntries;
            for (int j = 0; j < list.Count; j++)
                if (list[j].menu && list[j].menu.activeInHierarchy && list[j].blockChibiMode)
                    return true;
        }
        return false;
    }

    /// <summary>The menus that are open (not the radial menu).</summary>
    public static IEnumerable<GameObject> OpenMenus()
    {
        foreach (var inst in Instances)
        {
            if (inst == null) continue;
            foreach (var entry in inst.menuEntries)
                if (entry.menu && entry.menu.activeInHierarchy) yield return entry.menu;
        }
    }

    public static bool IsAnyMenuOpen()
    {
        for (int i = 0; i < Instances.Count; i++)
        {
            var inst = Instances[i];
            if (inst == null) continue;
            if (inst.IsRadialOpen()) return true;
            var list = inst.menuEntries;
            for (int j = 0; j < list.Count; j++)
            {
                var m = list[j].menu;
                if (m && m.activeInHierarchy) return true;
            }
        }
        return false;
    }

    void PlayMenuOpenSound() => FindFirstObjectByType<MenuAudioHandler>()?.PlayOpenSound();
    void PlayMenuCloseSound() => FindFirstObjectByType<MenuAudioHandler>()?.PlayCloseSound();
}
