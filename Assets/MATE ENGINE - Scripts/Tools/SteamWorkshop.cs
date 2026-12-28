using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// Finds what MateEngine's Steam version (app 3625270) downloaded from the Steam Workshop, without the Steam API:
/// Steam keeps subscribed items in &lt;library&gt;/steamapps/workshop/content/3625270/&lt;item id&gt;/ of the library the
/// app is installed in. Libraries are read from Steam's libraryfolders.vdf (native, Flatpak and Snap Steam), so a
/// library anywhere on disk is found; MATEENGINE_WORKSHOP_DIR (colon-separated) adds folders by hand.
///
/// Each item folder holds the item's file, a thumbnail and a metadata.json: models (.vrm, .me avatar bundles, .pmx) with
/// displayName/author/version/fileType/polygonCount, mods (.me archives, .unity3d bundles, .vmd dances) with
/// title/author/description/isDance/isNSFW/originalFile.
///
/// Steam owns these files: nothing here deletes or moves them. Removing an item in the app hides it
/// (SettingsData.hiddenWorkshopItems); unsubscribing is done in Steam.
/// </summary>
public static class SteamWorkshop
{
    public const string AppId = "3625270";

    public sealed class Item
    {
        public ulong Id;
        public string Directory;
        public string File;
        public string Thumbnail;
        public bool IsMod;
        public string Title;
        public string Author;
        public string Version;
        public string FileType;
        public int PolygonCount;
        public bool IsNSFW;
    }

    static List<string> _contentDirectories;
    static List<Item> _items;
    static string _lastSummary;
    static string _signature;
    static string _appliedSignature; // what the library and mod list last loaded

    /// <summary>MateEngine's Workshop content folders that exist on this machine.</summary>
    public static IReadOnlyList<string> ContentDirectories
    {
        get
        {
            if (_contentDirectories == null) Refresh();
            return _contentDirectories;
        }
    }

    /// <summary>All Workshop items found (hidden ones included), cached until <see cref="Refresh"/>.</summary>
    public static IReadOnlyList<Item> AllItems
    {
        get
        {
            if (_items == null) Refresh();
            return _items;
        }
    }

    /// <summary>
    /// Looks for the Steam libraries and the items in them again (subscriptions may have changed). Returns whether
    /// the items differ from the last scan.
    /// </summary>
    public static bool Refresh()
    {
        string before = _signature;
        try
        {
            _contentDirectories = FindContentDirectories();
            _items = ScanItems(_contentDirectories);

            int mods = _items.FindAll(i => i.IsMod).Count;
            string summary = _contentDirectories.Count == 0
                ? "no Workshop folder found (MateEngine not installed from Steam, or set MATEENGINE_WORKSHOP_DIR)"
                : $"{_items.Count - mods} models, {mods} mods in {string.Join(", ", _contentDirectories)}";
            if (summary != _lastSummary) Debug.Log("[SteamWorkshop] " + summary);
            _lastSummary = summary;

            var sig = new StringBuilder();
            foreach (var item in _items)
                sig.Append(item.Id).Append('=').Append(item.File).Append('@')
                   .Append(System.IO.File.GetLastWriteTimeUtc(item.File).Ticks).Append(';');
            _signature = sig.ToString();
            _appliedSignature ??= _signature; // the first scan is the one the lists load at startup
        }
        catch (Exception e)
        {
            Debug.LogWarning("[SteamWorkshop] " + e.Message);
            _contentDirectories ??= new List<string>();
            _items ??= new List<Item>();
        }
        return before != null && before != _signature;
    }

    /// <summary>Scans again and reloads the avatar library and the mod list (the refresh buttons).</summary>
    public static void RefreshAll()
    {
        Refresh();
        var library = UnityEngine.Object.FindFirstObjectByType<AvatarLibraryMenu>(FindObjectsInactive.Include);
        if (library != null) library.ReloadAvatars();
        var mods = UnityEngine.Object.FindFirstObjectByType<MEModHandler>(FindObjectsInactive.Include);
        if (mods != null) mods.ReloadMods();
        _appliedSignature = _signature;
    }

    /// <summary>Reloads both lists when a panel opens and the Workshop items changed since the last scan.</summary>
    public static void RefreshIfChanged()
    {
        Refresh();
        if (_signature != _appliedSignature) RefreshAll();
    }

    /// <summary>
    /// A "Refresh" button made from an existing one (same look), with its own click handler and no localized label.
    /// </summary>
    public static UnityEngine.UI.Button MakeRefreshButton(UnityEngine.UI.Button template, Transform parent)
    {
        if (template == null || parent == null) return null;
        var button = UnityEngine.Object.Instantiate(template, parent, false);
        button.name = "RefreshWorkshopButton";
        button.onClick = new UnityEngine.UI.Button.ButtonClickedEvent();
        foreach (var mb in button.GetComponentsInChildren<MonoBehaviour>(true))
            if (mb != null && mb.GetType().Name.IndexOf("Locali", StringComparison.OrdinalIgnoreCase) >= 0)
                UnityEngine.Object.Destroy(mb);
        foreach (var text in button.GetComponentsInChildren<TMPro.TMP_Text>(true))
            text.text = "REFRESH";
        button.onClick.AddListener(RefreshAll);
        return button;
    }

