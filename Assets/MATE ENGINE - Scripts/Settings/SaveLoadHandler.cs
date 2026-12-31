using UnityEngine;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using System;

public class SaveLoadHandler : MonoBehaviour
{
    public static SaveLoadHandler Instance { get; private set; }

    public SettingsData data;
    
    public bool safeMode, noProfile;

    // Multi-Instance Variablen
    private static string fileName = "settings.json";
    private static string customDataDir = null;

    private string BaseDir => string.IsNullOrEmpty(customDataDir)
        ? Application.persistentDataPath
        : Path.Combine(Application.persistentDataPath, customDataDir);

    private string FilePath => Path.Combine(BaseDir, fileName);

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);

        // Kommandozeilen-Argumente lesen
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].Equals("--savefile", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                fileName = args[i + 1].Trim('"');

            if (args[i].Equals("--datadir", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                customDataDir = args[i + 1].Trim('"');
            
            if (args[i].Equals("--safemode"))
                safeMode = true;
            
            if (args[i].Equals("--reset-settings"))
                noProfile = true;
        }

        LoadFromDisk();
        ApplyAllSettingsToAllAvatars();

        var theme = FindFirstObjectByType<ThemeManager>();
        if (theme != null)
        {
            theme.SetHue(data.uiHueShift);
            theme.SetSaturation(data.uiSaturation);
        }


        var limiters = FindObjectsByType<FPSLimiter>(FindObjectsSortMode.None);
        foreach (var limiter in limiters)
        {
            limiter.targetFPS = data.fpsLimit;
            limiter.ApplyFPSLimit();
        }
    }

    // Speichern
    public void SaveToDisk()
    {
        try
        {
            string dir = Path.GetDirectoryName(FilePath);
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            string json = JsonConvert.SerializeObject(data, Formatting.Indented);
            File.WriteAllText(FilePath, json);
            Debug.Log("[SaveLoadHandler] Saved settings to: " + FilePath);
        }
        catch (Exception e)
        {
            Debug.LogError("[SaveLoadHandler] Failed to save: " + e);
        }
    }

    // Laden
    public void LoadFromDisk()
    {
        if (File.Exists(FilePath) && !noProfile)
        {
            try
            {
                string json = File.ReadAllText(FilePath);
                data = JsonConvert.DeserializeObject<SettingsData>(json);
            }
            catch
            {
                data = new SettingsData();
            }
        }
        else
        {
            if (safeMode) Debug.Log("[SaveLoadHandler] Entering Safe Mode...");
            if (noProfile) Debug.Log("[SaveLoadHandler] Using default profile...");
            data = new SettingsData();
        }
        MigrateAfterLoad();
    }


    /// <summary>The animations one model doesn't use: its path (selectedModelPath, "default" for none) and the clips.</summary>
    [Serializable]
    public class ModelAnimations
    {
        public string model;
        public List<string> off = new List<string>();
    }

    /// <summary>One model's AI system prompt: its path (selectedModelPath, "default" for none) and the prompt.</summary>
    [Serializable]
    public class ModelPrompt
    {
        public string model;
        public string prompt;
    }

    [Serializable]
    public class SettingsData
    {
        public enum WindowSizeState { Normal, Big, Small }
        public WindowSizeState windowSizeState = WindowSizeState.Normal;

        public float soundThreshold = 0.2f;
        public float idleSwitchTime = 10f;
        public float idleTransitionTime = 1f;
        public bool enableDanceSwitch = false;
        public float danceSwitchTime = 15f;
        public float danceTransitionTime = 2f;
        public float avatarSize = 1.0f;
        public bool enableDancing = true;
        public bool enableMouseTracking = true;
        public int fpsLimit = 90;
        public bool isTopmost = true;

        public List<string> allowedApps = new();
        public bool bloom = false;
        public bool desktopAmbient = false;
        public bool dayNight = true;

        public bool enableParticles = true;
        public float petVolume = 1f;
        public float effectsVolume = 1f;
        public float menuVolume = 1f;

        public float headBlend = 0.7f;
        public float eyeBlend = 1f;
        public float spineBlend = 0.5f;

        public bool enableHandHolding = true;
        public bool enableWindowSitting = false;
        public bool ambientOcclusion = false;

        public float uiHueShift = 0f;
        public float uiSaturation = 1.0f;

        public bool enableDiscordRPC = true;

        public bool tutorialDone = false;

        public string selectedLocaleCode = "en";
        public bool enableIK = true;

        public int bigScreenScreenSaverTimeoutIndex = 0;
        public bool bigScreenScreenSaverEnabled = false;
        public float windowSitYOffset = 0f;

        public Dictionary<string, float> lightIntensities = new();
        public Dictionary<string, float> lightSaturations = new();
        public Dictionary<string, float> lightHues = new();
        public Dictionary<string, bool> groupToggles = new();

        public Dictionary<string, bool> modStates = new();
        // Steam Workshop items removed in the app (Steam owns their files, so they are hidden, not deleted)
        public List<ulong> hiddenWorkshopItems = new();
        public int graphicsQualityLevel = 1;
        public Dictionary<string, bool> accessoryStates = new();

        [JsonProperty("startWithX11")] public bool startWithSession = false; // (its name in the settings files)
        public bool enableRandomMessages = false;

        public string selectedModelPath = "";
        public int contextLength = 4096;
        public bool enableHusbandoMode = false;
        public bool enableAutoMemoryTrim = false;

        public int settingsVersion = 0;
        public bool alarmsEnabled = true;
        public bool enableMinecraftMessages = false;

        public string selectedParticleTheme = "Standard";
        public bool enableFeedSystem = false;
        public bool enableRandomAvatar = false;
        public bool verboseDiscordRPCLog = false;
        public string ollamaModel = string.Empty;
        // parameters added to the requests to Ollama, one "name = value" per line (Ollama.ParseParameters)
        public string ollamaParameters = string.Empty;
        // OpenAI-compatible API (OpenAI, llama-swap): base URL (empty: the default), key and model
        public string openAiBaseUrl = string.Empty;
        public string openAiApiKey = string.Empty;
        public string openAiModel = string.Empty;
        // request parameters added to OpenAI's requests, one "name = value" per line (OpenAICompatible.ParseParameters)
        public string openAiParameters = string.Empty;
        public string llamaSwapBaseUrl = string.Empty;
        public string llamaSwapApiKey = string.Empty;
        public string llamaSwapModel = string.Empty;
        // request parameters added to llama-swap's requests
        public string llamaSwapParameters = string.Empty;
        // chat engine when the chat opens: "ask", "llmunity", "ollama", "openai" or "llamaswap" (ChatEngineSelector)
        public string chatEngine = "ask";
        // reactions (AvatarRandomMessages): written by the chat's engine instead of the preset lines (not while that is "ask")
        public bool llmReactions = false;
        // model for the reactions; empty: the chat's model (one per remote engine)
        public string reactionModel = string.Empty;
        public string reactionOpenAiModel = string.Empty;
        public string reactionLlamaSwapModel = string.Empty;
        // reaction tuning (Settings > AI > Reaction settings)
        public bool reactionIdleLines = true;
        public float reactionIdleInterval = 30f;
        public int reactionIdleChance = 50;
        public bool reactionWelcomeBack = true;
        public float reactionAwayMinutes = 5f;
        public int reactionPoseChance = 60;
        public float reactionPoseCooldown = 20f;
        public float reactionSpacing = 8f;
        public bool reactionTouch = true;
        public float reactionTouchDwell = 1.5f;
        public float reactionTouchCooldown = 45f;
        public float reactionBubbleSeconds = 10f;
        public float reactionOllamaInterval = 3f;
        public float reactionOllamaTimeout = 15f;
        // her last lines sent with each request (so she doesn't repeat herself); also how many lines the time is left
        // out of the prompt after she mentioned it
        public int reactionRecentLines = 6;
        // tell the AI the app and title of the window the user works in (the focused one)
        public bool reactionFocusedWindow = true;
        public bool allowHyprlandMonitorSitting = false;
        // native Wayland on Hyprland: show the avatar on every workspace instead of the one it was dropped on
        public bool hyprlandShowOnAllWorkspaces = false;
        // Hyprland: windows tagged "nobar" have no hyprbars title bar (for sitting on them)
        public bool hyprlandNoBarTag = false;
        // "Move on her own": now and then she changes pose, or floats to another seat or a monitor's bottom (AvatarAutoMove)
        public bool enableAutoMove = false;
        // ... also to what other monitors show (their workspaces); otherwise only on her monitor
        public bool autoMoveOtherMonitors = false;
        // moving on her own she may also go to hide at a screen's side edge, peeking out
        public bool autoMovePeek = true;
        // ... or lie down on her bed (the macaron), which floats somewhere on the screen with her
        public bool autoMoveBed = true;
        // ... about every this many minutes (each time somewhat more or less): while she sits, and while she stands
        public float autoMoveSittingMinutes = 3.5f;
        public float autoMoveStandingMinutes = 2f;
        // a floating window dropped over her while she stands: she pushes it aside (Hyprland; AvatarWindowHandler.Push.cs)
        public bool pushWindows = true;
        // put down (or gone by herself) beside a window's side, she leans on it (needs clips that aren't published: PrivateClips)
        public bool windowLeaning = true;
        // on nothing (what she was on is gone, put down in the air): she falls onto what is under her (AvatarWindowHandler.Fall.cs)
        public bool windowFalling = true;
        // the cursor moved about above her: now and then she jumps at it and hangs from it (AvatarWindowHandler.Catch.cs)
        public bool catchCursor = true;
        // a window dragged past her: now and then she runs after it and jumps onto it (AvatarWindowHandler.Follow.cs)
        public bool windowFollowing = true;
        // two windows close in on her: she braces against them; put down at the top of the screen: she hangs upside down
        // (both need clips that aren't published: PrivateClips)
        public bool windowSqueezing = true;
        public bool screenHanging = true;
        // animations turned off, per model (Settings > Movement > Animations; AnimationPrefs)
        public List<ModelAnimations> animationsOff = new List<ModelAnimations>();
        // the AI's system prompt, per model (AIPrompt; models without one use ZomeAI_prompt.txt)
        public List<ModelPrompt> modelPrompts = new List<ModelPrompt>();

        //ALARM
        [Serializable]
        public class AlarmEntry
        {
            public string id;
            public bool enabled;
            public int hour;
            public int minute;
            public byte daysMask;
            public string text;
            public long lastTriggeredUnixMinute;
        }

        public List<AlarmEntry> alarms = new List<AlarmEntry>();

        //Timer
        [Serializable]
        public class TimerEntry
        {
            public string id;
            public bool enabled;
            public int hours;
            public int minutes;
            public int presetSeconds;
            public bool running;
            public long targetUnix;
            public string text;
        }

        public List<TimerEntry> timers = new List<TimerEntry>();


    }
    //ALARM
    void MigrateAfterLoad()
    {
        if (data == null) data = new SettingsData(); // (an empty file)
        if (data.timers == null) data.timers = new List<SettingsData.TimerEntry>();
        if (string.IsNullOrEmpty(data.selectedParticleTheme)) data.selectedParticleTheme = "Standard";
        if (data.alarms == null) data.alarms = new List<SettingsData.AlarmEntry>();
        if (data.settingsVersion < 1)
        {
            data.settingsVersion = 1;
            SaveToDisk();
        }
    }

    public static void SyncAllowedAppsToAllAvatars()
    {
        var allAvatars = Resources.FindObjectsOfTypeAll<AvatarAnimatorController>();
        var list = new List<string>(Instance.data.allowedApps);

        foreach (var avatar in allAvatars)
            avatar.allowedApps = list;
    }

    public static void ApplyAllSettingsToAllAvatars()
    {
        var data = Instance.data;
        var avatars = Resources.FindObjectsOfTypeAll<AvatarAnimatorController>();

        foreach (var avatar in avatars)
        {
            avatar.SOUND_THRESHOLD = data.soundThreshold;
            avatar.IDLE_SWITCH_TIME = data.idleSwitchTime;
            avatar.IDLE_TRANSITION_TIME = data.idleTransitionTime;
            avatar.enableDancing = data.enableDancing;
            avatar.allowedApps = new List<string>(data.allowedApps);
            avatar.transform.localScale = Vector3.one * data.avatarSize;
            avatar.DANCE_SWITCH_TIME = data.danceSwitchTime;
            avatar.DANCE_TRANSITION_TIME = data.danceTransitionTime;
            avatar.enableDanceSwitch = data.enableDanceSwitch;
            avatar.enableHusbandoMode = data.enableHusbandoMode;

            foreach (var tracker in avatar.GetComponentsInChildren<AvatarMouseTracking>(true))
            {
                tracker.enableMouseTracking = data.enableMouseTracking;
                tracker.headBlend = data.headBlend;
                tracker.spineBlend = data.spineBlend;
                tracker.eyeBlend = data.eyeBlend;
            }

            foreach (var ik in avatar.GetComponentsInChildren<IKFix>(true))
                ik.enableIK = data.enableIK;

            foreach (var handler in avatar.GetComponentsInChildren<AvatarParticleHandler>(true))
            {
                handler.featureEnabled = data.enableParticles;
                handler.enabled = data.enableParticles;
                handler.selectedTheme = data.selectedParticleTheme;
                try { handler.SetTheme(data.selectedParticleTheme); } catch { }
            }

            foreach (var holder in avatar.GetComponentsInChildren<HandHolder>(true))
                holder.enableHandHolding = data.enableHandHolding;

            if (avatar.animator != null &&
                avatar.animator.isActiveAndEnabled &&
                avatar.animator.runtimeAnimatorController != null)
            {
                avatar.animator.SetBool("isDancing", false);
                avatar.animator.SetBool("isDragging", false);
                avatar.isDancing = false;
                avatar.isDragging = false;
            }

            foreach (var food in Resources.FindObjectsOfTypeAll<AvatarFoodController>())
                food.SetFeatureEnabled(Instance.data.enableFeedSystem);

            foreach (var handler in Resources.FindObjectsOfTypeAll<AvatarWindowHandler>())
                handler.windowSitYOffset = data.windowSitYOffset;
        }
    }
}
