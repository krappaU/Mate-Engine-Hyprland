using System.Collections.Generic;
using System.IO;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Newtonsoft.Json;
using System.Linq;
using System;

public class AvatarLibraryMenu : MonoBehaviour
{
    [Header("Default Model")]
    public GameObject defaultAvatarPrefab;
    public Texture2D defaultAvatarThumbnail;
    public string defaultAvatarDisplayName = "Zome";
    public string defaultAvatarAuthor = "Yorshka";
    public string defaultAvatarVersion = "1.0";
    public string defaultAvatarFileType = "Built-in";


    [Header("UI References")]
    public GameObject avatarItemPrefab;
    public GameObject avatarItemPrefabDLC;
    public Transform contentParent;
    public GameObject libraryPanel;

    [Header("DLC Avatars")]
    public List<DLCEntry> dlcAvatars = new List<DLCEntry>();

    private Coroutine liveUpdateRoutine;
    [SerializeField] private float liveUpdateInterval = 3f;


    private string avatarsJsonPath => Path.Combine(Application.persistentDataPath, "avatars.json");
    private string thumbnailsFolder => Path.Combine(Application.persistentDataPath, "Thumbnails");

    private List<AvatarEntry> avatarEntries = new List<AvatarEntry>();

    [System.Serializable]
    public class DLCEntry
    {
        // A direct reference makes Unity load the avatar (meshes, textures) with the scene, in every instance, whether
        // it is shown or not: bundled avatars are loaded from Resources when picked instead.
        public GameObject prefab;
        [Tooltip("Path under a Resources folder, loaded when the avatar is picked (instead of the prefab reference)")]
        public string resourcePath;
        [Tooltip("Shown in the library without loading the avatar")]
        public int polygonCount;
        public string displayName;
        public string author;
        public string version;
        public string fileType;
        public Texture2D thumbnail;

        public bool Exists => prefab != null || !string.IsNullOrEmpty(resourcePath);

        /// <summary>The name a selection is saved under (the prefab's name).</summary>
        public string PrefabName => prefab != null ? prefab.name : System.IO.Path.GetFileName(resourcePath);

        public GameObject LoadPrefab() => prefab != null ? prefab :
            string.IsNullOrEmpty(resourcePath) ? null : Resources.Load<GameObject>(resourcePath);
    }

    [System.Serializable]
    public class AvatarEntry
    {
        public string displayName;
        public string author;
        public string version;
        public string fileType;
        public string filePath;
        public string thumbnailPath;
        public int polygonCount;
        public bool isSteamWorkshop = false;
        public ulong steamFileId = 0;
        public bool isNSFW = false;

        public bool isOwner = false;
    }


    private void Start()
    {
        if (!Directory.Exists(thumbnailsFolder))
            Directory.CreateDirectory(thumbnailsFolder);

        LoadAvatarList();
        RefreshUI();
        AddWorkshopRefresh();
    }

    // thumbnails loaded from disk, destroyed when the list is rebuilt
    private readonly List<Texture2D> loadedThumbnails = new List<Texture2D>();

    private Button workshopRefreshButton;

    /// <summary>
    /// A Refresh button at the top of the list (outside its layout, which spaces the rows; the rows are moved down
    /// to make room), and a rescan of the Steam Workshop folders whenever the library opens.
    /// </summary>
    private void AddWorkshopRefresh()
    {
        if (libraryPanel == null || contentParent == null) return;
        libraryPanel.AddComponent<SteamWorkshop.OnEnableHook>().Enabled = SteamWorkshop.RefreshIfChanged;

        var modHandler = FindFirstObjectByType<MEModHandler>(FindObjectsInactive.Include);
        var template = modHandler != null ? modHandler.loadModButton : null;
        if (template == null) return;

        const float strip = 52f;
        var layout = contentParent.GetComponent<VerticalLayoutGroup>();
        if (layout != null)
        {
            layout.padding.top += (int)strip;
            LayoutRebuilder.MarkLayoutForRebuild((RectTransform)contentParent);
        }

        // the template is scaled down (and stretches with its panel): keep its scale and its current size
        var size = ((RectTransform)template.transform).rect.size;
        var button = SteamWorkshop.MakeRefreshButton(template, contentParent);
        if (button == null) return;
        workshopRefreshButton = button;
        button.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
        var brt = (RectTransform)button.transform;
        float scale = brt.localScale.y;
        brt.anchorMin = brt.anchorMax = brt.pivot = new Vector2(1f, 1f);
        brt.sizeDelta = size;
        brt.anchoredPosition = new Vector2(-24f, -(strip - size.y * scale) / 2f);
    }

