using UnityEngine;
using UnityEngine.UI;
using TMPro;
using SFB;
using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using MateEngine.Mmd;

public class MEModHandler : MonoBehaviour
{
    public Button loadModButton;
    public Transform modListContainer;
    public GameObject modEntryPrefab;

    private TMP_FontAsset liberationSans;

    string modFolderPath;
    readonly List<ModEntry> loadedMods = new List<ModEntry>();
    static readonly Dictionary<string, GameObject> GlobalInstances = new Dictionary<string, GameObject>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, AssetBundle> GlobalBundles = new Dictionary<string, AssetBundle>(StringComparer.OrdinalIgnoreCase);

    void Start()
    {
        liberationSans = Resources.Load<TMP_FontAsset>("Fonts & Materials/LiberationSans SDF");
        modFolderPath = Path.Combine(Application.persistentDataPath, "Mods");
        Directory.CreateDirectory(modFolderPath);
        if (loadModButton != null) loadModButton.onClick.AddListener(OpenFileDialogAndLoadMod);
        AddWorkshopRefresh();
        AddSearch();
        StartCoroutine(BootLoadMods());
    }

    /// <summary>Rescans the Steam Workshop folders and rebuilds the mod list (the Refresh buttons).</summary>
    public void ReloadMods() => LoadAllModsInFolder();

    // thumbnails loaded from disk, destroyed when the list is rebuilt
    readonly List<Texture2D> loadedThumbnails = new List<Texture2D>();

    /// <summary>A Refresh button left of "Load Mod", and a rescan of the Workshop folders when the list opens.</summary>
    void AddWorkshopRefresh()
    {
        if (loadModButton == null) return;
        var parent = loadModButton.transform.parent;
        parent.gameObject.AddComponent<SteamWorkshop.OnEnableHook>().Enabled = SteamWorkshop.RefreshIfChanged;

        var button = SteamWorkshop.MakeRefreshButton(loadModButton, parent);
        if (button == null) return;
        var src = (RectTransform)loadModButton.transform;
        var rt = (RectTransform)button.transform;
        rt.SetSiblingIndex(src.GetSiblingIndex() + 1);
        rt.anchoredPosition = src.anchoredPosition - new Vector2(src.rect.width * src.localScale.x + 12f, 0f);
    }

    InputField searchInput;

    /// <summary>A search field left of the buttons (upstream's, a copy of the dance player's): only mods with the text in what their card says are shown.</summary>
    void AddSearch()
    {
        var tools = FindFirstObjectByType<CustomDancePlayer.AvatarDancePlayerTools>(FindObjectsInactive.Include);
        if (loadModButton == null || tools == null || tools.searchInput == null) return;
        var button = (RectTransform)loadModButton.transform;
        searchInput = Instantiate(tools.searchInput, button.parent, false);
        searchInput.name = "ModSearch";
        searchInput.onValueChanged = new InputField.OnChangeEvent();
        searchInput.onEndEdit = new InputField.EndEditEvent();
        foreach (var mb in searchInput.GetComponentsInChildren<MonoBehaviour>(true))
            if (mb != null && mb.GetType().Name.IndexOf("Locali", StringComparison.OrdinalIgnoreCase) >= 0) Destroy(mb);
        searchInput.SetTextWithoutNotify("");
        searchInput.lineType = InputField.LineType.SingleLine;
        if (searchInput.placeholder is Text hint) hint.text = "Search mods...";
        var rt = (RectTransform)searchInput.transform;
        rt.anchorMin = rt.anchorMax = new Vector2(0f, 1f);
        rt.pivot = new Vector2(0f, 0.5f);
        rt.localScale = Vector3.one;
        rt.sizeDelta = new Vector2(310f, button.rect.height * button.localScale.y);
        rt.anchoredPosition = new Vector2(20f, button.anchoredPosition.y);
        rt.SetSiblingIndex(button.GetSiblingIndex() + 1);
        searchInput.onValueChanged.AddListener(_ => FilterMods());
    }

