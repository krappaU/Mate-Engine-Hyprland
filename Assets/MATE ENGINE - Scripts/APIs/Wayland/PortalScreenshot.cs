using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Tmds.DBus;

namespace APIs.Wayland
{
    [DBusInterface("org.freedesktop.portal.Screenshot")]
    public interface IPortalScreenshot : IDBusObject
    {
        Task<ObjectPath> ScreenshotAsync(string parentWindow, IDictionary<string, object> options);
    }

    [DBusInterface("org.freedesktop.portal.Request")]
    public interface IPortalRequest : IDBusObject
    {
        Task<IDisposable> WatchResponseAsync(Action<(uint response, IDictionary<string, object> results)> handler, Action<Exception> onError = null);
    }

    /// <summary>
    /// Non-interactive screenshots through xdg-desktop-portal, for compositors without wlr-screencopy.
    /// Slow (hundreds of milliseconds) and the portal may ask the user for permission once.
    /// </summary>
    public sealed class PortalScreenshot
    {
        Connection _connection;
        string _sender;
        IPortalScreenshot _portal;
        int _token;
        bool _broken;

        public bool Broken => _broken;

        /// <summary>Takes a screenshot of all outputs; returns the path of the PNG the portal wrote, or null.</summary>
        public async Task<string> TakeAsync()
        {
            if (_broken)
                return null;
            try
            {
                if (_connection == null)
                {
                    _connection = new Connection(Address.Session);
                    var info = await _connection.ConnectAsync();
                    _sender = info.LocalName.TrimStart(':').Replace('.', '_');
                    _portal = _connection.CreateProxy<IPortalScreenshot>("org.freedesktop.portal.Desktop", "/org/freedesktop/portal/desktop");
                }

                // subscribe to the request's Response before asking, so the answer can't be missed
                var token = $"mateengine_ambient_{++_token}";
                var requestPath = new ObjectPath($"/org/freedesktop/portal/desktop/request/{_sender}/{token}");
                var request = _connection.CreateProxy<IPortalRequest>("org.freedesktop.portal.Desktop", requestPath);
                var done = new TaskCompletionSource<(uint, IDictionary<string, object>)>();
                using (await request.WatchResponseAsync(r => done.TrySetResult(r), e => done.TrySetException(e)))
                {
                    await _portal.ScreenshotAsync(string.Empty, new Dictionary<string, object>
                    {
                        { "handle_token", token },
                        { "interactive", false },
                        { "modal", false },
                    });
                    var finished = await Task.WhenAny(done.Task, Task.Delay(TimeSpan.FromSeconds(10)));
                    if (finished != done.Task)
                        return null;
                    var (response, results) = await done.Task;
                    if (response != 0)
                    {
                        // 1: the user said no, 2: other error. Don't keep asking.
                        _broken = response == 1;
                        return null;
                    }
                    if (!results.TryGetValue("uri", out var uriObj) || uriObj is not string uri)
                        return null;
                    return Uri.TryCreate(uri, UriKind.Absolute, out var parsed) && parsed.IsFile ? parsed.LocalPath : null;
                }
            }
            catch (Exception e)
            {
                Console.WriteLine($"PortalScreenshot: {e.Message}");
                _broken = true;
                return null;
            }
        }
    }
}
