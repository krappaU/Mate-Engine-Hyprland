using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace APIs.Hyprland
{
    /// <summary>
    /// Dispatches commands to the hyprland windowmanager directly via the socket
    /// </summary>
    public class HyprlandDispatcher : HyprlandSocketBase, IDisposable
    {
        class DispatchItem
        {
            internal SemaphoreSlim Semaphore { get; set; }
            internal string Response { get; set; }
            internal string Command { get; set; }
            public DispatchItem()
            {
                Semaphore = new SemaphoreSlim(0);
            }
        }

        const string _SocketName = ".socket.sock";
        CancellationTokenSource _CancellationTokenSource;
        ConcurrentQueue<DispatchItem> _DispatchItems;
        SemaphoreSlim _QueueSemaphore = new SemaphoreSlim(0);
        UnixDomainSocketEndPoint _EndPoint;

        HyprlandCommandGenerator _CommandGenerator;

        bool _LUAConfigMode = false;

        public bool LUAConfigMode => _LUAConfigMode;

        bool GetConfigMode()
        {
            var psi = new ProcessStartInfo()
            {
                FileName = "hyprctl",
                Arguments = "systeminfo",
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            var p = Process.Start(psi);
            var output = p.StandardOutput.ReadToEnd();
            return output.Contains("configProvider: lua");
        }

        public void Initialize()
        {
            _CancellationTokenSource = new CancellationTokenSource();
            _DispatchItems = new ConcurrentQueue<DispatchItem>();

            _EndPoint = new UnixDomainSocketEndPoint(GetSocketPath(_SocketName));

            _LUAConfigMode = GetConfigMode();

            if(_LUAConfigMode)
                _CommandGenerator = new LUACommandGenerator();
            else
                _CommandGenerator = new HyprLangCommandGenerator();

            Task.Run(async () =>
            {
                while (!_CancellationTokenSource.IsCancellationRequested)
                {
                    // wait here until the semaphore has been released/ an item has been queued
                    await _QueueSemaphore.WaitAsync(_CancellationTokenSource.Token);
                    if (_DispatchItems.TryDequeue(out DispatchItem item))
                    {
                        var sendData = Encoding.UTF8.GetBytes(item.Command);
                        using var ms = new MemoryStream();
                        // connect to socket dispacher an close as quickly as possible,
                        // hyprland sync dispatches and socket connections 
                        // hanging here will freeze the windowmanager
                        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                        {
                            // write the command 
                            await socket.ConnectAsync(_EndPoint);
                            var ok = await socket.SendAsync(sendData, SocketFlags.None);
                            if (ok < sendData.Length)
                                throw new Exception("send data too small");

                            // read the response
                            var buffer = new byte[4096];
                            var received = await socket.ReceiveAsync(buffer, SocketFlags.None);
                            await ms.WriteAsync(buffer, 0, received);
                            while (received > 0)
                            {
                                received = await socket.ReceiveAsync(buffer, SocketFlags.None);
                                await ms.WriteAsync(buffer, 0, received);
                            }
                        }
                        ms.Position = 0;
                        using var streamReader = new StreamReader(ms);
                        item.Response = await streamReader.ReadToEndAsync();
                        item.Semaphore.Release();
                    }
                }
            }, _CancellationTokenSource.Token);
        }

        public bool SocketExists() => SockerExistsImpl(_SocketName);

        /// <param name="unchangedHashCode">if the reply's hash code is this one, it isn't parsed (clients is null)</param>
        public async Task<HyprlandClients> GetClientsAsync(int unchangedHashCode = 0)
        {
            var response = await DispatchCommandAsync("-j/clients");
            response = $"{{ \"clients\" : {response} }}";
            var hashcode = response.GetHashCode();
            if (unchangedHashCode != 0 && hashcode == unchangedHashCode)
                return new HyprlandClients { hashCode = hashcode };
            // Newtonsoft, not JsonUtility: this runs on a worker thread, and JsonUtility is native Unity code
            // that crashes when the reply arrives while the engine shuts down
            var clients = JsonConvert.DeserializeObject<HyprlandClients>(response);
            clients.hashCode = hashcode;
            return clients;
        }

        public async Task<HyprlandMonitor[]> GetMonitorsAsync()
        {
            var response = await DispatchCommandAsync("-j/monitors");
            response = $"{{ \"monitors\" : {response} }}";
            var monitors = JsonConvert.DeserializeObject<HyprlandMonitors>(response);
            return monitors.monitors;
        }

        public async Task<Dictionary<string, HyprlandLayerLevels>> GetLayersAsync()
        {
            var response = await DispatchCommandAsync("-j/layers");
            return JsonConvert.DeserializeObject<Dictionary<string, HyprlandLayerLevels>>(response);
        }

        public async Task<HyprlandWorkspace> GetActiveWorkspace()
        {
            var response = await DispatchCommandAsync("-j/activeworkspace");
            return JsonConvert.DeserializeObject<HyprlandWorkspace>(response);
        }

        /// <summary>
        /// A numeric config option: an int, a bool (0/1), or the first value of a list such as gaps ("top right
        /// bottom left"). Null if Hyprland has no such option (e.g. a plugin's option while it isn't loaded).
        /// </summary>
        public async Task<int?> GetOptionIntAsync(string option)
        {
            var response = await DispatchCommandAsync($"-j/getoption {option}");
            try
            {
                var json = JObject.Parse(response);
                if (json.TryGetValue("int", out var i))
                    return (int)i;
                if (json.TryGetValue("bool", out var b))
                    return (bool)b ? 1 : 0;
                // gaps: "css" in current versions, "custom" in older ones
                var list = json.TryGetValue("css", out var css) ? (string)css : json.TryGetValue("custom", out var custom) ? (string)custom : null;
                var first = list?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                if (int.TryParse(first, out var value))
                    return value;
            }
            catch (Exception)
            {
                // not JSON: "no such option"
            }
            return null;
        }

        /// <summary>Like <see cref="GetOptionIntAsync"/>, every value of a list option such as gaps (top, right, bottom, left).</summary>
        public async Task<int[]> GetOptionIntsAsync(string option)
        {
            var response = await DispatchCommandAsync($"-j/getoption {option}");
            try
            {
                var json = JObject.Parse(response);
                if (json.TryGetValue("int", out var i))
                    return new[] { (int)i };
                var list = json.TryGetValue("css", out var css) ? (string)css : json.TryGetValue("custom", out var custom) ? (string)custom : null;
                var values = list?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => int.TryParse(v, out var n) ? n : 0).ToArray();
                return values is { Length: > 0 } ? values : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public async Task<Vector2Int> GetCursorPositionAsync()
        {
            var response = await DispatchCommandAsync("cursorpos");
            return HyprlandVectorToVector2Int(response);
        }

        /// <summary>
        /// The cursor position right now, asked synchronously (one short socket round trip, any thread).
        /// Null if Hyprland doesn't answer within the timeout.
        /// </summary>
        public Vector2Int? GetCursorPositionNow(int timeoutMs = 50)
        {
            try
            {
                using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified)
                {
                    SendTimeout = timeoutMs,
                    ReceiveTimeout = timeoutMs
                };
                socket.Connect(_EndPoint);
                socket.Send(Encoding.UTF8.GetBytes("cursorpos"));
                var buffer = new byte[128];
                int total = 0, received;
                while (total < buffer.Length && (received = socket.Receive(buffer, total, buffer.Length - total, SocketFlags.None)) > 0)
                    total += received;
                var text = Encoding.UTF8.GetString(buffer, 0, total);
                return text.Contains(',') ? HyprlandVectorToVector2Int(text) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static Vector2Int HyprlandVectorToVector2Int(string hyprlandVector)
        {
            var parts = hyprlandVector.Trim().Split(',');
            if (parts.Length == 2 && int.TryParse(parts[0], out var x) && int.TryParse(parts[1], out var y))
                return new Vector2Int(x, y);
            return Vector2Int.zero;
        }

        public async Task SetPropAsync(string windowAddress, string propName, params object[] propValue) => await DispatchCommandAsync(_CommandGenerator.SetPropAsync(windowAddress, propName, propValue));

        public async Task MoveWindowToWorkspace(string windowAddress, int workspace, bool silent) => await DispatchCommandAsync(_CommandGenerator.MoveWindowToWorkspace(windowAddress,workspace,silent));

        /// <param name="workspaceSelector">A hyprland workspace selector such as "special:special" or "name:foo".</param>
        public async Task MoveWindowToWorkspace(string windowAddress, string workspaceSelector, bool silent) => await DispatchCommandAsync(_CommandGenerator.MoveWindowToWorkspace(windowAddress,workspaceSelector,silent));

        public async Task SetFloatingAsync(string windowAddress) => await DispatchCommandAsync(_CommandGenerator.SetFloatingAsync(windowAddress));

        public async Task TogglePinAsync(string windowAddress) => await DispatchCommandAsync(_CommandGenerator.TogglePinAsync(windowAddress));

        public async Task ResizewindowpixelExactWindowSizeAsync(string windowAddress, Vector2Int size)  => await DispatchCommandAsync(_CommandGenerator.ResizewindowpixelExactWindowSize(windowAddress,size));

        public async Task MoveWindowPixelExactAsync(string windowAddress, Vector2Int pos) => await DispatchCommandAsync(_CommandGenerator.MoveWindowPixelExact(windowAddress,pos));

        async Task<string> DispatchCommandAsync(string command)
        {
            var item = new DispatchItem
            {
                Command = command
            };
            _DispatchItems.Enqueue(item);
            _QueueSemaphore.Release();
            // wait here until the dispatch item has been processed
            await item.Semaphore.WaitAsync();
            item.Semaphore.Dispose();
            return item.Response;
        }

        public void Dispose()
        {
            _CancellationTokenSource?.Cancel();
            _DispatchItems?.Clear();
            _QueueSemaphore?.Release();
        }
    }

    abstract internal class HyprlandCommandGenerator
    {
        internal abstract string ResizewindowpixelExactWindowSize(string windowAddress, Vector2Int size);
        internal abstract string MoveWindowPixelExact(string windowAddress, Vector2Int pos);
        internal abstract string SetFloatingAsync(string windowAddress);
        internal abstract string TogglePinAsync(string windowAddress);
        internal abstract string MoveWindowToWorkspace(string windowAddress, int workspace, bool silent);
        internal abstract string MoveWindowToWorkspace(string windowAddress, string workspaceSelector, bool silent);
        internal abstract string SetPropAsync(string windowAddress, string propName, params object[] propValue);
    }

    internal class LUACommandGenerator : HyprlandCommandGenerator
    {
        internal override string MoveWindowPixelExact(string windowAddress, Vector2Int pos) => $"dispatch hl.dsp.window.move({{ x = {pos.x}, y = {pos.y} , window = \"address:{windowAddress}\" }} )";

        internal override string MoveWindowToWorkspace(string windowAddress, int workspace, bool silent) => $"dispatch hl.dsp.window.move({{ workspace = {workspace}, window = \"address:{windowAddress}\", follow = {(!silent).ToString().ToLower()} }})";

        internal override string MoveWindowToWorkspace(string windowAddress, string workspaceSelector, bool silent) => $"dispatch hl.dsp.window.move({{ workspace = \"{workspaceSelector.Replace("\"", "\\\"")}\", window = \"address:{windowAddress}\", follow = {(!silent).ToString().ToLower()} }})";

        internal override string ResizewindowpixelExactWindowSize(string windowAddress, Vector2Int size) => $"dispatch hl.dsp.window.resize({{ x = {size.x}, y = {size.y} , window = \"address:{windowAddress}\" }} )";

        internal override string SetFloatingAsync(string windowAddress) => $"dispatch hl.dsp.window.float({{ window = \"address:{windowAddress}\" }} )";

        internal override string SetPropAsync(string windowAddress, string propName, params object[] propValue) => $"dispatch hl.dsp.window.set_prop({{ prop = \"{propName}\", value = \"{string.Join(" ", propValue)}\" , window = \"address:{windowAddress}\" }})";

        internal override string TogglePinAsync(string windowAddress) => $"dispatch hl.dsp.window.pin({{  window = \"address:{windowAddress}\" }} )";
    }

    internal class HyprLangCommandGenerator : HyprlandCommandGenerator
    {
        internal override string MoveWindowPixelExact(string windowAddress, Vector2Int pos) => $"dispatch movewindowpixel exact {pos.x} {pos.y} , address:{windowAddress}";

        internal override string MoveWindowToWorkspace(string windowAddress, int workspace, bool silent) => $"dispatch {(silent ? "movetoworkspacesilent" : "movetoworkspace")} {workspace},address:{windowAddress}";

        internal override string MoveWindowToWorkspace(string windowAddress, string workspaceSelector, bool silent) => $"dispatch {(silent ? "movetoworkspacesilent" : "movetoworkspace")} {workspaceSelector},address:{windowAddress}";
        
        internal override string ResizewindowpixelExactWindowSize(string windowAddress, Vector2Int size) => $"dispatch resizewindowpixel exact {size.x} {size.y} , address:{windowAddress}";

        internal override string SetFloatingAsync(string windowAddress) => $"dispatch setfloating address:{windowAddress}";

        internal override string SetPropAsync(string windowAddress, string propName, params object[] propValue)
        {
            var args = new string[4 + propValue.Length];
            args[0] = "dispatch";
            args[1] = "setprop";
            args[2] = $"address:{windowAddress}";
            args[3] = propName;
            for (int i = 4; i < propValue.Length + 4; i++)
                args[i] = propValue[i - 4]?.ToString();
            return string.Join(" ", args);
        }

        internal override string TogglePinAsync(string windowAddress) => $"dispatch pin address:{windowAddress}";
    }
}