    void FilterMods()
    {
        // (empty when the list first opened, it has no material yet: nothing typed would show)
        searchInput.textComponent.SetMaterialDirty();
        foreach (var mod in loadedMods) ApplySearch(mod);
        slotsPlaced = false;
        var scroll = modListContainer.GetComponentInParent<ScrollRect>(true);
        if (scroll == null) return;
        scroll.StopMovement();
        scroll.verticalNormalizedPosition = 1f;
    }

    void ApplySearch(ModEntry mod)
    {
        if (mod.slot == null) return;
        string text = searchInput != null ? searchInput.text.Trim() : "";
        bool Has(string s) => s != null && s.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        mod.slot.gameObject.SetActive(Has(mod.name) || Has(mod.author) || Has(mod.typeText));
    }

    System.Collections.IEnumerator BootLoadMods()
    {
        yield return null;
        LoadAllModsInFolder();
    }

    void LoadAllModsInFolder()
    {
        for (int i = modListContainer.childCount - 1; i >= 0; i--) Destroy(modListContainer.GetChild(i).gameObject);
        loadedMods.Clear();
        foreach (var tex in loadedThumbnails)
            if (tex != null) Destroy(tex);
        loadedThumbnails.Clear();

        var files = new List<string>();
        var mmdFolders = new HashSet<string>();
        try
        {
            foreach (var f in Directory.EnumerateFiles(modFolderPath, "*", SearchOption.AllDirectories))
            {
                var ext = Path.GetExtension(f);
                if (string.IsNullOrEmpty(ext)) continue;
                if (ext.Equals(".me", StringComparison.OrdinalIgnoreCase) || ext.Equals(".unity3d", StringComparison.OrdinalIgnoreCase))
                    files.Add(f);
                else if (MmdWorkshop.IsVmd(f)) mmdFolders.Add(Path.GetDirectoryName(f));
            }
        }
        catch { }

        // Steam Workshop mods, after the user's own: a mod is known by its file name (its settings, cache and object
        // are keyed by it), so a Workshop item named like one already listed is left out
        SteamWorkshop.Refresh();
        var names = new HashSet<string>(files.Select(f => Path.GetFileNameWithoutExtension(f)), StringComparer.OrdinalIgnoreCase);
        foreach (var item in SteamWorkshop.Mods())
        {
            if (MmdWorkshop.IsVmd(item.File)) continue; // (below)
            if (names.Add(Path.GetFileNameWithoutExtension(item.File))) files.Add(item.File);
            else Debug.Log("[MEModHandler] Skipping Workshop item " + item.Id + ", a mod with the same name is loaded: " + item.File);
        }

        for (int i = 0; i < files.Count; i++)
        {
            var path = files[i];
            if (path.EndsWith(".me", StringComparison.OrdinalIgnoreCase))
                LoadME(path);
            else if (path.EndsWith(".unity3d", StringComparison.OrdinalIgnoreCase))
                LoadUnity3D(path, true, true);
        }

        var mmdFiles = new List<string>();
        foreach (var folder in mmdFolders)
            try { mmdFiles.AddRange(Directory.GetFiles(folder)); } catch { }
        foreach (var song in MmdWorkshop.Songs(mmdFiles)) AddVmd(song);

        // objects of mods that were removed or hidden
        foreach (var id in GlobalInstances.Keys.ToList())
        {
            if (loadedMods.Exists(m => m.type == ModType.MEObject && string.Equals(m.name, id, StringComparison.OrdinalIgnoreCase))) continue;
            var instance = GlobalInstances[id];
            if (instance != null)
            {
                instance.SetActive(false); // now: Destroy waits for the end of the frame, the bundle is unloaded below
                Destroy(instance);
            }
            GlobalInstances.Remove(id);
            if (GlobalBundles.TryGetValue(id, out var bundle))
            {
                try { bundle?.Unload(true); } catch { }
                GlobalBundles.Remove(id);
            }
        }

        var dance = FindFirstObjectByType<CustomDancePlayer.AvatarDanceHandler>();
        if (dance != null) dance.RescanMods();
    }