    /// <summary>Calls back when its GameObject becomes active (a panel opening).</summary>
    public sealed class OnEnableHook : MonoBehaviour
    {
        public Action Enabled;
        void OnEnable() => Enabled?.Invoke();
    }

    public static IEnumerable<Item> Models()
    {
        foreach (var item in AllItems)
            if (!item.IsMod && !IsHidden(item.Id)) yield return item;
    }

    public static IEnumerable<Item> Mods()
    {
        foreach (var item in AllItems)
            if (item.IsMod && !IsHidden(item.Id)) yield return item;
    }

    /// <summary>The Workshop item a file belongs to (by its item folder, so it works through symlinked paths too).</summary>
    public static ulong ItemIdOf(string path)
    {
        if (string.IsNullOrEmpty(path)) return 0;
        string marker = "/workshop/content/" + AppId + "/";
        int i = path.Replace('\\', '/').IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return 0;
        string rest = path.Substring(i + marker.Length);
        int slash = rest.IndexOf('/');
        return ulong.TryParse(slash >= 0 ? rest.Substring(0, slash) : rest, out var id) ? id : 0;
    }

    /// <summary>Is this file inside a Steam Workshop folder (which Steam owns)?</summary>
    public static bool IsWorkshopFile(string path) => ItemIdOf(path) != 0;

    public static bool IsHidden(ulong id)
    {
        var data = SaveLoadHandler.Instance?.data;
        return data?.hiddenWorkshopItems != null && data.hiddenWorkshopItems.Contains(id);
    }

    /// <summary>Hides an item from the library and the mod list (its files stay: unsubscribe in Steam to delete them).</summary>
    public static void Hide(ulong id)
    {
        var handler = SaveLoadHandler.Instance;
        if (handler?.data == null || id == 0) return;
        handler.data.hiddenWorkshopItems ??= new List<ulong>();
        if (!handler.data.hiddenWorkshopItems.Contains(id))
        {
            handler.data.hiddenWorkshopItems.Add(id);
            handler.SaveToDisk();
        }
    }

    /// <summary>Shows a hidden item again (picking its file in an import dialog does this).</summary>
    public static void Unhide(ulong id)
    {
        var handler = SaveLoadHandler.Instance;
        if (handler?.data?.hiddenWorkshopItems == null || id == 0) return;
        if (handler.data.hiddenWorkshopItems.Remove(id)) handler.SaveToDisk();
    }

    /// <summary>The item with this id, hidden or not; null if it is not downloaded.</summary>
    public static Item Find(ulong id)
    {
        foreach (var item in AllItems)
            if (item.Id == id) return item;
        return null;
    }

    // --- Steam libraries ---

