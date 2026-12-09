using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.EventSystems;

namespace APIs.Wayland
{
    /// <summary>
    /// Pointer and keyboard state of the Wayland layer surface. Unity's own window is hidden while the
    /// presenter runs, so UnityEngine.Input never sees anything; <see cref="MEInput"/> reads this instead.
    /// Fed by <see cref="WaylandLayerHost"/> at the start of every frame.
    /// </summary>
    public static class LayerInput
    {
        /// <summary>True while the presenter owns input.</summary>
        public static bool Active { get; internal set; }

        public static bool PointerInside { get; private set; }
        public static bool KeyboardFocus { get; private set; }
        /// <summary>Pointer position in layer-surface coordinates (origin top-left).</summary>
        public static Vector2 SurfacePosition { get; private set; }
        /// <summary>Pointer position in global layout coordinates, valid while <see cref="HasGlobalPosition"/>.</summary>
        public static Vector2Int GlobalPosition { get; private set; }
        public static bool HasGlobalPosition { get; private set; }
        /// <summary>
        /// False after an enter without usable coordinates: Hyprland focuses a surface whose input region appeared
        /// under a still pointer only on the next button press, and reports (-1, -1) then.
        /// </summary>
        public static bool PositionKnown { get; private set; }
        /// <summary>Time.unscaledTime of the last pointer position from the compositor.</summary>
        public static float LastMotionTime { get; private set; } = -1f;
        public static int Modifiers { get; private set; }

        const int ButtonCount = 5;
        static readonly bool[] _held = new bool[ButtonCount];
        static readonly bool[] _down = new bool[ButtonCount];
        static readonly bool[] _up = new bool[ButtonCount];
        static Vector2 _scroll;
        static readonly HashSet<KeyCode> _keysHeld = new();
        static readonly HashSet<KeyCode> _keysDown = new();
        static readonly HashSet<KeyCode> _keysUp = new();
        static readonly StringBuilder _text = new();
        /// <summary>Key presses and repeats of this frame in order, with the character each produced (0: none).</summary>
        internal static readonly List<(KeyCode key, int codePoint, int mods)> Typed = new();

        internal static void BeginFrame()
        {
            for (int i = 0; i < ButtonCount; i++)
            {
                _down[i] = false;
                _up[i] = false;
            }
            _scroll = Vector2.zero;
            _keysDown.Clear();
            _keysUp.Clear();
            _text.Clear();
            Typed.Clear();
        }

        internal static void Reset()
        {
            BeginFrame();
            for (int i = 0; i < ButtonCount; i++)
                _held[i] = false;
            _keysHeld.Clear();
            PointerInside = false;
            KeyboardFocus = false;
            HasGlobalPosition = false;
            PositionKnown = false;
            Modifiers = 0;
        }

        internal static void OnEvent(in MEWayland.Event e)
        {
            switch (e.type)
            {
                case MEWayland.EvPointerEnter:
                    PointerInside = true;
                    if (e.x >= 0 && e.y >= 0)
                        SetPointer(e);
                    else
                    {
                        PositionKnown = false;
                        HasGlobalPosition = false;
                    }
                    break;
                case MEWayland.EvPointerMotion:
                    SetPointer(e);
                    break;
                case MEWayland.EvPointerLeave:
                    PointerInside = false;
                    HasGlobalPosition = false;
                    PositionKnown = false;
                    break;
                case MEWayland.EvPointerButton:
                    if (e.code < 0 || e.code >= ButtonCount)
                        break;
                    if (e.state != 0)
                    {
                        if (!_held[e.code])
                            _down[e.code] = true;
                        _held[e.code] = true;
                    }
                    else if (_held[e.code])
                    {
                        _held[e.code] = false;
                        _up[e.code] = true;
                    }
                    break;
                case MEWayland.EvPointerAxis:
                {
                    // Unity: +y is scrolling up, one unit per wheel notch. Wayland: +value is down.
                    float steps = e.state != 0 ? e.state / 120f : e.x / 15f;
                    if (e.code == 0)
                        _scroll.y -= steps;
                    else
                        _scroll.x += steps;
                    break;
                }
                case MEWayland.EvKey:
                {
                    var key = EvdevToKeyCode(e.code);
                    if (e.state == 1)
                    {
                        if (key != KeyCode.None)
                        {
                            if (_keysHeld.Add(key))
                                _keysDown.Add(key);
                        }
                        Typed.Add((key, 0, Modifiers));
                    }
                    else if (e.state == 2)
                    {
                        Typed.Add((key, 0, Modifiers));
                    }
                    else if (key != KeyCode.None && _keysHeld.Remove(key))
                    {
                        _keysUp.Add(key);
                    }
                    break;
                }
                case MEWayland.EvText:
                    // the plugin sends the character right after the key press (or repeat) that produced it
                    if (Typed.Count > 0 && Typed[^1].codePoint == 0)
                        Typed[^1] = (Typed[^1].key, e.code, Typed[^1].mods);
                    else
                        Typed.Add((KeyCode.None, e.code, Modifiers));
                    if (e.code <= 0xFFFF)
                        _text.Append((char)e.code);
                    else
                        _text.Append(char.ConvertFromUtf32(e.code));
                    break;
                case MEWayland.EvModifiers:
                    Modifiers = e.state;
                    break;
                case MEWayland.EvKeyboardEnter:
                    KeyboardFocus = true;
                    break;
                case MEWayland.EvKeyboardLeave:
                    KeyboardFocus = false;
                    foreach (var k in _keysHeld)
                        _keysUp.Add(k);
                    _keysHeld.Clear();
                    Modifiers = 0;
                    break;
                case MEWayland.EvSurfaceClosed:
                    PointerInside = false;
                    HasGlobalPosition = false;
                    break;
            }
        }

