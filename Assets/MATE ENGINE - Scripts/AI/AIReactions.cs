using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LLMUnity;
using UnityEngine;

/// <summary>
/// Reactions (AvatarRandomMessages) written by the chat's engine (<see cref="ChatEngineSelector"/>: Ollama or the
/// built-in one), in the character of the chat's system prompt, instead of the preset lines. Settings > AI > Reactions;
/// while the chat asks for its engine there are only the preset lines. Ollama's model is Settings > AI > Reaction model
/// (or the chat's).
/// Requests are rate-limited: one at a time, <see cref="MinInterval"/> apart, and each kind of reaction has its own
/// cooldown.
/// </summary>
public static class AIReactions
{
    /// <summary>How long a reaction may take before the preset line is shown instead (Reaction settings).</summary>
    public static float TimeoutSeconds => Mathf.Clamp(SaveLoadHandler.Instance?.data.reactionOllamaTimeout ?? 15f, 3f, 120f);
    /// <summary>Shortest time between two requests of any kind (Reaction settings).</summary>
    public static float MinInterval => Mathf.Clamp(SaveLoadHandler.Instance?.data.reactionOllamaInterval ?? 3f, 0f, 120f);

    /// <summary>One reaction to ask for.</summary>
    public sealed class Request
    {
        /// <summary>For the cooldown: reactions with the same key share it ("state:Drag", "headpat", "idle", ...).</summary>
        public string Key;
        /// <summary>What happened, for the model.</summary>
        public string Happened;
        /// <summary>A preset line for the style (and the fallback), or null.</summary>
        public string Preset;
        /// <summary>Seconds before another reaction with this <see cref="Key"/>.</summary>
        public float Cooldown = 10f;
        /// <summary>Add the time of day, pose and window to the prompt.</summary>
        public bool WithContext;
    }

    static readonly Queue<string> recent = new();
    static string recentPrompt; // the system prompt they were said with
    /// <summary>The chat history was cleared: her own lines are part of it.</summary>
    public static void ForgetLines()
    {
        lock (recent) recent.Clear();
    }

    /// <summary>How many of her last lines go with each request (Reaction settings; bigger models handle more).</summary>
    public static int RecentCount => Mathf.Clamp(SaveLoadHandler.Instance?.data.reactionRecentLines ?? 6, 0, 30);
    // lines since she last talked about the time: it is always in the context, and small models keep bringing it up
    static int linesSinceTime = int.MaxValue;

    /// <summary>She talked about the time in one of her last lines: leave it out (and don't ask about it) for now.</summary>
    public static bool TimeMentionedRecently => linesSinceTime < Mathf.Max(1, RecentCount);