    void OpenFileDialogAndLoadMod()
    {
        var ext = new[] { new ExtensionFilter("MateEngine Files", "me", "unity3d", "vmd") };
        var paths = StandaloneFileBrowser.OpenFilePanel("Select Mod or Dance Asset", ".", ext, false);
        if (paths.Length == 0 || string.IsNullOrEmpty(paths[0])) return;

        var src = paths[0];
        ulong workshopId = SteamWorkshop.ItemIdOf(src);
        if (workshopId != 0)
        {
            // a Workshop item is loaded from its folder, not copied: show it again if it was hidden
            SteamWorkshop.Unhide(workshopId);
            LoadAllModsInFolder();
            return;
        }

        if (MmdWorkshop.IsVmd(src))
        {
            // copied with its music and its facial motions
            try { VmdSong.Install(src, modFolderPath); }
            catch (Exception ex) { Debug.LogWarning("[VMD] Import failed: " + ex.Message); }
            LoadAllModsInFolder();
            return;
        }

        var dest = Path.Combine(modFolderPath, Path.GetFileName(src));
        try { File.Copy(src, dest, true); } catch { }

        if (dest.EndsWith(".me", StringComparison.OrdinalIgnoreCase))
        {
            LoadME(dest);
        }
        else if (dest.EndsWith(".unity3d", StringComparison.OrdinalIgnoreCase))
        {
            LoadUnity3D(dest, true, false);
        }

        var dance = FindFirstObjectByType<CustomDancePlayer.AvatarDanceHandler>();
        if (dance != null) dance.RescanMods();
    }

    void AddVmd(VmdSong song)
    {
        string key = MmdWorkshop.DanceKey(song);
        var mod = new ModEntry { name = song.Title, stateKey = key, localPath = song.MotionPath, type = ModType.Vmd, author = "MMD", typeText = "Type: VMD" };
        loadedMods.Add(mod);
        AddToModListUI(mod, GetSavedStateOrDefault(key, true));
    }

    void LoadUnity3D(string path, bool addToUI, bool respectSavedState)
    {
        var name = Path.GetFileNameWithoutExtension(path);

        int exist = loadedMods.FindIndex(m => string.Equals(m.name, name, StringComparison.OrdinalIgnoreCase) && m.type == ModType.Unity3D);
        if (exist >= 0)
        {
            DropCard(loadedMods[exist]);
            if (loadedMods[exist].slot != null) Destroy(loadedMods[exist].slot.gameObject);
            loadedMods.RemoveAt(exist);
        }

        bool enable = true;
        if (respectSavedState && SaveLoadHandler.Instance != null && SaveLoadHandler.Instance.data != null)
        {
            if (SaveLoadHandler.Instance.data.modStates.TryGetValue(name, out var s)) enable = s;
        }

        var entry = new ModEntry { name = name, localPath = path, type = ModType.Unity3D, instance = null, enabled = enable, author = "Author: Unknown", typeText = "Type: Unity3D" };

        loadedMods.Add(entry);
        if (addToUI) AddToModListUI(entry, enable);
    }

    void LoadME(string path)
    {
        string id = Path.GetFileNameWithoutExtension(path);
        string cacheRoot = Path.Combine(Application.temporaryCachePath, "ME_Cache");
        Directory.CreateDirectory(cacheRoot);
        string dst = Path.Combine(cacheRoot, id);

        bool needExtract = true;
        try
        {
            if (Directory.Exists(dst))
            {
                DateTime srcTime = File.GetLastWriteTimeUtc(path);
                DateTime dstTime = Directory.GetLastWriteTimeUtc(dst);
                if (dstTime >= srcTime) needExtract = false;
                else Directory.Delete(dst, true);
            }
            if (needExtract)
            {
                ZipFile.ExtractToDirectory(path, dst);
                Directory.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(path));
            }
        }
        catch { return; }

        string metaPath = Path.Combine(dst, "dance_meta.json");
        bool isDance = File.Exists(metaPath);