        static void SetPointer(in MEWayland.Event e)
        {
            SurfacePosition = new Vector2(e.x, e.y);
            // the pixel the pointer is in (rounding a fractional position up can leave the monitor; at the very
            // bottom/right edge Hyprland even reports the edge itself, which HyprlandManager clamps)
            GlobalPosition = new Vector2Int(Mathf.FloorToInt(e.gx), Mathf.FloorToInt(e.gy));
            HasGlobalPosition = true;
            PositionKnown = true;
            LastMotionTime = Time.unscaledTime;
        }

        /// <summary>Fills an unknown pointer position from the window manager's cursor position.</summary>
        internal static void SetFromGlobal(Vector2Int global, Vector2Int surfaceOrigin)
        {
            GlobalPosition = global;
            SurfacePosition = global - surfaceOrigin;
            HasGlobalPosition = true;
            PositionKnown = true;
        }

        /// <summary>Unity screen coordinates (origin bottom-left) of the pointer.</summary>
        public static Vector3 MousePosition => new(SurfacePosition.x, Screen.height - SurfacePosition.y, 0f);

        public static bool GetButton(int button) => button >= 0 && button < ButtonCount && _held[button];
        public static bool GetButtonDown(int button) => button >= 0 && button < ButtonCount && _down[button];
        public static bool GetButtonUp(int button) => button >= 0 && button < ButtonCount && _up[button];
        public static Vector2 ScrollDelta => _scroll;
        public static bool AnyButtonHeld => _held[0] || _held[1] || _held[2] || _held[3] || _held[4];

        public static bool GetKey(KeyCode key) => MouseButtonOf(key) is int b ? GetButton(b) : _keysHeld.Contains(key);
        public static bool GetKeyDown(KeyCode key) => MouseButtonOf(key) is int b ? GetButtonDown(b) : _keysDown.Contains(key);
        public static bool GetKeyUp(KeyCode key) => MouseButtonOf(key) is int b ? GetButtonUp(b) : _keysUp.Contains(key);
        public static bool AnyKeyDown => _keysDown.Count > 0 || _down[0] || _down[1] || _down[2] || _down[3] || _down[4];
        public static bool AnyKey => _keysHeld.Count > 0 || AnyButtonHeld;
        public static string InputString => _text.ToString();

        static int? MouseButtonOf(KeyCode key) => key >= KeyCode.Mouse0 && key <= KeyCode.Mouse4 ? key - KeyCode.Mouse0 : null;

