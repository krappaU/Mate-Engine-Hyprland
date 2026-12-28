using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Tmds.DBus;
using UnityEngine;

[DBusInterface("org.kde.KWin.ScreenShot2")]
public interface IKWinScreenShot2 : IDBusObject
{
    Task<IDictionary<string, object>> CaptureAreaAsync(int x, int y, uint width, uint height, IDictionary<string, object> options, CloseSafeHandle pipe);
}

/// <summary>
/// Average colours of parts of the screen from KWin, for ambient light. (KWin has no wlr-screencopy, and the screenshot
/// portal leaves a file in the user's pictures for every shot there.) KWin before 6.8 allows it only to programs with
/// a .desktop file that asks for it: then there is no ambient light.
/// </summary>
public sealed class KWinScreenshot
{
    [DllImport("libc", SetLastError = true)] static extern int pipe2(int[] fds, int flags);
    [DllImport("libc", SetLastError = true)] static extern IntPtr read(int fd, byte[] buffer, UIntPtr count);
    [DllImport("libc")] static extern int close(int fd);
    const int CloseOnExec = 0x80000;

    Connection _connection;
    IKWinScreenShot2 _screenshot;

    public bool Broken { get; private set; }

    /// <summary>The average colour of each area (desktop px), or null.</summary>
    public async Task<Color[]> AverageAsync(RectInt[] areas)
    {
        try
        {
            if (_connection == null)
            {
                _connection = new Connection(Address.Session);
                await _connection.ConnectAsync();
                _screenshot = _connection.CreateProxy<IKWinScreenShot2>("org.kde.KWin", "/org/kde/KWin/ScreenShot2");
            }
            var colors = new Color[areas.Length];
            for (int i = 0; i < areas.Length; i++)
                colors[i] = areas[i].width > 0 && areas[i].height > 0 ? await AverageAsync(areas[i]) : Color.black;
            return colors;
        }
        catch (Exception e)
        {
            Console.WriteLine($"KWinScreenshot: no ambient light: {e.Message}");
            Broken = true;
            _connection?.Dispose();
            return null;
        }
    }

    async Task<Color> AverageAsync(RectInt area)
    {
        var fds = new int[2];
        if (pipe2(fds, CloseOnExec) != 0) throw new Exception("no pipe");
        IDictionary<string, object> image;
        Task<byte[]> pixels;
        using (var write = new CloseSafeHandle(new IntPtr(fds[1]), true))
        {
            // (KWin may write before it answers, and the pipe holds little)
            pixels = Task.Run(() => ReadAll(fds[0]));
            image = await _screenshot.CaptureAreaAsync(area.x, area.y, (uint)area.width, (uint)area.height,
                new Dictionary<string, object> { { "native-resolution", false }, { "include-cursor", false } }, write);
        }
        var data = await pixels;
        int width = Convert.ToInt32(image["width"]), height = Convert.ToInt32(image["height"]), stride = Convert.ToInt32(image["stride"]);
        // QImage formats: 4-6 are BGRA in memory, 16-18 RGBA
        int format = Convert.ToInt32(image["format"]);
        if (format is not ((>= 4 and <= 6) or (>= 16 and <= 18))) throw new Exception($"unknown picture format {format}");
        int red = format < 16 ? 2 : 0;
        long r = 0, g = 0, b = 0, n = 0;
        for (int y = 0; y < height; y += 4)
            for (int x = 0; x < width; x += 4)
            {
                int p = y * stride + x * 4;
                if (p + 3 >= data.Length) break;
                r += data[p + red]; g += data[p + 1]; b += data[p + 2 - red]; n++;
            }
        return n == 0 ? Color.black : new Color(r / (255f * n), g / (255f * n), b / (255f * n), 1f);
    }

    static byte[] ReadAll(int fd)
    {
        var all = new System.IO.MemoryStream();
        var buffer = new byte[1 << 16];
        try
        {
            while (true)
            {
                long n = read(fd, buffer, (UIntPtr)buffer.Length).ToInt64();
                if (n < 0 && Marshal.GetLastWin32Error() == 4) continue; // EINTR
                if (n <= 0) return all.ToArray();
                all.Write(buffer, 0, (int)n);
            }
        }
        finally
        {
            close(fd);
        }
    }
}