        if (isDance)
        {
            LoadMEDance(path, dst, id);
        }
        else
        {
            LoadMEObject(path, dst, id);
        }
    }

    void LoadMEDance(string mePath, string extractedDir, string id)
    {
        bool enable = GetSavedStateOrDefault(id, true);

        string bundlePath = Directory.GetFiles(extractedDir, "*.bundle", SearchOption.AllDirectories).FirstOrDefault();
        if (string.IsNullOrEmpty(bundlePath) || !File.Exists(bundlePath))
        {
            var alt = Directory.GetFiles(extractedDir, "*", SearchOption.AllDirectories).FirstOrDefault(f => Path.GetExtension(f).Equals(".bundle", StringComparison.OrdinalIgnoreCase));
            bundlePath = alt;
        }
        if (string.IsNullOrEmpty(bundlePath)) return;

        string author = "Author: Unknown";
        var metaPath = Path.Combine(extractedDir, "dance_meta.json");
        if (File.Exists(metaPath))
        {
            try
            {
                var json = File.ReadAllText(metaPath);
                var meta = JsonUtility.FromJson<DanceMeta>(json);
                string cand = null;
                if (!string.IsNullOrWhiteSpace(meta.songAuthor)) cand = meta.songAuthor;
                else if (!string.IsNullOrWhiteSpace(meta.mmdAuthor)) cand = meta.mmdAuthor;
                if (!string.IsNullOrWhiteSpace(cand)) author = "Author: " + cand;
            }
            catch { }
        }

        var entry = new ModEntry { name = id, instance = null, localPath = mePath, extractedPath = extractedDir, type = ModType.MEDance, enabled = enable, author = author, typeText = "Type: Dance" };

        loadedMods.Add(entry);
        AddToModListUI(entry, enable);
    }

    void LoadMEObject(string mePath, string extractedDir, string id)
    {
        if (GlobalInstances.TryGetValue(id, out var existing) && existing != null)
        {
            bool state = GetSavedStateOrDefault(id, existing.activeSelf);
            existing.SetActive(state);
            string a = ReadAuthorFromModInfo(extractedDir);
            string t = ReadTypeFromModType(extractedDir, "Mod");
            GlobalBundles.TryGetValue(id, out var retained);
            var entry = new ModEntry { name = id, instance = existing, localPath = mePath, extractedPath = extractedDir, type = ModType.MEObject, enabled = state, author = a, typeText = t, retainedBundle = retained,
                                       isVoicePack = existing.GetComponentInChildren<MEVoicePack>(true) != null };
            loadedMods.Add(entry);
            AddToModListUI(entry, state);
            return;
        }

        string bundlePath = null;
        try
        {
            foreach (var file in Directory.GetFiles(extractedDir, "*.bundle", SearchOption.AllDirectories))
            {
                bundlePath = file;
                break;
            }
        }
        catch { }

        if (string.IsNullOrEmpty(bundlePath) || !File.Exists(bundlePath)) return;

        AssetBundle bundle = null;
        BundleShaders.Remember();
        try { bundle = AssetBundle.LoadFromFile(bundlePath); } catch { }
        if (bundle == null)
        {
            Debug.LogWarning("[MEModHandler] Could not load the asset bundle of mod " + id + ": " + mePath);
            return;
        }

        GameObject prefab = null;
        try { prefab = bundle.LoadAsset<GameObject>(id); } catch { }

        if (prefab == null)
        {
            var all = bundle.LoadAllAssets<GameObject>();
            if (all != null && all.Length > 0) prefab = all[0];
        }

        GameObject instance = null;
        if (prefab != null)
        {
            BundleShaders.Repair(mePath);
            try
            {
                instance = Instantiate(prefab);
                foreach (var text in instance.GetComponentsInChildren<TMP_Text>(true))
                {
                    text.font = liberationSans;
                }
            }
            catch
            {
                // eat up all errors
            }
        }

        // try { bundle.Unload(false); } catch { }

        if (instance == null)
        {
            Debug.LogWarning("[MEModHandler] Mod " + id + " has no object to create: " + mePath);
            return;
        }

        var refPathJson = Path.Combine(extractedDir, "reference_paths.json");
        var sceneLinksPath = Path.Combine(extractedDir, "scene_links.json");

        var refPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var sceneLinks = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            if (File.Exists(refPathJson))
            {
                var json = File.ReadAllText(refPathJson);
                var obj = JsonUtility.FromJson<RefPathMap>(json);
                for (int i = 0; i < obj.keys.Count; i++) refPaths[obj.keys[i]] = obj.values[i];
            }
        }
        catch { }

        try
        {
            if (File.Exists(sceneLinksPath))
            {
                var json = File.ReadAllText(sceneLinksPath);
                var obj = JsonUtility.FromJson<SceneLinkMap>(json);
                for (int i = 0; i < obj.keys.Count; i++) sceneLinks[obj.keys[i]] = obj.values[i];
            }
        }
        catch { }

        ApplyReferencePaths(instance, refPaths, sceneLinks);

        bool initialState = GetSavedStateOrDefault(id, true);
        instance.SetActive(false);
        PreloadAudioClipsFromMEVoicePack(instance);
        // voice packs replace the same sounds (and restore them when turned off): one at a time
        bool isVoicePack = instance.GetComponentInChildren<MEVoicePack>(true) != null;
        if (isVoicePack && initialState && loadedMods.Exists(m => m.isVoicePack && m.instance != null && m.instance.activeSelf))
        {
            initialState = false;
            PersistState(id, false);
            Debug.Log("[MEModHandler] Voice pack " + id + " turned off: another voice pack is on");
        }
        instance.SetActive(initialState);
        instance.name = "ME_" + id;

        GlobalInstances[id] = instance;
        GlobalBundles[id] = bundle;
        Debug.Log("[MEModHandler] Loaded mod " + id + (initialState ? "" : " (off)") + ": " + mePath);
        string a2 = ReadAuthorFromModInfo(extractedDir);
        string t2 = ReadTypeFromModType(extractedDir, "Mod");
        var entry2 = new ModEntry { name = id, instance = instance, localPath = mePath, extractedPath = extractedDir, type = ModType.MEObject, enabled = initialState, author = a2, typeText = t2, retainedBundle = bundle, isVoicePack = isVoicePack };
        loadedMods.Add(entry2);
        AddToModListUI(entry2, initialState);
    }

    void PreloadAudioClipsFromMEVoicePack(GameObject root)
    {
        var packs = root.GetComponentsInChildren<MEVoicePack>(true);
        for (int i = 0; i < packs.Length; i++)
        {
            var p = packs[i];
            var fields = typeof(MEVoicePack).GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            for (int f = 0; f < fields.Length; f++)
            {
                var ft = fields[f].FieldType;
                var val = fields[f].GetValue(p);
                if (val == null) continue;

                if (ft == typeof(AudioClip))
                {
                    var c = (AudioClip)val;
                    if (c != null && c.loadState != AudioDataLoadState.Loaded) c.LoadAudioData();
                }
                else if (typeof(System.Collections.IEnumerable).IsAssignableFrom(ft) && ft != typeof(string))
                {
                    var en = (System.Collections.IEnumerable)val;
                    foreach (var o in en)
                    {
                        var c2 = o as AudioClip;
                        if (c2 != null && c2.loadState != AudioDataLoadState.Loaded) c2.LoadAudioData();
                    }
                }
            }
        }
    }



    void ApplyReferencePaths(GameObject root, Dictionary<string, string> refPaths, Dictionary<string, string> sceneLinks)
    {
        var allBehaviours = root.GetComponentsInChildren<MonoBehaviour>(true);
        for (int b = 0; b < allBehaviours.Length; b++)
        {
            var mb = allBehaviours[b];
            if (mb == null) continue;
            var type = mb.GetType();
            var typeName = type.Name;

            foreach (var map in new[] { refPaths, sceneLinks })
            {
                foreach (var kv in map)
                {
                    if (!kv.Key.StartsWith(typeName + ".", StringComparison.Ordinal)) continue;

                    string rawPath = kv.Key.Substring(typeName.Length + 1);
                    GameObject sceneGO = GameObject.Find(kv.Value);
                    if (sceneGO == null) continue;

                    object current = mb;
                    Type currentType = type;

                    var parts = rawPath.Split('.');
                    for (int i = 0; i < parts.Length; i++)
                    {
                        string part = parts[i];
                        int listIndex = -1;

                        if (part.Contains("["))
                        {
                            int s = part.IndexOf('[');
                            int e = part.IndexOf(']');
                            listIndex = int.Parse(part.Substring(s + 1, e - s - 1));
                            part = part.Substring(0, s);
                        }

                        FieldInfo field = currentType.GetField(part, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        if (field == null) break;

                        bool isLast = (i == parts.Length - 1);

                        if (isLast)
                        {
                            if (field.FieldType == typeof(GameObject))
                                field.SetValue(current, sceneGO);
                            else if (typeof(Component).IsAssignableFrom(field.FieldType))
                            {
                                var comp = sceneGO.GetComponent(field.FieldType);
                                if (comp != null) field.SetValue(current, comp);
                            }
                        }
                        else
                        {
                            object next = field.GetValue(current);
                            if (next == null) break;

                            if (listIndex >= 0 && next is System.Collections.IList list)
                            {
                                if (listIndex >= list.Count) break;
                                current = list[listIndex];
                            }
                            else
                            {
                                current = next;
                            }

                            if (current == null) break;
                            currentType = current.GetType();
                        }
                    }
                }
            }
        }
    }

    bool GetSavedStateOrDefault(string key, bool def)
    {
        if (SaveLoadHandler.Instance == null || SaveLoadHandler.Instance.data == null) return def;
        if (SaveLoadHandler.Instance.data.modStates.TryGetValue(key, out var state)) return state;
        return def;
    }

    // The list only has the cards (and thumbnails) of the rows in view and a few around them: each mod has an empty slot
    // there, its card comes and goes with scrolling.
    const int CardsAround = 3, CardsKeptAround = 8;
    bool slotsPlaced;

    void AddToModListUI(ModEntry mod, bool initialState)
    {
        if (modEntryPrefab == null || modListContainer == null) return;
        mod.enabled = initialState;
        mod.slot = new GameObject("Mod_" + mod.name, typeof(RectTransform)).GetComponent<RectTransform>();
        mod.slot.gameObject.layer = modListContainer.gameObject.layer;
        mod.slot.SetParent(modListContainer, false);
        ApplySearch(mod);
        slotsPlaced = false;
    }

    void LateUpdate()
    {
        if (modListContainer == null || !modListContainer.gameObject.activeInHierarchy || modListContainer.parent is not RectTransform view) return;
        // (new slots are all in one place until the layout is made, usually after this)
        if (!slotsPlaced) LayoutRebuilder.ForceRebuildLayoutImmediate((RectTransform)modListContainer);
        slotsPlaced = true;
        var rect = view.rect;
        // (the rows have no height of their own, only the space between them)
        float row = 125f;
        if (modListContainer.TryGetComponent<VerticalLayoutGroup>(out var layout)) row = Mathf.Max(20f, layout.spacing);
        foreach (var mod in loadedMods)
        {
            if (mod.slot == null || !mod.slot.gameObject.activeSelf) continue;
            float y = view.InverseTransformPoint(mod.slot.position).y;
            float outside = Mathf.Max(0f, y - rect.yMax, rect.yMin - y) / row;
            if (mod.card == null && outside <= CardsAround) MakeCard(mod);
            else if (mod.card != null && outside > CardsKeptAround) DropCard(mod);
        }
    }

    void DropCard(ModEntry mod)
    {
        if (mod.card != null) Destroy(mod.card);
        if (mod.thumbnail != null)
        {
            loadedThumbnails.Remove(mod.thumbnail);
            Destroy(mod.thumbnail);
        }
        mod.card = null;
        mod.toggle = null;
        mod.thumbnail = null;
    }

    /// <summary>Turns a mod on or off, as its switch in the list does (which it may not have now).</summary>
    void SetMod(ModEntry mod, bool on)
    {
        mod.enabled = on;
        if (mod.toggle != null) mod.toggle.SetIsOnWithoutNotify(on);
        if (mod.type == ModType.MEObject)
        {
            // turning a voice pack on turns the others off first (each restores the sounds it replaced)
            if (on && mod.isVoicePack)
                foreach (var other in loadedMods.ToList())
                    if (other != mod && other.isVoicePack && other.enabled)
                        SetMod(other, false);
            if (mod.instance != null) mod.instance.SetActive(on);
            PersistState(mod.name, on);
            return;
        }
        PersistState(mod.stateKey ?? mod.name, on);
        var dance = FindFirstObjectByType<CustomDancePlayer.AvatarDanceHandler>();
        if (dance != null) dance.RescanMods();
    }

    void MakeCard(ModEntry mod)
    {
        var entry = Instantiate(modEntryPrefab, mod.slot);
        entry.name = "Card";
        var card = (RectTransform)entry.transform;
        card.anchorMin = Vector2.zero;
        card.anchorMax = Vector2.one;
        card.offsetMin = card.offsetMax = Vector2.zero;
        mod.card = entry;

        var title = FindChildByName<TMP_Text>(entry.transform, "Title");
        if (title == null)
        {
            var legacy = FindChildByName<TextMeshProUGUI>(entry.transform, "ModNameText");
            if (legacy != null) title = legacy;
        }
        if (title != null) title.text = mod.name;

        var author = FindChildByName<TMP_Text>(entry.transform, "Author");
        if (author != null) author.text = string.IsNullOrWhiteSpace(mod.author) ? "Author: Unknown" : mod.author;

        var typeLbl = FindChildByName<TMP_Text>(entry.transform, "Type");
        if (typeLbl != null) typeLbl.text = string.IsNullOrWhiteSpace(mod.typeText) ? "Type: Unknown" : mod.typeText;


        ulong workshopId = SteamWorkshop.ItemIdOf(mod.localPath);
        var workshopItem = workshopId != 0 ? SteamWorkshop.Find(workshopId) : null;
        if (workshopId != 0 && typeLbl != null) typeLbl.text += " (Workshop)";
        // a modinfo.json that doesn't parse (some have raw line breaks in the description): the Workshop page's author
        if (author != null && workshopItem != null && workshopItem.Author != "Unknown" &&
            (string.IsNullOrWhiteSpace(mod.author) || mod.author == "Author: Unknown"))
            author.text = "Author: " + workshopItem.Author;

        var preview = FindChildByName<UnityEngine.UI.RawImage>(entry.transform, "RawImage");
        mod.thumbnail = LoadThumbToRawImage(preview, workshopId != 0 ? workshopItem?.Thumbnail : GetThumbPath(mod.name));

        var tog = entry.GetComponentInChildren<Toggle>(true);
        if (tog != null)
        {
            tog.SetIsOnWithoutNotify(mod.enabled);
            mod.toggle = tog;
            tog.onValueChanged.AddListener(a => SetMod(mod, a));
        }

        var removeBtn = FindChildByName<Button>(entry.transform, "Remove");
        if (removeBtn != null)
        {
            var rm = removeBtn.GetComponent<ModRemoveButton>();
            if (rm != null)
            {
                rm.button = removeBtn;
                rm.filePath = mod.localPath;
                rm.workshopId = workshopId;
            }
            else
            {
                removeBtn.onClick.AddListener(() =>
                {
                    RemoveMod(mod);
                });
            }
        }
    }
    
    void PersistState(string name, bool a)
    {
        if (SaveLoadHandler.Instance != null && SaveLoadHandler.Instance.data != null)
        {
            SaveLoadHandler.Instance.data.modStates[name] = a;
            SaveLoadHandler.Instance.SaveToDisk();
        }
    }

    void RemoveMod(ModEntry mod)
    {
        if (mod.retainedBundle != null)
        {
            try { mod.retainedBundle.Unload(true); } catch { }
            mod.retainedBundle = null;
        }
        if (mod.type == ModType.MEObject)
        {

            if (mod.instance != null) Destroy(mod.instance);
            if (GlobalInstances.TryGetValue(mod.name, out var go) && go == mod.instance) GlobalInstances.Remove(mod.name);
            GlobalBundles.Remove(mod.name);
        }

        ulong workshopId = SteamWorkshop.ItemIdOf(mod.localPath);
        if (workshopId != 0)
        {
            // Steam owns the file (and would download it again): hide the item, unsubscribe in Steam
            SteamWorkshop.Hide(workshopId);
        }
        else
        {
            try
            {
                if (File.Exists(mod.localPath)) File.Delete(mod.localPath);
                if (mod.type == ModType.Vmd) VmdSong.RemoveCompanions(mod.localPath);
            }
            catch { }
            try
            {
                string thumb = GetThumbPath(mod.name);
                if (File.Exists(thumb)) File.Delete(thumb);
            }
            catch { }
        }
        try { if (!string.IsNullOrEmpty(mod.extractedPath) && Directory.Exists(mod.extractedPath)) Directory.Delete(mod.extractedPath, true); } catch { }

        loadedMods.Remove(mod);
        if (mod.slot != null) Destroy(mod.slot.gameObject);

        var dance = FindFirstObjectByType<CustomDancePlayer.AvatarDanceHandler>();
        if (dance != null) dance.RescanMods();

        LoadAllModsInFolder();
    }

    T FindChildByName<T>(Transform root, string name) where T : Component
    {
        if (root == null || string.IsNullOrEmpty(name)) return null;
        var trs = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < trs.Length; i++)
            if (trs[i].name == name) return trs[i].GetComponent<T>();
        return null;
    }

    Type ResolveType(string name)
    {
        var t = Type.GetType(name);
        if (t != null) return t;
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            t = asm.GetType(name);
            if (t != null) return t;
        }
        return null;
    }

    [Serializable] class ModEntry { public string name; public string stateKey; public GameObject instance; public string localPath; public string extractedPath; public ModType type; public bool enabled; public string author; public string typeText; public AssetBundle retainedBundle; public bool isVoicePack; public Toggle toggle; public RectTransform slot; public GameObject card; public Texture2D thumbnail; }
    [Serializable] class ModInfo { public string name; public string author; public string description; public string weblink; public string buildTarget; public string timestamp; }
    [Serializable] class ModTypeInfo { public string type; }

    enum ModType { MEObject, Unity3D, MEDance, Vmd }
    [Serializable] class RefPathMap { public List<string> keys = new List<string>(); public List<string> values = new List<string>(); }
    [Serializable] class SceneLinkMap { public List<string> keys = new List<string>(); public List<string> values = new List<string>(); }

    [Serializable]
    class DanceMeta
    {
        public string songName;
        public string songAuthor;
        public string mmdAuthor;
        public float songLength;
        public string placeholderClipName;
    }

    string ReadAuthorFromModInfo(string dir)
    {
        try
        {
            var p = Path.Combine(dir, "modinfo.json");
            if (File.Exists(p))
            {
                var json = File.ReadAllText(p);
                var info = JsonUtility.FromJson<ModInfo>(json);
                if (info != null && !string.IsNullOrWhiteSpace(info.author)) return "Author: " + info.author.Trim();
            }
        }
        catch { }
        return "Author: Unknown";
    }

    string ReadTypeFromModType(string dir, string fallback)
    {
        try
        {
            var p = Path.Combine(dir, "mod_type.json");
            if (File.Exists(p))
            {
                var json = File.ReadAllText(p);
                var ti = JsonUtility.FromJson<ModTypeInfo>(json);
                if (ti != null && !string.IsNullOrWhiteSpace(ti.type)) return "Type: " + ti.type.Trim();
            }
        }
        catch { }
        return "Type: " + fallback;
    }


    string GetThumbPath(string modName)
    {
        return Path.Combine(Application.persistentDataPath, "Thumbnails", modName + "_thumb.png");
    }

    Texture2D LoadThumbToRawImage(UnityEngine.UI.RawImage img, string p)
    {
        if (img == null || string.IsNullOrEmpty(p)) return null;
        if (!File.Exists(p)) return null;
        var bytes = File.ReadAllBytes(p);
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        tex.LoadImage(bytes);
        loadedThumbnails.Add(tex);
        img.texture = tex;
        return tex;
    }
}