        /// <summary>Positional mapping of Linux evdev key codes to Unity key codes.</summary>
        public static KeyCode EvdevToKeyCode(int code)
        {
            switch (code)
            {
                case 1: return KeyCode.Escape;
                case 2: return KeyCode.Alpha1;
                case 3: return KeyCode.Alpha2;
                case 4: return KeyCode.Alpha3;
                case 5: return KeyCode.Alpha4;
                case 6: return KeyCode.Alpha5;
                case 7: return KeyCode.Alpha6;
                case 8: return KeyCode.Alpha7;
                case 9: return KeyCode.Alpha8;
                case 10: return KeyCode.Alpha9;
                case 11: return KeyCode.Alpha0;
                case 12: return KeyCode.Minus;
                case 13: return KeyCode.Equals;
                case 14: return KeyCode.Backspace;
                case 15: return KeyCode.Tab;
                case 16: return KeyCode.Q;
                case 17: return KeyCode.W;
                case 18: return KeyCode.E;
                case 19: return KeyCode.R;
                case 20: return KeyCode.T;
                case 21: return KeyCode.Y;
                case 22: return KeyCode.U;
                case 23: return KeyCode.I;
                case 24: return KeyCode.O;
                case 25: return KeyCode.P;
                case 26: return KeyCode.LeftBracket;
                case 27: return KeyCode.RightBracket;
                case 28: return KeyCode.Return;
                case 29: return KeyCode.LeftControl;
                case 30: return KeyCode.A;
                case 31: return KeyCode.S;
                case 32: return KeyCode.D;
                case 33: return KeyCode.F;
                case 34: return KeyCode.G;
                case 35: return KeyCode.H;
                case 36: return KeyCode.J;
                case 37: return KeyCode.K;
                case 38: return KeyCode.L;
                case 39: return KeyCode.Semicolon;
                case 40: return KeyCode.Quote;
                case 41: return KeyCode.BackQuote;
                case 42: return KeyCode.LeftShift;
                case 43: return KeyCode.Backslash;
                case 44: return KeyCode.Z;
                case 45: return KeyCode.X;
                case 46: return KeyCode.C;
                case 47: return KeyCode.V;
                case 48: return KeyCode.B;
                case 49: return KeyCode.N;
                case 50: return KeyCode.M;
                case 51: return KeyCode.Comma;
                case 52: return KeyCode.Period;
                case 53: return KeyCode.Slash;
                case 54: return KeyCode.RightShift;
                case 55: return KeyCode.KeypadMultiply;
                case 56: return KeyCode.LeftAlt;
                case 57: return KeyCode.Space;
                case 58: return KeyCode.CapsLock;
                case 59: return KeyCode.F1;
                case 60: return KeyCode.F2;
                case 61: return KeyCode.F3;
                case 62: return KeyCode.F4;
                case 63: return KeyCode.F5;
                case 64: return KeyCode.F6;
                case 65: return KeyCode.F7;
                case 66: return KeyCode.F8;
                case 67: return KeyCode.F9;
                case 68: return KeyCode.F10;
                case 69: return KeyCode.Numlock;
                case 70: return KeyCode.ScrollLock;
                case 71: return KeyCode.Keypad7;
                case 72: return KeyCode.Keypad8;
                case 73: return KeyCode.Keypad9;
                case 74: return KeyCode.KeypadMinus;
                case 75: return KeyCode.Keypad4;
                case 76: return KeyCode.Keypad5;
                case 77: return KeyCode.Keypad6;
                case 78: return KeyCode.KeypadPlus;
                case 79: return KeyCode.Keypad1;
                case 80: return KeyCode.Keypad2;
                case 81: return KeyCode.Keypad3;
                case 82: return KeyCode.Keypad0;
                case 83: return KeyCode.KeypadPeriod;
                case 87: return KeyCode.F11;
                case 88: return KeyCode.F12;
                case 96: return KeyCode.KeypadEnter;
                case 97: return KeyCode.RightControl;
                case 98: return KeyCode.KeypadDivide;
                case 99: return KeyCode.Print;
                case 100: return KeyCode.RightAlt;
                case 102: return KeyCode.Home;
                case 103: return KeyCode.UpArrow;
                case 104: return KeyCode.PageUp;
                case 105: return KeyCode.LeftArrow;
                case 106: return KeyCode.RightArrow;
                case 107: return KeyCode.End;
                case 108: return KeyCode.DownArrow;
                case 109: return KeyCode.PageDown;
                case 110: return KeyCode.Insert;
                case 111: return KeyCode.Delete;
                case 117: return KeyCode.KeypadEquals;
                case 119: return KeyCode.Pause;
                case 125: return KeyCode.LeftMeta;
                case 126: return KeyCode.RightMeta;
                case 127: return KeyCode.Menu;
                case 183: return KeyCode.F13;
                case 184: return KeyCode.F14;
                case 185: return KeyCode.F15;
                default: return KeyCode.None;
            }
        }
    }

    /// <summary>
    /// Feeds the layer surface's pointer to uGUI. Installed on every input module while the presenter runs.
    /// </summary>
    public class LayerBaseInput : BaseInput
    {
        // far outside any canvas, so hover states end when the pointer leaves the surface
        static readonly Vector2 Away = new(-100000f, -100000f);

