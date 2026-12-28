using System;
using UnityEngine;

namespace APIs.Wayland
{
    /// <summary>
    /// Region averages through wlr-screencopy. Uses the presenter's connection when it runs; otherwise (the app runs
    /// without the presenter) opens a capture-only connection to the compositor. Main thread only.
    /// </summary>
    public static class WaylandScreencopy
    {
        static bool _ownConnection;
        static bool _unavailable;
        static int _pumpedFrame = -1;
        // a lost connection (e.g. a protocol error for a capture of a monitor that was just unplugged) is opened
        // again on a later request, at most this often
        const float ReconnectSeconds = 10f;
        static float _reconnectAt;
        static bool _hadScreencopy;

        public static bool Available
        {
            get
            {
                if (WaylandLayerHost.Active)
                    return WaylandLayerHost.Instance.HasScreencopy;
                EnsureOwnConnection();
                if (_ownConnection && MEWayland.mew_has_screencopy() != 0)
                    _hadScreencopy = true;
                // while a lost connection waits to be opened again: still screencopy, not portal screenshots
                return _hadScreencopy;
            }
        }

        static void EnsureOwnConnection()
        {
            if (_ownConnection || _unavailable || Time.realtimeSinceStartup < _reconnectAt)
                return;
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            {
                _unavailable = true;
                return;
            }
            try
            {
                var err = MEWayland.mew_init("mateengine-capture");
                if (err == 0)
                {
                    _ownConnection = true;
                    Application.quitting -= Close; // once, also after reconnecting
                    Application.quitting += Close;
                }
                else
                {
                    Debug.Log($"[WaylandScreencopy] no Wayland capture ({err}): {MEWayland.LastError}");
                    _unavailable = true;
                }
            }
            catch (Exception e) when (e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                Debug.Log($"[WaylandScreencopy] libMEWayland is not available: {e.Message}");
                _unavailable = true;
            }
        }

        static void Close()
        {
            if (!_ownConnection)
                return;
            _ownConnection = false;
            MEWayland.mew_shutdown();
        }

        /// <summary>Reads compositor events for the capture-only connection (the presenter pumps its own).</summary>
        static void Pump()
        {
            if (!_ownConnection || _pumpedFrame == Time.frameCount)
                return;
            _pumpedFrame = Time.frameCount;
            if (MEWayland.mew_dispatch() < 0)
            {
                Debug.Log($"[WaylandScreencopy] connection lost: {MEWayland.LastError}");
                Close();
                _reconnectAt = Time.realtimeSinceStartup + ReconnectSeconds;
            }
        }

        /// <summary>Starts averaging a region (global layout coordinates). Returns an id, or 0.</summary>
        public static int Request(RectInt region)
        {
            if (WaylandLayerHost.Active)
                return WaylandLayerHost.Instance.RequestRegionAverage(region);
            if (!Available)
                return 0;
            Pump();
            return Math.Max(0, MEWayland.mew_screencopy_request(region.x, region.y, region.width, region.height));
        }

        static readonly float[] _rgb = new float[3];

        /// <summary>1: done (color set), 0: pending, -1: failed.</summary>
        public static int Poll(int id, out Color color)
        {
            if (WaylandLayerHost.Active)
                return WaylandLayerHost.Instance.PollRegionAverage(id, out color);
            color = Color.black;
            if (!_ownConnection || id <= 0)
                return -1;
            Pump();
            var result = MEWayland.mew_screencopy_poll(id, _rgb);
            if (result == 1)
                color = new Color(_rgb[0], _rgb[1], _rgb[2], 1f);
            return result;
        }
    }
}
