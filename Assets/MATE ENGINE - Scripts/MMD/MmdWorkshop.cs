using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MateEngine.Mmd
{
    /// <summary>
    /// MMD files among the mods and the Steam Workshop's downloads (<see cref="SteamWorkshop"/>), which are played from
    /// where Steam keeps them. (Upstream copies them, and uploads them too: that needs the Steam API.)
    /// </summary>
    internal static class MmdWorkshop
    {
        internal static bool IsPmx(string path) => string.Equals(Path.GetExtension(path), ".pmx", StringComparison.OrdinalIgnoreCase);
        internal static bool IsVmd(string path) => string.Equals(Path.GetExtension(path), ".vmd", StringComparison.OrdinalIgnoreCase);

        internal static ulong DanceId(string path) => IsVmd(path) ? SteamWorkshop.ItemIdOf(path) : 0;

        /// <summary>What a dance's on/off state is saved under (Workshop items: their id, titles may be the same).</summary>
        internal static string DanceKey(VmdSong song)
        {
            ulong id = DanceId(song.MotionPath);
            return id == 0 ? song.Title : "vmd:workshop:" + id;
        }

        /// <summary>The dances among <paramref name="files"/> and the Workshop items, those under their item's title.</summary>
        internal static List<VmdSong> Songs(IEnumerable<string> files)
        {
            var songs = VmdSong.Discover(files.Where(f => SteamWorkshop.ItemIdOf(f) == 0).ToList()).ToList();
            foreach (var item in SteamWorkshop.Mods())
            {
                if (!IsVmd(item.File)) continue;
                var song = SongOf(item.File);
                if (song == null) continue;
                song.Title = item.Title;
                songs.Add(song);
            }
            return songs;
        }

        static VmdSong SongOf(string motion)
        {
            try
            {
                return VmdSong.Discover(Directory.GetFiles(Path.GetDirectoryName(motion)).ToList()).FirstOrDefault(s => s.MotionPath == motion);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) { return null; }
        }

        /// <summary>The model or dance in a Workshop item's folder or the folders in it; null: neither (a camera motion is no dance).</summary>
        internal static string FindSource(string directory)
        {
            var queue = new Queue<string>();
            queue.Enqueue(directory);
            for (int n = 0; n < 128 && queue.Count > 0; n++)
            {
                var current = queue.Dequeue();
                var files = Directory.GetFiles(current).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
                string file = files.FirstOrDefault(IsPmx) ?? VmdSong.Discover(files).FirstOrDefault()?.MotionPath;
                if (file != null) return file;
                foreach (string sub in Directory.GetDirectories(current))
                    if ((File.GetAttributes(sub) & FileAttributes.ReparsePoint) == 0) queue.Enqueue(sub);
            }
            return null;
        }
    }
}
