using System;
using System.Collections.Generic;
using UnityEngine;

public interface IWindowManagerImplementation
{
    bool IsDragging { get; set; }
    void SetWindowPosition(Vector2Int position);
    void SetWindowSize(Vector2Int size);
    Vector2Int GetWindowPosition();
    int GetWindowPid(IntPtr window);
    Vector2Int GetMousePosition();
    List<IntPtr> FindWindowsByPid(int targetPid);
    List<IntPtr> GetAllWindows();
    bool IsWindowVisible(IntPtr window);
    bool IsWindowFullscreen(IntPtr window);
    bool IsWindowMaximized(IntPtr window);
    Vector2Int GetWindowSize(IntPtr window);
    Vector2Int GetTotalDisplaySize();
    bool GetWindowRect(IntPtr window, out RectInt rectInt);
    List<IntPtr> GetClientStackingList();
    List<(IntPtr Id, RectInt Rect)> GetAllMonitors();
    bool IsDesktop(IntPtr window);
    bool IsDock(IntPtr window);
    string GetClassName(IntPtr window);
    void SetTopmost(bool topmost);
    void SetUnityWindow(IntPtr unityWindow);
    void SetSnapedWindow(IntPtr window);

    /// <summary>The whole window (GetWindowRect cuts Hyprland's tiled ones down to their top strip).</summary>
    bool GetFullWindowRect(IntPtr window, out RectInt rect);
    string GetWindowTitle(IntPtr window);
    /// <summary>The window with the keyboard focus (zero: none).</summary>
    IntPtr GetActiveWindow();
    /// <summary>Like GetClientStackingList, but every window that shows on any monitor.</summary>
    List<IntPtr> GetVisibleStackingList();
    /// <summary>The bars along the top of a monitor that reserve space.</summary>
    RectInt[] GetTopBars();
    /// <summary>How wide the border around windows is, if their rectangles are without it.</summary>
    int BorderSize { get; }
    /// <summary>GetMousePosition knows where the pointer is now (on some desktops only while it is over her).</summary>
    bool KnowsPointer { get; }
    /// <summary>
    /// The pointer as the desktop tells it, wherever it is, not by the events of her surface: those are off while she moves
    /// with it. False when the desktop doesn't tell.
    /// </summary>
    bool GetDesktopPointer(out Vector2Int position);
    /// <summary>Keep the window list fresher than usual.</summary>
    bool WatchWindows { set; }
    /// <summary>Counts the changes of the window list.</summary>
    int WindowsVersion { get; }
    /// <summary>MoveFloatingWindow works.</summary>
    bool CanMoveWindows { get; }
    /// <summary>The windows on her monitor that she may move.</summary>
    List<WindowManager.FloatingWindow> GetFloatingWindows();
    void MoveFloatingWindow(IntPtr window, Vector2Int position);
    /// <summary>Brings her to the workspace being looked at.</summary>
    void BringAvatarToCurrentWorkspace();
}