    public void OpenLibrary()
    {
        libraryPanel.SetActive(true);
        
        if (liveUpdateRoutine != null) StopCoroutine(liveUpdateRoutine);
    }

    public void CloseLibrary()
    {
        libraryPanel.SetActive(false);
        if (liveUpdateRoutine != null) { StopCoroutine(liveUpdateRoutine); liveUpdateRoutine = null; }
    }

    private void LoadAvatarList()
    {
        avatarEntries.Clear();

        if (File.Exists(avatarsJsonPath))
        {
            try
            {
                string json = File.ReadAllText(avatarsJsonPath);
                avatarEntries = JsonConvert.DeserializeObject<List<AvatarEntry>>(json);
            }
            catch (System.Exception e)
            {
                Debug.LogError("[AvatarLibraryMenu] Failed to load avatars.json: " + e.Message);
            }
        }

        avatarEntries ??= new List<AvatarEntry>();

        try
        {
            string workshopDir = Path.GetFullPath(Path.Combine(Application.persistentDataPath, "Steam Workshop"));
            bool changed = MergeWorkshopModels();

            foreach (var e in avatarEntries)
            {
                if (!e.isOwner && !e.isSteamWorkshop)
                {
                    string full = string.IsNullOrEmpty(e.filePath) ? "" : Path.GetFullPath(e.filePath);
                    bool isLocal = !string.IsNullOrEmpty(full) && File.Exists(full) &&
                                   !full.StartsWith(workshopDir, StringComparison.OrdinalIgnoreCase);

                    if (e.steamFileId == 0 && isLocal)
                    {
                        e.isOwner = true;
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                string newJson = JsonConvert.SerializeObject(avatarEntries, Formatting.Indented);
                File.WriteAllText(avatarsJsonPath, newJson);
            }
        }
        catch { }
    }

    /// <summary>
    /// Brings the library in line with the Steam Workshop folders: adds downloaded models, marks entries whose file
    /// is in a Workshop folder (also ones imported by hand from there) as Workshop items, and drops Workshop entries
    /// that were hidden or unsubscribed. Returns whether the list changed.
    /// </summary>
    private bool MergeWorkshopModels()
    {
        SteamWorkshop.Refresh();
        bool changed = false;
        var known = new HashSet<ulong>();

        for (int i = avatarEntries.Count - 1; i >= 0; i--)
        {
            var e = avatarEntries[i];
            ulong id = SteamWorkshop.ItemIdOf(e.filePath);
            if (id == 0) continue;

            var item = SteamWorkshop.Find(id);
            if (!File.Exists(e.filePath) && item != null && !item.IsMod)
            {
                // moved library: follow the item
                e.filePath = item.File;
                if (!string.IsNullOrEmpty(item.Thumbnail)) e.thumbnailPath = item.Thumbnail;
                changed = true;
            }
            if (!File.Exists(e.filePath) || SteamWorkshop.IsHidden(id) || !known.Add(id))
            {
                avatarEntries.RemoveAt(i);
                changed = true;
                continue;
            }
            if (!e.isSteamWorkshop || e.steamFileId != id || e.isOwner)
            {
                e.isSteamWorkshop = true;
                e.steamFileId = id;
                e.isOwner = false;
                changed = true;
            }
        }

        foreach (var item in SteamWorkshop.Models())
        {
            if (known.Contains(item.Id)) continue;
            avatarEntries.Add(WorkshopEntry(item));
            changed = true;
        }
        return changed;
    }

    private static AvatarEntry WorkshopEntry(SteamWorkshop.Item item) => new AvatarEntry
    {
        displayName = item.Title,
        author = item.Author,
        version = item.Version,
        fileType = item.FileType,
        filePath = item.File,
        thumbnailPath = item.Thumbnail,
        polygonCount = item.PolygonCount,
        isSteamWorkshop = true,
        steamFileId = item.Id,
        isNSFW = item.IsNSFW,
        isOwner = false,
    };


    private void RefreshUI()
    {
        foreach (Transform child in contentParent)
            if (workshopRefreshButton == null || child != workshopRefreshButton.transform)
                Destroy(child.gameObject);
        foreach (var tex in loadedThumbnails)
            if (tex != null) Destroy(tex);
        loadedThumbnails.Clear();
        if (defaultAvatarPrefab != null)
        {
            GameObject item = Instantiate(
                avatarItemPrefabDLC != null ? avatarItemPrefabDLC : avatarItemPrefab,
                contentParent
            );
            SetupDefaultAvatarItem(item);
        }

        foreach (var dlc in dlcAvatars)
        {
            if (!dlc.Exists) continue;
            GameObject item = Instantiate(avatarItemPrefabDLC != null ? avatarItemPrefabDLC : avatarItemPrefab, contentParent);
            SetupDLCItem(item, dlc);
        }
        foreach (var entry in avatarEntries)
        {
            GameObject item = Instantiate(avatarItemPrefab, contentParent);
            SetupAvatarItem(item, entry);
        }
    }


    private void SetupDefaultAvatarItem(GameObject item)
    {
        RawImage thumbnail = item.transform.Find("RawImage").GetComponent<RawImage>();
        TMP_Text titleText = item.transform.Find("Title").GetComponent<TMP_Text>();
        TMP_Text authorText = item.transform.Find("Author").GetComponent<TMP_Text>();
        TMP_Text versionText = item.transform.Find("Version").GetComponent<TMP_Text>();
        TMP_Text fileTypeText = item.transform.Find("File Type").GetComponent<TMP_Text>();
        TMP_Text polygonText = item.transform.Find("Polygons")?.GetComponent<TMP_Text>();
        Button loadButton = item.transform.Find("Button").GetComponent<Button>();

        if (thumbnail != null && defaultAvatarThumbnail != null)
            thumbnail.texture = defaultAvatarThumbnail;
        if (titleText != null) titleText.text = "Name: " + defaultAvatarDisplayName;
        if (authorText != null) authorText.text = "Author: " + defaultAvatarAuthor;
        if (versionText != null) versionText.text = "Version: " + defaultAvatarVersion;
        if (fileTypeText != null) fileTypeText.text = "Format: " + defaultAvatarFileType;
        if (polygonText != null && defaultAvatarPrefab != null)
        {
            int polyCount = 0;
            foreach (var mesh in defaultAvatarPrefab.GetComponentsInChildren<MeshFilter>(true))
                if (mesh.sharedMesh != null) polyCount += mesh.sharedMesh.triangles.Length / 3;
            foreach (var smr in defaultAvatarPrefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (smr.sharedMesh != null) polyCount += smr.sharedMesh.triangles.Length / 3;
            polygonText.text = "Polygons: " + polyCount;
        }
        loadButton.onClick.RemoveAllListeners();
        loadButton.onClick.AddListener(() => {
            var loader = FindFirstObjectByType<VRMLoader>();
            if (loader != null)
                loader.ActivateDefaultModel();
        });
    }




    private void SetupDLCItem(GameObject item, DLCEntry dlc)
    {
        RawImage thumbnail = item.transform.Find("RawImage").GetComponent<RawImage>();
        TMP_Text titleText = item.transform.Find("Title").GetComponent<TMP_Text>();
        TMP_Text authorText = item.transform.Find("Author").GetComponent<TMP_Text>();
        TMP_Text versionText = item.transform.Find("Version").GetComponent<TMP_Text>();
        TMP_Text fileTypeText = item.transform.Find("File Type").GetComponent<TMP_Text>();
        TMP_Text polygonText = item.transform.Find("Polygons")?.GetComponent<TMP_Text>();
        Button loadButton = item.transform.Find("Button").GetComponent<Button>();

        if (titleText != null) titleText.text = "Name: " + (!string.IsNullOrEmpty(dlc.displayName) ? dlc.displayName : dlc.PrefabName);
        if (authorText != null) authorText.text = "Author: " + dlc.author;
        if (versionText != null) versionText.text = "Version: " + dlc.version;
        if (fileTypeText != null) fileTypeText.text = "Format: " + dlc.fileType;

        int polyCount = dlc.polygonCount;
        if (dlc.prefab != null)
        {
            polyCount = 0;
            foreach (var mesh in dlc.prefab.GetComponentsInChildren<MeshFilter>(true))
                if (mesh.sharedMesh != null) polyCount += mesh.sharedMesh.triangles.Length / 3;
            foreach (var smr in dlc.prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (smr.sharedMesh != null) polyCount += smr.sharedMesh.triangles.Length / 3;
        }
        if (polygonText != null) polygonText.text = "Polygons: " + polyCount;

        if (thumbnail != null && dlc.thumbnail != null)
        {
            thumbnail.texture = dlc.thumbnail;
        }

        loadButton.onClick.RemoveAllListeners();
        loadButton.onClick.AddListener(() => LoadAvatar(dlc.PrefabName));
    }

    private void SetupAvatarItem(GameObject item, AvatarEntry entry)
    {
        RawImage thumbnail = item.transform.Find("RawImage").GetComponent<RawImage>();
        TMP_Text titleText = item.transform.Find("Title").GetComponent<TMP_Text>();
        TMP_Text authorText = item.transform.Find("Author").GetComponent<TMP_Text>();
        TMP_Text versionText = item.transform.Find("Version").GetComponent<TMP_Text>();
        TMP_Text fileTypeText = item.transform.Find("File Type").GetComponent<TMP_Text>();
        TMP_Text polygonText = item.transform.Find("Polygons")?.GetComponent<TMP_Text>();
        Button loadButton = item.transform.Find("Button").GetComponent<Button>();
        Button removeButton = item.transform.Find("Remove").GetComponent<Button>();
        Button locateButton = item.transform.Find("Locate")?.GetComponent<Button>(); 
        Toggle nsfwToggle = item.transform.Find("NSFW")?.GetComponent<Toggle>();
        if (nsfwToggle != null)
        {
            nsfwToggle.isOn = entry.isNSFW;
            nsfwToggle.onValueChanged.RemoveAllListeners();
            nsfwToggle.onValueChanged.AddListener((val) =>
            {
                entry.isNSFW = val;
                var match = avatarEntries.FirstOrDefault(e => e.filePath == entry.filePath);
                if (match != null)
                {
                    match.isNSFW = val;
                    SaveAvatars();
                }
            });

        }

        if (titleText != null) titleText.text = "Name: " + entry.displayName;
        if (authorText != null) authorText.text = "Author: " + entry.author;
        if (versionText != null) versionText.text = "Version: " + entry.version;
        if (fileTypeText != null) fileTypeText.text = "Format: " + (entry.isSteamWorkshop ? "Steam " : "") + entry.fileType;
        if (polygonText != null) polygonText.text = "Polygons: " + entry.polygonCount;

        if (thumbnail != null && File.Exists(entry.thumbnailPath))
        {
            byte[] imageBytes = File.ReadAllBytes(entry.thumbnailPath);
            Texture2D tex = new Texture2D(2, 2);
            tex.LoadImage(imageBytes);
            thumbnail.texture = tex;
            loadedThumbnails.Add(tex);
        }

        loadButton.onClick.RemoveAllListeners();
        loadButton.onClick.AddListener(() => LoadAvatar(entry.filePath));
        var holdHandler = removeButton.GetComponent<DeleteButtonHoldHandler>();
        if (holdHandler == null)
            holdHandler = removeButton.gameObject.AddComponent<DeleteButtonHoldHandler>();
        holdHandler.entry = entry;
        holdHandler.labelText = removeButton.GetComponentInChildren<TMP_Text>();
        holdHandler.audioSource = item.GetComponentInChildren<AudioSource>();

        if (locateButton != null) locateButton.gameObject.SetActive(entry.isOwner || entry.isSteamWorkshop);
        if (locateButton != null && locateButton.gameObject.activeSelf)
        {
            locateButton.onClick.RemoveAllListeners();
            locateButton.onClick.AddListener(() =>
            {
                Application.OpenURL(Path.GetDirectoryName(entry.filePath));
            });
        }
    }



    private void LoadAvatar(string path)
    {
        var loader = FindFirstObjectByType<VRMLoader>();
        if (loader != null)
        {
            loader.LoadVRM(path);
        }
        else
        {
            Debug.LogError("[AvatarLibraryMenu] VRMLoader not found in scene!");
        }
    }

    private static string nameKey, nameFound;
    private static DateTime nameRead;

    /// <summary>What the avatar saved as <paramref name="model"/> (selectedModelPath; empty: the default one) is called, or null.</summary>
    public static string NameOf(string model)
    {
        var library = FindFirstObjectByType<AvatarLibraryMenu>(FindObjectsInactive.Include);
        if (string.IsNullOrEmpty(model)) return library != null ? library.defaultAvatarDisplayName : null;
        var dlc = library != null ? library.dlcAvatars.Find(d => d.Exists && d.PrefabName == model) : null;
        if (dlc != null) return string.IsNullOrEmpty(dlc.displayName) ? dlc.PrefabName : dlc.displayName;

        // the list on disk: the one here is only as new as the library's last look
        string path = Path.Combine(Application.persistentDataPath, "avatars.json");
        var written = File.GetLastWriteTimeUtc(path);
        if (model != nameKey || written != nameRead)
        {
            string found = null;
            try
            {
                if (File.Exists(path))
                    found = JsonConvert.DeserializeObject<List<AvatarEntry>>(File.ReadAllText(path))?.Find(e => e.filePath == model)?.displayName;
            }
            catch (Exception e) { Debug.LogWarning("[AvatarLibraryMenu] cannot read avatars.json: " + e.Message); }
            (nameKey, nameRead, nameFound) = (model, written, found);
        }
        return string.IsNullOrWhiteSpace(nameFound) ? Path.GetFileNameWithoutExtension(model) : nameFound;
    }

    public static void AddAvatarToLibrary(string displayName, string author, string version, string fileType, string filePath, Texture2D thumbnail, int polygonCount)
    {
        string avatarsJsonPath = Path.Combine(Application.persistentDataPath, "avatars.json");
        string thumbnailsFolder = Path.Combine(Application.persistentDataPath, "Thumbnails");

        if (!Directory.Exists(thumbnailsFolder))
            Directory.CreateDirectory(thumbnailsFolder);

        List<AvatarEntry> entries = new List<AvatarEntry>();

        if (File.Exists(avatarsJsonPath))
        {
            try
            {
                string json = File.ReadAllText(avatarsJsonPath);
                entries = JsonConvert.DeserializeObject<List<AvatarEntry>>(json);
            }
            catch { }
        }
        string thumbnailPath = Path.Combine(thumbnailsFolder, ThumbnailName(filePath));
        var listed = entries.Find(e => e.filePath == filePath);
        if (listed != null)
        {
            if (FillIn(listed, displayName, version, fileType, thumbnail, thumbnailPath, polygonCount))
                File.WriteAllText(avatarsJsonPath, JsonConvert.SerializeObject(entries, Formatting.Indented));
            Debug.Log($"[AvatarLibraryMenu] VRM already exists in library, skipping: {displayName}");
            return;
        }

        ulong workshopId = SteamWorkshop.ItemIdOf(filePath);
        if (workshopId != 0)
        {
            // loaded from a Workshop folder (picked by hand, or the saved model): show the item again if it was hidden
            // and list it as a Workshop item
            SteamWorkshop.Unhide(workshopId);
            if (entries.Exists(e => SteamWorkshop.ItemIdOf(e.filePath) == workshopId)) return;
            var item = SteamWorkshop.Find(workshopId);
            if (item != null && !item.IsMod && item.File == filePath)
            {
                var entry = WorkshopEntry(item);
                FillIn(entry, displayName, version, fileType, thumbnail, thumbnailPath, polygonCount);
                entries.Add(entry);
                File.WriteAllText(avatarsJsonPath, JsonConvert.SerializeObject(entries, Formatting.Indented));
                return;
            }
        }

        if (thumbnail != null)
        {
            File.WriteAllBytes(thumbnailPath, thumbnail.EncodeToPNG());
        }

        AvatarEntry newEntry = new AvatarEntry
        {
            displayName = displayName,
            author = author,
            version = version,
            fileType = fileType,
            filePath = filePath,
            thumbnailPath = thumbnailPath,
            polygonCount = polygonCount,
            isNSFW = false,
            isSteamWorkshop = workshopId != 0,
            steamFileId = workshopId,
            isOwner = workshopId == 0
        };


        entries.Add(newEntry);

        string newJson = JsonConvert.SerializeObject(entries, Formatting.Indented);
        File.WriteAllText(avatarsJsonPath, newJson);
    }

    // (many MMD models are called model.pmx: theirs are told apart by their path)
    private static string ThumbnailName(string filePath)
    {
        string name = Path.GetFileNameWithoutExtension(filePath);
        if (MateEngine.Mmd.MmdWorkshop.IsPmx(filePath)) name += "_" + Hash128.Compute(filePath);
        return name + "_thumb.png";
    }

    /// <summary>What a Workshop item's own files didn't tell, now that the model is loaded: an MMD model's name and picture.</summary>
    private static bool FillIn(AvatarEntry entry, string displayName, string version, string fileType, Texture2D thumbnail, string thumbnailPath, int polygonCount)
    {
        if (!MateEngine.Mmd.MmdWorkshop.IsPmx(entry.filePath)) return false;
        bool changed = false;
        if (entry.displayName == Path.GetFileNameWithoutExtension(entry.filePath) && entry.displayName != displayName)
        {
            entry.displayName = displayName;
            changed = true;
        }
        if (string.IsNullOrEmpty(entry.version) || entry.version == "Unknown")
        {
            entry.version = version;
            entry.fileType = fileType;
            changed = true;
        }
        if (entry.polygonCount == 0 && polygonCount > 0)
        {
            entry.polygonCount = polygonCount;
            changed = true;
        }
        if (thumbnail != null && !File.Exists(entry.thumbnailPath))
        {
            File.WriteAllBytes(thumbnailPath, thumbnail.EncodeToPNG());
            entry.thumbnailPath = thumbnailPath;
            changed = true;
        }
        return changed;
    }

    public void ReloadAvatars()
    {
        LoadAvatarList();
        RefreshUI();
    }

    private void RemoveAvatar(AvatarEntry entryToRemove)
    {
        string avatarsJsonPath = Path.Combine(Application.persistentDataPath, "avatars.json");

        if (!File.Exists(avatarsJsonPath))
            return;

        List<AvatarEntry> entries = new List<AvatarEntry>();

        try
        {
            string json = File.ReadAllText(avatarsJsonPath);
            entries = JsonConvert.DeserializeObject<List<AvatarEntry>>(json);
        }
        catch { }

        entries = entries.Where(e => e.filePath != entryToRemove.filePath).ToList();

        // Steam owns Workshop files (and would download them again): hide the item instead, unsubscribe in Steam
        ulong workshopId = SteamWorkshop.ItemIdOf(entryToRemove.filePath);
        if (workshopId != 0)
        {
            SteamWorkshop.Hide(workshopId);
            Debug.Log("[AvatarLibraryMenu] Hid Workshop model " + workshopId + ": " + entryToRemove.filePath);
        }

        if (File.Exists(entryToRemove.thumbnailPath) && !SteamWorkshop.IsWorkshopFile(entryToRemove.thumbnailPath))
        {
            try
            {
                File.Delete(entryToRemove.thumbnailPath);
            }
            catch { }
        }

        string newJson = JsonConvert.SerializeObject(entries, Formatting.Indented);
        File.WriteAllText(avatarsJsonPath, newJson);

        ReloadAvatars();
    }
    private void SaveAvatars()
    {
        string avatarsJsonPath = Path.Combine(Application.persistentDataPath, "avatars.json");
        string newJson = JsonConvert.SerializeObject(avatarEntries, Formatting.Indented);
        File.WriteAllText(avatarsJsonPath, newJson);
    }

}