    static List<string> FindContentDirectories()
    {
        var result = new List<string>();
        void Add(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir)) return;
            string full = Path.GetFullPath(dir).TrimEnd('/');
            if (!result.Contains(full)) result.Add(full);
        }

        string manual = Environment.GetEnvironmentVariable("MATEENGINE_WORKSHOP_DIR");
        if (!string.IsNullOrEmpty(manual))
            foreach (var dir in manual.Split(':'))
                Add(dir);

        foreach (var library in SteamLibraries())
            Add(Path.Combine(library, "steamapps", "workshop", "content", AppId));
        return result;
    }

    static IEnumerable<string> SteamRoots()
    {
        string home = Environment.GetEnvironmentVariable("HOME");
        string dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(dataHome) && !string.IsNullOrEmpty(home)) dataHome = Path.Combine(home, ".local", "share");
        if (!string.IsNullOrEmpty(dataHome)) yield return Path.Combine(dataHome, "Steam");
        if (string.IsNullOrEmpty(home)) yield break;
        yield return Path.Combine(home, ".steam", "steam");
        yield return Path.Combine(home, ".steam", "root");
        yield return Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam");
        yield return Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam");
    }

    static IEnumerable<string> SteamLibraries()
    {
        foreach (var root in SteamRoots())
        {
            if (!System.IO.Directory.Exists(root)) continue;
            yield return root;
            foreach (var vdf in new[] { Path.Combine(root, "steamapps", "libraryfolders.vdf"), Path.Combine(root, "config", "libraryfolders.vdf") })
            {
                if (!System.IO.File.Exists(vdf)) continue;
                string text;
                try { text = System.IO.File.ReadAllText(vdf); } catch { continue; }
                foreach (var path in VdfValues(text, "path"))
                    yield return path;
            }
        }
    }

    /// <summary>The values of every "key" "value" pair with this key in a Valve KeyValues (VDF) text.</summary>
    static IEnumerable<string> VdfValues(string text, string key)
    {
        var tokens = new List<string>();
        var sb = new StringBuilder();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '"') continue;
            sb.Clear();
            for (i++; i < text.Length && text[i] != '"'; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length) i++;
                sb.Append(text[i]);
            }
            tokens.Add(sb.ToString());
        }
        for (int i = 0; i + 1 < tokens.Count; i++)
            if (string.Equals(tokens[i], key, StringComparison.OrdinalIgnoreCase))
                yield return tokens[i + 1];
    }

    // --- items ---

    static List<Item> ScanItems(List<string> contentDirectories)
    {
        var items = new List<Item>();
        var seen = new HashSet<ulong>();
        foreach (var content in contentDirectories)
        {
            string[] dirs;
            try { dirs = System.IO.Directory.GetDirectories(content); } catch { continue; }
            foreach (var dir in dirs)
            {
                if (!ulong.TryParse(Path.GetFileName(dir), out var id) || !seen.Add(id)) continue;
                var item = ReadItem(id, dir);
                if (item != null) items.Add(item);
            }
        }
        items.Sort((a, b) => string.Compare(a.Title, b.Title, StringComparison.OrdinalIgnoreCase));
        return items;
    }

    static Item ReadItem(ulong id, string dir)
    {
        JObject meta = null;
        try
        {
            string metaPath = Path.Combine(dir, "metadata.json");
            if (System.IO.File.Exists(metaPath)) meta = JObject.Parse(System.IO.File.ReadAllText(metaPath));
        }
        catch { }

        string[] files;
        try { files = System.IO.Directory.GetFiles(dir); } catch { return null; }

        string Str(string k) => meta?[k]?.Type == JTokenType.String ? (string)meta[k] : null;
        bool metaSaysMod = meta != null && (meta["originalFile"] != null || meta["isDance"] != null || meta["title"] != null && meta["displayName"] == null);

        string model = null, mod = null;
        string original = Str("originalFile");
        if (!string.IsNullOrEmpty(original) && System.IO.File.Exists(Path.Combine(dir, original))) mod = Path.Combine(dir, original);
        foreach (var f in files)
        {
            string ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext == ".vrm" && model == null) model = f;
            else if (ext == ".unity3d" && mod == null) mod = f;
            else if (ext == ".me")
            {
                // a mod is a zip archive; an avatar exported as .me is an asset bundle
                if (IsZip(f)) { if (mod == null) mod = f; }
                else if (model == null) model = f;
            }
        }

        // MMD models (.pmx) and dances (.vmd, with their music beside them)
        if (model == null && mod == null)
        {
            string mmd = null;
            try { mmd = MateEngine.Mmd.MmdWorkshop.FindSource(dir); } catch { }
            if (MateEngine.Mmd.MmdWorkshop.IsPmx(mmd)) model = mmd;
            else mod = mmd;
        }

        bool isMod = model == null || metaSaysMod && mod != null;
        string file = isMod ? mod : model;
        if (file == null) return null;

        string stem = Path.GetFileNameWithoutExtension(file);
        string thumb = Path.Combine(dir, stem + "_thumb.png");
        if (!System.IO.File.Exists(thumb)) thumb = Path.Combine(dir, "thumb.png");
        if (!System.IO.File.Exists(thumb)) thumb = Path.Combine(dir, "mate-model-preview.png"); // (MMD models')
        if (!System.IO.File.Exists(thumb)) thumb = null;

        string ext2 = Path.GetExtension(file).ToLowerInvariant();
        return new Item
        {
            Id = id,
            Directory = dir,
            File = file,
            Thumbnail = thumb,
            IsMod = isMod,
            Title = Str("displayName") ?? Str("title") ?? stem,
            Author = Str("author") ?? "Unknown",
            Version = Str("version") ?? "Unknown",
            FileType = Str("fileType") ?? (ext2 == ".vrm" ? "VRM" : ext2 == ".me" ? ".ME" : ext2 == ".pmx" ? "PMX" : ext2 == ".vmd" ? "VMD" : "Unity3D"),
            PolygonCount = meta?["polygonCount"]?.Type == JTokenType.Integer ? (int)meta["polygonCount"] : 0,
            IsNSFW = meta?["isNSFW"]?.Type == JTokenType.Boolean && (bool)meta["isNSFW"],
        };
    }

    static bool IsZip(string path)
    {
        try
        {
            using var s = System.IO.File.OpenRead(path);
            return s.ReadByte() == 'P' && s.ReadByte() == 'K';
        }
        catch { return false; }
    }
}