    static readonly Regex TimeWords = new(
        @"\b(time|o'?clock|hours?|minutes?|morning|afternoon|evening|night|tonight|midnight|noon|late|early|today|" +
        @"monday|tuesday|wednesday|thursday|friday|saturday|sunday|weekend|\d{1,2}:\d{2})\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static bool inFlight;
    static float lastRequestAt = -1000f;
    static readonly Dictionary<string, float> lastByKey = new();

    public static bool Enabled => SaveLoadHandler.Instance != null && SaveLoadHandler.Instance.data.llmReactions &&
                                  ChatEngineSelector.Current != ChatEngineSelector.Ask;

    static bool writtenByOllama; // the last line

    static string Model
    {
        get
        {
            var data = SaveLoadHandler.Instance?.data;
            if (data == null) return null;
            return string.IsNullOrEmpty(data.reactionModel) ? data.ollamaModel : data.reactionModel;
        }
    }

    /// <summary>Whether a request for <paramref name="key"/> may go out now (main thread).</summary>
    public static bool CanRequest(string key, float cooldown)
    {
        if (!Enabled || inFlight) return false;
        float now = Time.unscaledTime;
        if (now - lastRequestAt < MinInterval) return false;
        if (lastByKey.TryGetValue(key, out float last) && now - last < cooldown) return false;
        // (last: it starts the built-in engine)
        return ChatEngineSelector.Current == ChatEngineSelector.Ollama ? !string.IsNullOrEmpty(Model) : BuiltInAI.Ready();
    }

    /// <summary>
    /// A line for <paramref name="request"/>, or null (rate-limited, no model, the engine unreachable or too slow): show
    /// the preset line then, if there is one. Call on the main thread.
    /// </summary>
    public static async Task<string> Generate(Request request, CancellationToken token)
    {
        if (!CanRequest(request.Key, request.Cooldown)) return null;
        // null: the built-in engine
        string model = ChatEngineSelector.Current == ChatEngineSelector.Ollama ? Model : null;
        inFlight = true;
        lastRequestAt = Time.unscaledTime;
        lastByKey[request.Key] = lastRequestAt;
        try
        {
            return await Ask(model, request, token);
        }
        finally
        {
            inFlight = false;
            // the cooldowns count from the end: a slow reply must not be followed by another one right away
            lastRequestAt = Time.unscaledTime;
        }
    }

    static async Task<string> Ask(string model, Request request, CancellationToken token)
    {
        string persona = AIPrompt.Current;
        // (another model, or an edited prompt: her old lines would keep her talking as before)
        lock (recent)
            if (persona != recentPrompt)
            {
                recent.Clear();
                recentPrompt = persona;
            }
        bool hasPreset = !string.IsNullOrWhiteSpace(request.Preset);
        string system =
            (string.IsNullOrWhiteSpace(persona) ? "You are a cute desktop companion." : persona.Trim()) +
            "\n\nYou live on the user's desktop as a small animated character. React to what is described with ONE " +
            "short line in character, spoken to the user. At most 20 words. No quotation marks, no emojis, no actions " +
            "between asterisks, no explanations. " +
            (hasPreset ? "Write in the same language as the example line." : "Write in the language of your character description.");

        var user = new StringBuilder();
        user.Append("What is happening: ").Append(request.Happened).Append('\n');
        if (request.WithContext)
            foreach (var line in Context())
                user.Append(line).Append('\n');
        if (hasPreset) user.Append("Example of a fitting line: ").Append(request.Preset).Append('\n');
        string chat = RecentTalk.Describe();
        if (chat != null) user.Append(chat);
        lock (recent)
            if (recent.Count > 0) user.Append("Lines you said before (say something different): ").Append(string.Join(" | ", recent)).Append('\n');
        user.Append("Your line:");

        const float temperature = 0.9f;
        const int maxTokens = 60;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        // (the built-in engine may run on the processor, where a line takes longer than the 15 s that are enough for Ollama)
        timeout.CancelAfter(TimeSpan.FromSeconds(model == null ? Mathf.Max(TimeoutSeconds, 40f) : TimeoutSeconds));
        string reply;
        try
        {
            if (model == null)
                reply = await BuiltInAI.Complete(system, user.ToString(), temperature, maxTokens, timeout.Token);
            else
            {
                var messages = new List<ChatMessage>
                {
                    new ChatMessage { role = "system", content = system },
                    new ChatMessage { role = "user", content = user.ToString() },
                };
                var options = new Dictionary<string, object> { ["temperature"] = temperature, ["num_predict"] = maxTokens };
                reply = await ollama.Ollama.Complete(model, messages, options, timeout.Token);
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[AIReactions] {e.Message}");
            return null;
        }
        if (reply == null)
        {
            if (!token.IsCancellationRequested)
                Debug.LogWarning($"[AIReactions] no reaction from {model ?? "the built-in engine"}: {(model != null ? ollama.Ollama.LastError : null) ?? "timed out or interrupted"}");
            return null;
        }
        string text = Clean(reply);
        if (string.IsNullOrEmpty(text)) return null;
        writtenByOllama = model != null;
        lock (recent)
        {
            if (persona == recentPrompt) recent.Enqueue(text);
            while (recent.Count > RecentCount) recent.Dequeue();
        }
        linesSinceTime = TimeWords.IsMatch(text) ? 0 : (linesSinceTime == int.MaxValue ? int.MaxValue : linesSinceTime + 1);
        return text;
    }

    /// <summary>The last line was shown: it belongs to the chat of the engine that wrote it, too.</summary>
    public static void AddToChat(string line)
    {
        if (writtenByOllama) ChatOllama.AddReaction(line);
        else BuiltInAI.AddReaction(line);
    }

    /// <summary>What happens on entering an animator state, or null for states without a reaction.</summary>
    public static string DescribeState(string state)
    {
        switch (state)
        {
            case "Drag": return "The user grabbed you with the mouse and is dragging you around the screen.";
            case "Dance": return "Music started playing and you began to dance.";
            case "WindowSit":
                return Time.unscaledTime - AvatarWindowHandler.ArrivedAt >= 3f
                    ? "You just settled down on top of one of the user's open windows."
                    : AvatarWindowHandler.ArrivedBy switch
                    {
                        "walked" => "You just got up, walked a few steps by yourself along what you sit on, and sat down again there.",
                        "fell" => "The window you were on went away: you fell, and landed sitting on top of another of the user's open windows.",
                        "jumped" => "You just jumped over there by yourself and sat down on top of one of the user's open windows.",
                        _ => "You just floated over there by yourself and settled down on top of one of the user's open windows.",
                    };
            case "Hang": return "You just jumped up and grabbed the bar at the top of the user's screen: you hang from it by your hands.";
            case "Screen Hang": return "You just jumped out of the top of the user's screen and came back down upside down: you peek in from above.";
            case "Window Brace": return "The user just slid two windows together with you in between: you are squeezed and brace against both.";
            case "Sitting": return "You just sat down to rest.";
            case "Sleeping": return "You are getting sleepy and lying down for a nap.";
            case "Eat": return "The user gave you something to eat.";
            case "Drink": return "The user gave you something to drink.";
            default: return null;
        }
    }

    /// <summary>The time, the pose, the window the avatar sits on and the one the user works in (main thread).</summary>
    static IEnumerable<string> Context()
    {
        if (TimeMentionedRecently)
            yield return "You talked about the time a moment ago: don't mention the time or the time of day now.";
        else
        {
            var now = DateTime.Now;
            string part = now.Hour < 5 ? "night" : now.Hour < 12 ? "morning" : now.Hour < 18 ? "afternoon" : now.Hour < 22 ? "evening" : "night";
            yield return $"It is {now:dddd}, {now:HH:mm} ({part}). Mention it only if it matters.";
        }

        var sit = UnityEngine.Object.FindFirstObjectByType<AvatarWindowHandler>();
        if (sit != null && sit.SnappedWindow != IntPtr.Zero)
        {
            string pose = DescribeSitPose(sit.SitClipName);
            string app = SafeWindowManager(w => w.GetClassName(sit.SnappedWindow));
            string title = SafeWindowManager(w => w.GetWindowTitle(sit.SnappedWindow));
            // the screen's bottom edge (Hyprland "screen sitting") and bars are not windows: no app, and their
            // "title" is a monitor's name
            if (app == "hyprland.imaginary")
                yield return $"You are {pose} on the bottom edge of the user's screen.";
            else if (SafeWindowManager(w => w.IsDock(sit.SnappedWindow) ? "dock" : null) != null)
                yield return $"You are {pose} on top of the user's taskbar.";
            else
                yield return $"You are {pose} on top of {DescribeWindow(app, title)}.";
        }
        else
        {
            string state = CurrentStateDescription();
            if (state != null) yield return state;
        }

        string doing = DescribeUserWindow(sit != null ? sit.SnappedWindow : IntPtr.Zero);
        if (doing != null) yield return doing;
    }

    /// <summary>The window the user works in (the focused one), unless that is off (Reaction settings) or unknown.</summary>
    static string DescribeUserWindow(IntPtr sitsOn)
    {
        if (SaveLoadHandler.Instance?.data?.reactionFocusedWindow != true) return null;
        IntPtr focused;
        try
        {
            focused = WindowManager.Instance != null ? WindowManager.Instance.GetActiveWindow() : IntPtr.Zero;
        }
        catch
        {
            return null;
        }
        if (focused == IntPtr.Zero) return null;
        if (focused == sitsOn) return "The user is working in that window, the one you sit on.";
        // (not her own window, nor the screen's edge or a bar)
        int pid = 0;
        try { pid = WindowManager.Instance.GetWindowPid(focused); } catch { }
        if (pid == System.Diagnostics.Process.GetCurrentProcess().Id) return null;
        string app = SafeWindowManager(w => w.GetClassName(focused));
        if (app == "hyprland.imaginary" || SafeWindowManager(w => w.IsDock(focused) ? "dock" : null) != null) return null;
        string title = SafeWindowManager(w => w.GetWindowTitle(focused));
        if (string.IsNullOrEmpty(app) && string.IsNullOrEmpty(title)) return null;
        return $"The user is working in {DescribeWindow(app, title)}. You may mention it if it fits.";
    }

    // what kind of app a window class is: the class alone ("kitty") makes the model talk about the name
    static readonly (string kind, string[] classes)[] appKinds =
    {
        ("terminal", new[] { "kitty", "foot", "alacritty", "wezterm", "ghostty", "konsole", "gnome-terminal", "org.gnome.console",
            "xterm", "urxvt", "terminator", "tilix", "st-256color", "xfce4-terminal" }),
        ("web browser", new[] { "firefox", "librewolf", "zen", "chromium", "google-chrome", "brave", "vivaldi", "opera", "qutebrowser", "floorp", "waterfox" }),
        ("code editor", new[] { "code", "codium", "vscodium", "jetbrains", "zed", "neovide", "sublime", "kate", "gedit", "emacs" }),
        ("file manager", new[] { "thunar", "nautilus", "dolphin", "pcmanfm", "nemo", "yazi" }),
        ("chat app", new[] { "discord", "vesktop", "telegram", "signal", "element", "slack", "whatsapp" }),
        ("music player", new[] { "spotify", "rhythmbox", "elisa", "strawberry", "tidal" }),
        ("video player", new[] { "mpv", "vlc", "celluloid", "haruna" }),
        ("game launcher", new[] { "steam", "lutris", "heroic" }),
        ("notes app", new[] { "obsidian", "logseq", "joplin" }),
    };

    static string AppKind(string app)
    {
        if (string.IsNullOrEmpty(app)) return null;
        string a = app.ToLowerInvariant();
        foreach (var (kind, classes) in appKinds)
            foreach (var c in classes)
                if (a == c || a.Contains(c)) return kind;
        return null;
    }

    /// <summary>
    /// The window she sits on, by what it shows: its title when that says something (a terminal's "~" doesn't), and
    /// the kind of app.
    /// </summary>
    static string DescribeWindow(string app, string title)
    {
        string kind = AppKind(app);
        title = title?.Trim();
        // a shell's title: a path, or user@host:path
        bool pathOnly = !string.IsNullOrEmpty(title) && !title.Contains(" ") &&
                        (title.StartsWith("~") || title.StartsWith("/") || Regex.IsMatch(title, @"^[\w.-]+@[\w.-]+:[~/]"));
        bool informative = !string.IsNullOrEmpty(title) && title.Length >= 3 && !pathOnly &&
                           !string.Equals(title, app, StringComparison.OrdinalIgnoreCase);
        string what = kind != null ? $"the user's {kind}" : !string.IsNullOrEmpty(app) ? $"one of the user's windows ({app})" : "one of the user's windows";
        if (!informative) return what;
        if (title.Length > 80) title = title.Substring(0, 77) + "...";
        return $"{what}, which shows \"{title}\"";
    }

    static string SafeWindowManager(Func<WindowManager, string> get)
    {
        try
        {
            return WindowManager.Instance != null ? get(WindowManager.Instance) : null;
        }
        catch
        {
            return null;
        }
    }

    static string DescribeSitPose(string clip)
    {
        switch (clip)
        {
            case "PET_SIT_04": return "sitting with a keyboard on your knees, typing,";
            case "PET_SIT_06": return "lying on your side, propped on an arm,";
            case "PET_SIT_07": return "sitting cross-legged";
            case "BETA_PET_WINDOW_LAY": return "lying on your belly";
            default: return "sitting with your legs dangling";
        }
    }

    static string CurrentStateDescription()
    {
        var receiver = UnityEngine.Object.FindFirstObjectByType<AvatarAnimatorReceiver>();
        var animator = receiver != null ? receiver.avatarAnimator : null;
        if (animator == null) return null;
        var info = animator.GetCurrentAnimatorStateInfo(0);
        if (info.IsName("Hide Left") || info.IsName("Hidden Left")) return "You are peeking out from the left edge of the screen.";
        if (info.IsName("Hide Right") || info.IsName("Hidden Right")) return "You are peeking out from the right edge of the screen.";
        if (info.IsName("Big Screen")) return "You are shown big, filling the user's screen.";
        if (info.IsName("Eat") || info.IsName("Drink")) return "You are having a snack the user gave you.";
        if (info.IsName("Screen Hang")) return "You are hanging upside down from the top of the user's screen, peeking in from above.";
        if (info.IsName("Window Brace")) return "You are squeezed between two windows on the user's desktop, bracing against both.";
        if (info.IsName("Hang")) return "You are hanging by your hands from the bar at the top of the user's screen.";
        if (info.IsName("Sitting")) return "You are sitting on the user's desktop.";
        if (info.IsName("Sleeping")) return "You are napping on the user's desktop.";
        if (info.IsName("Dance")) return "You are dancing to the music on the user's desktop.";
        return "You are standing on the user's desktop.";
    }

    static readonly Regex Actions = new(@"\*[^*]*\*", RegexOptions.Compiled);
    static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);

    /// <summary>One line, without quotes, asterisk actions, a "Name:" prefix or a cut-off tail.</summary>
    public static string Clean(string reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return null;
        string text = Actions.Replace(reply, " ");
        // first non-empty line
        foreach (var l in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(l)) continue;
            text = l;
            break;
        }
        text = Spaces.Replace(text, " ").Trim();
        int colon = text.IndexOf(':');
        if (colon > 0 && colon < 20 && !text.Substring(0, colon).Contains(" ")) text = text.Substring(colon + 1).Trim();
        text = text.Trim('"', '\'', '“', '”', '„', '«', '»', ' ');
        if (text.Length > 160)
        {
            int cut = text.LastIndexOfAny(new[] { '.', '!', '?', '~' }, 159);
            text = cut > 40 ? text.Substring(0, cut + 1) : text.Substring(0, 157).TrimEnd() + "...";
        }
        return text.Length == 0 ? null : text;
    }
}