        public override Vector2 mousePosition => LayerInput.PointerInside || LayerInput.AnyButtonHeld ? (Vector2)LayerInput.MousePosition : Away;
        public override Vector2 mouseScrollDelta => LayerInput.ScrollDelta;
        public override bool mousePresent => true;
        public override bool GetMouseButton(int button) => LayerInput.GetButton(button);
        public override bool GetMouseButtonDown(int button) => LayerInput.GetButtonDown(button);
        public override bool GetMouseButtonUp(int button) => LayerInput.GetButtonUp(button);
        public override bool touchSupported => false;
        public override int touchCount => 0;
        public override string compositionString => string.Empty;
        public override IMECompositionMode imeCompositionMode { get => IMECompositionMode.Off; set { } }
        public override Vector2 compositionCursorPos { get => Vector2.zero; set { } }
        public override bool GetButtonDown(string buttonName) => false;
        public override float GetAxisRaw(string axisName) => 0f;
    }
}

/// <summary>
/// Drop-in replacement for the parts of UnityEngine.Input the app uses. Reads the Wayland layer surface
/// while the native Wayland presenter is active, and UnityEngine.Input otherwise.
/// </summary>
public static class MEInput
{
    static bool Layer => APIs.Wayland.LayerInput.Active;

    public static Vector3 mousePosition => Layer ? APIs.Wayland.LayerInput.MousePosition : Input.mousePosition;
    public static Vector2 mouseScrollDelta => Layer ? APIs.Wayland.LayerInput.ScrollDelta : Input.mouseScrollDelta;
    public static bool GetMouseButton(int button) => Layer ? APIs.Wayland.LayerInput.GetButton(button) : Input.GetMouseButton(button);
    public static bool GetMouseButtonDown(int button) => Layer ? APIs.Wayland.LayerInput.GetButtonDown(button) : Input.GetMouseButtonDown(button);
    public static bool GetMouseButtonUp(int button) => Layer ? APIs.Wayland.LayerInput.GetButtonUp(button) : Input.GetMouseButtonUp(button);
    public static bool GetKey(KeyCode key) => Layer ? APIs.Wayland.LayerInput.GetKey(key) : Input.GetKey(key);
    public static bool GetKeyDown(KeyCode key) => Layer ? APIs.Wayland.LayerInput.GetKeyDown(key) : Input.GetKeyDown(key);
    public static bool GetKeyUp(KeyCode key) => Layer ? APIs.Wayland.LayerInput.GetKeyUp(key) : Input.GetKeyUp(key);
    public static bool anyKeyDown => Layer ? APIs.Wayland.LayerInput.AnyKeyDown : Input.anyKeyDown;
    public static bool anyKey => Layer ? APIs.Wayland.LayerInput.AnyKey : Input.anyKey;
    public static string inputString => Layer ? APIs.Wayland.LayerInput.InputString : Input.inputString;

    /// <summary>Like Input.GetAxis; "Mouse ScrollWheel" comes from the layer surface, other axes (gamepads) from Unity.</summary>
    public static float GetAxis(string axisName)
    {
        if (Layer && axisName == "Mouse ScrollWheel")
            return APIs.Wayland.LayerInput.ScrollDelta.y * 0.1f;
        return Input.GetAxis(axisName);
    }

    public static float GetAxisRaw(string axisName)
    {
        if (Layer && axisName == "Mouse ScrollWheel")
            return APIs.Wayland.LayerInput.ScrollDelta.y * 0.1f;
        return Input.GetAxisRaw(axisName);
    }

    /// <summary>Virtual buttons ("Fire1", ...) map to the left/right/middle mouse buttons while the presenter runs.</summary>
    public static bool GetButton(string buttonName) => Layer ? VirtualButton(buttonName, APIs.Wayland.LayerInput.GetButton) : Input.GetButton(buttonName);
    public static bool GetButtonDown(string buttonName) => Layer ? VirtualButton(buttonName, APIs.Wayland.LayerInput.GetButtonDown) : Input.GetButtonDown(buttonName);
    public static bool GetButtonUp(string buttonName) => Layer ? VirtualButton(buttonName, APIs.Wayland.LayerInput.GetButtonUp) : Input.GetButtonUp(buttonName);

    static bool VirtualButton(string name, System.Func<int, bool> button) => name switch
    {
        "Fire1" => button(0),
        "Fire2" => button(1),
        "Fire3" => button(2),
        _ => false
    };
}
