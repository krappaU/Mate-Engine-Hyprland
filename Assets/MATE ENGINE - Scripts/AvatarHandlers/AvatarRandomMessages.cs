using UnityEngine;
using UnityEngine.Localization.Settings;
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine.UI;


[Serializable]
public class AvatarMessage
{
    [TextArea(1, 3)]
    public string text = "Hello!";
    public string locKey = "";
    public string state = "Idle";
    public bool onActive = false;
    public bool isHusbando = false;
}

public class AvatarRandomMessages : MonoBehaviour
{
    [Header("Bubble Material")]
    public Material bubbleMaterial;

    [Header("Localization")]
    public string localizationTable = "Languages (UI)";

    public bool enableRandomMessages = true;
    [Range(5, 60)] public int minDelay = 10;
    [Range(5, 60)] public int maxDelay = 60;
    [Range(5, 20)] public int despawnTime = 10;
    [Range(0, 100)] public int onActiveChance = 100;

    public List<AvatarMessage> messages = new();

    public Transform chatContainer;
    public Sprite bubbleSprite;
    public Color bubbleColor = new Color32(120, 120, 255, 255);
    public Color fontColor = Color.white;
    public Font font;
    public int fontSize = 16;
    public int bubbleWidth = 600;
    public float textPadding = 10f;
    public float bubbleSpacing = 10f;

    [Range(5, 100)] public int streamSpeed = 35;
    public AudioSource streamAudioSource;

    public bool useAllowedStatesWhitelist = false;
    public string[] allowedStates = { "Idle" };
    public List<GameObject> blockObjects = new();

    [SerializeField] private string inspectorEvent;

    [Header("AI reactions (Settings > AI > Reactions)")]
    [Tooltip("Seconds before the AI writes another line for the same state (the preset lines are used meanwhile)")]
    public float stateCooldown = 20f;
    [Tooltip("Seconds the cursor must have stayed on her before a head pat, a hover, ... gets a line (a click, a poke, needs none)")]
    public float interactionDwell = 1.5f;
    [Tooltip("Seconds between two lines for cursor interactions")]
    public float interactionCooldown = 45f;
    [Tooltip("Seconds between the chances of an idle line")]
    public float idleInterval = 30f;
    [Range(0, 100), Tooltip("Chance of an idle line every idleInterval seconds")]
    public int idleChance = 50;
    [Tooltip("Seconds after a bubble before a pose can get the next one")]
    public float reactionSpacing = 8f;
    [Tooltip("Minutes without input after which the user counts as away (no idle lines; a welcome back when they return)")]
    public float awayAfterMinutes = 5f;

    // states that get a line from the AI only (they have no preset lines)
    static readonly string[] aiOnlyStates = { "Sleeping", "Hang" };
    static readonly string[] idleThemes =
    {
        "Nothing special is happening. Make a small remark to the user.",
        "Nothing special is happening. Ask the user a short, light question.",
        "Nothing special is happening. Share a little thought of your own.",
        "Nothing special is happening. Say something about the time of day.",
        "Nothing special is happening. Comment on what the user might be doing, if the context says so.",
    };

    private LLMUnitySamples.Bubble activeBubble;
    private Coroutine streamCoroutine;
    private Coroutine despawnCoroutine;
    private Coroutine loopCoroutine;
    private bool isBubbleActive = false;
    // what the bubble shows: an idle line may give way to a cursor interaction
    private bool bubbleIsIdle;

    private Animator avatarAnimator;
    private string lastAnimatorStateName = "";
    // the state of the last reaction check: reactions come on entering a state, not on every clip change in it
    private string lastReactionState;

    // a reaction being written by the AI (Settings > AI > Reactions)
    private System.Threading.CancellationTokenSource reactionCts;
    private int reactionId;

    private float nextIdleCheck;
    private float lastShownAt = -1000f;
    // pose reactions wait until the mouse is let go (moving along a window edge sat and stood her up again and again)
    private string pendingState;
    private float releasedAt = -1f;
    private bool dragReacted;
    // the bubble shows the drag line of this drag: the pose she is let go in may replace it
    private bool bubbleIsDrag;
    private float dragSince = -1f;
    private AvatarAnimatorController controller;
    private readonly CursorInteractions cursorInteractions = new();
    private ReactionBubblePlacer placer;
    // a cursor interaction waiting for the cursor to have stayed on her long enough
    private string pendingInteraction;
    private float pendingInteractionAt;
    private float nextActivityPoll;
    private Vector2Int lastCursor;
    private bool away;
    private float awaySince;

    static readonly int isMaleHash = Animator.StringToHash("isMale");

    private bool started;
    static readonly bool fastMode = System.Environment.GetEnvironmentVariable("MATEENGINE_REACTIONS_FAST") == "1";
    private bool idleLinesOn = true, welcomeBackOn = true, touchOn = true;

    /// <summary>The tuning from Settings > AI > Reaction settings (MATEENGINE_REACTIONS_FAST keeps its own).</summary>
    void SyncSettings()
    {
        var d = SaveLoadHandler.Instance != null ? SaveLoadHandler.Instance.data : null;
        if (d == null) return;
        idleLinesOn = d.reactionIdleLines;
        welcomeBackOn = d.reactionWelcomeBack;
        touchOn = d.reactionTouch;
        if (fastMode) return;
        idleInterval = Mathf.Max(5f, d.reactionIdleInterval);
        idleChance = Mathf.Clamp(d.reactionIdleChance, 0, 100);
        awayAfterMinutes = Mathf.Max(0.5f, d.reactionAwayMinutes);
        onActiveChance = Mathf.Clamp(d.reactionPoseChance, 0, 100);
        stateCooldown = Mathf.Max(0f, d.reactionPoseCooldown);
        reactionSpacing = Mathf.Max(0f, d.reactionSpacing);
        interactionDwell = Mathf.Max(0f, d.reactionTouchDwell);
        interactionCooldown = Mathf.Max(0f, d.reactionTouchCooldown);
        despawnTime = Mathf.Clamp(Mathf.RoundToInt(d.reactionBubbleSeconds), 2, 120);
    }

    void Start()
    {
        avatarAnimator = GetComponent<Animator>();
        controller = GetComponent<AvatarAnimatorController>();
        enableRandomMessages = GetGlobalEnabled();
        ApplyEnableStateImmediate(enableRandomMessages);
        SyncSettings();
        if (fastMode)
        {
            // for trying the AI reactions: idle lines every ~6 s, away after 15 s, short cooldowns
            idleInterval = 6f;
            idleChance = 100;
            reactionSpacing = 2f;
            awayAfterMinutes = 0.25f;
            stateCooldown = 5f;
            interactionDwell = 1f;
            interactionCooldown = 5f;
        }
        nextIdleCheck = Time.unscaledTime + idleInterval;
        started = true;
    }

    void OnEnable()
    {
        AvatarReactionEvents.Interaction += OnInteraction;
        // the loop stopped with the object (Start runs only once)
        if (started && enableRandomMessages && loopCoroutine == null)
            loopCoroutine = StartCoroutine(RandomMessageLoop());
    }

    void OnDisable()
    {
        AvatarReactionEvents.Interaction -= OnInteraction;
        // the bubble is on a shared panel, not under the avatar: without this it stayed on screen (with its
        // coroutines stopped) when the avatar was switched or hidden
        loopCoroutine = null;
        RemoveBubble();
    }

    void Update()
    {
        bool globalEnabled = GetGlobalEnabled();
        if (globalEnabled != enableRandomMessages)
        {
            enableRandomMessages = globalEnabled;
            ApplyEnableStateImmediate(enableRandomMessages);
        }

        PollActivity();

        if (!enableRandomMessages) return;
        SyncSettings();

        if (isBubbleActive)
        {
            if (IsBlockedByObjects()) { inspectorEvent = "Bubble removed (blocked)"; RemoveBubble(); }
            else if (useAllowedStatesWhitelist && !IsInAllowedState()) { inspectorEvent = "Bubble removed (state not allowed)"; RemoveBubble(); }
        }

        if (avatarAnimator != null)
        {
            var current = avatarAnimator.GetCurrentAnimatorStateInfo(0);
            lastAnimatorStateName = GetCurrentStateName(current);

            string state = ReactionState(current);
            bool held = IsHeld();
            if (state != lastReactionState)
            {
                lastReactionState = state;
                pendingState = null;
                if (state == "Drag")
                    dragSince = Time.unscaledTime; // see below: a click is a short drag too
                else if (state != null)
                {
                    if (held) pendingState = state;
                    else OnStateEntered(state);
                }
            }
            if (held)
            {
                releasedAt = -1f;
                // once per drag, and only for a real one (held a moment): a click (a poke) is a drag of 0.3 s
                if (!dragReacted && lastReactionState == "Drag" && dragSince >= 0f && Time.unscaledTime - dragSince > 0.6f)
                {
                    dragReacted = true;
                    OnStateEntered("Drag");
                }
            }
            else
            {
                dragReacted = false;
                dragSince = -1f;
                if (releasedAt < 0f) releasedAt = Time.unscaledTime;
                // let go, and still in that pose a moment later
                if (pendingState != null && pendingState == lastReactionState && Time.unscaledTime - releasedAt > 0.5f)
                {
                    string s = pendingState;
                    pendingState = null;
                    OnStateEntered(s);
                }
            }

            cursorInteractions.SetAnimator(avatarAnimator);
            cursorInteractions.Update(held);
            if (pendingInteraction != null)
            {
                // the cursor left her, or it took too long: it was a pass-by, not meant for her
                if (cursorInteractions.OnCharacterSeconds <= 0f || Time.unscaledTime - pendingInteractionAt > 4f)
                    pendingInteraction = null;
                else if (cursorInteractions.OnCharacterSeconds >= interactionDwell)
                {
                    string kind = pendingInteraction;
                    pendingInteraction = null;
                    OnInteraction(kind);
                }
            }
        }

        if (Time.unscaledTime >= nextIdleCheck)
        {
            nextIdleCheck = Time.unscaledTime + idleInterval * UnityEngine.Random.Range(0.8f, 1.2f);
            TryIdleLine();
        }
    }

    /// <summary>The state with reactions the avatar is in (null: none).</summary>
    string ReactionState(AnimatorStateInfo current)
    {
        foreach (var m in messages)
            if (m.onActive && !string.IsNullOrEmpty(m.state) && current.IsName(m.state)) return m.state;
        if (AIReactions.Enabled)
            foreach (var s in aiOnlyStates)
                if (current.IsName(s)) return s;
        return null;
    }

    bool IsHeld() => MEInput.GetMouseButton(0) || (controller != null && controller.isDragging);

    void LateUpdate()
    {
        if (activeBubble == null || placer == null || avatarAnimator == null) return;
        placer.Place(activeBubble.GetRectTransform(), avatarAnimator);
    }

    void OnStateEntered(string state)
    {
        if (IsBlockedByObjects()) { LogReaction(state, "skipped (menu open)"); return; }
        // (a pose shown by Settings > Animations is not her sitting down somewhere)
        if (AvatarWindowHandler.Active is { Previewing: true }) { LogReaction(state, "skipped (preview)"); return; }
        // not right after another bubble (the line about being dragged may give way to where she was put down)
        bool replacesDrag = state != "Drag" && isBubbleActive && bubbleIsDrag;
        if (!replacesDrag && Time.unscaledTime - lastShownAt < reactionSpacing) { LogReaction(state, "skipped (just had a bubble)"); return; }
        if (UnityEngine.Random.Range(0, 100) >= onActiveChance) { LogReaction(state, "skipped (chance)"); return; }
        var candidates = messages.FindAll(m => m.onActive && m.state == state && IsMessageAllowedByGender(m));
        string preset = candidates.Count > 0 ? ResolveText(candidates[UnityEngine.Random.Range(0, candidates.Count)]) : null;
        string happened = AIReactions.DescribeState(state);
        string key = "state:" + state;
        if (happened != null && AIReactions.CanRequest(key, stateCooldown))
        {
            _ = ShowAIReaction(new AIReactions.Request
            {
                Key = key,
                Happened = happened,
                Preset = preset,
                Cooldown = stateCooldown,
                WithContext = state == "WindowSit",
            }, preset, true);
            bubbleIsDrag = state == "Drag";
            LogReaction(state, ChatEngineSelector.Current);
        }
        else if (preset != null)
        {
            ShowText(preset);
            bubbleIsDrag = state == "Drag";
            LogReaction(state, "preset line");
        }
        else LogReaction(state, "skipped (AI not ready, busy or cooling down, no preset)");
    }

    static void LogReaction(string state, string what) => Debug.Log($"[Reactions] {state}: {what}");

    /// <summary>She was given something to eat or drink, and took it.</summary>
    void OnFed(string what)
    {
        if (!enableRandomMessages || !AIReactions.Enabled) return;
        if ((isBubbleActive && !bubbleIsIdle) || IsBlockedByObjects()) { LogReaction("fed", "skipped (bubble showing or menu open)"); return; }
        if (!AIReactions.CanRequest("fed", stateCooldown)) { LogReaction("fed", "skipped (AI not ready, busy or cooling down)"); return; }
        LogReaction("fed", ChatEngineSelector.Current);
        _ = ShowAIReaction(new AIReactions.Request
        {
            Key = "fed",
            Happened = $"The user gave you {what}, and you are having it now.",
            Cooldown = stateCooldown,
            WithContext = true,
        }, null, false, true);
    }

    void OnInteraction(string kind)
    {
        if (kind.StartsWith(AvatarReactionEvents.Fed)) { OnFed(kind.Substring(AvatarReactionEvents.Fed.Length)); return; }
        // (the pointer is at her face with something to eat: no pat, no poke)
        if (AvatarFoodController.Feeding || AvatarWindowHandler.HoldsCursor) return;
        if (!enableRandomMessages || !AIReactions.Enabled || !touchOn) return;
        if ((isBubbleActive && !bubbleIsIdle) || away || IsBlockedByObjects()) { LogReaction(kind, "skipped (bubble showing or menu open)"); return; }
        string happened = kind switch
        {
            AvatarReactionEvents.HeadPat => "The user is patting your head with the mouse cursor.",
            AvatarReactionEvents.HandHold => "The user's mouse cursor came close and you are holding it like a hand.",
            AvatarReactionEvents.LowerBodyHover => "The user's mouse cursor is lingering below your waist, near your skirt.",
            CursorInteractions.FaceHover => "The user's mouse cursor is resting right in front of your face.",
            CursorInteractions.FeetTickle => "The user is tickling your feet with the mouse cursor.",
            CursorInteractions.PokeHead => "The user poked your cheek with the mouse cursor.",
            CursorInteractions.PokeBody => "The user poked you in the side with the mouse cursor.",
            _ => null,
        };
        // one cooldown for all cursor interactions
        if (happened == null) return;
        if (!AIReactions.CanRequest("cursor", interactionCooldown)) { LogReaction(kind, "skipped (AI not ready, busy or cooling down)"); return; }
        // not every flick of the mouse: only when the cursor stayed on her (a poke is a click, meant anyway)
        bool poke = kind == CursorInteractions.PokeHead || kind == CursorInteractions.PokeBody;
        if (!poke && cursorInteractions.OnCharacterSeconds < interactionDwell)
        {
            pendingInteraction = kind;
            pendingInteractionAt = Time.unscaledTime;
            LogReaction(kind, "waiting for the cursor to stay");
            return;
        }
        LogReaction(kind, ChatEngineSelector.Current);
        _ = ShowAIReaction(new AIReactions.Request
        {
            Key = "cursor",
            Happened = happened,
            Cooldown = interactionCooldown,
            WithContext = true,
        }, null, false, true);
    }

    /// <summary>A random idle theme; not the time of day when she just talked about it.</summary>
    static string PickIdleTheme()
    {
        string theme;
        do theme = idleThemes[UnityEngine.Random.Range(0, idleThemes.Length)];
        while (AIReactions.TimeMentionedRecently && theme.Contains("time of day"));
        return theme;
    }

    void TryIdleLine()
    {
        if (!idleLinesOn) return;
        if (!enableRandomMessages || !AIReactions.Enabled || isBubbleActive || away || IsBlockedByObjects()) return;
        // any pose, but not while she is held
        if (avatarAnimator == null || IsHeld() || avatarAnimator.GetCurrentAnimatorStateInfo(0).IsName("Drag")) return;
        if (UnityEngine.Random.Range(0, 100) >= idleChance) return;
        if (!AIReactions.CanRequest("idle", idleInterval)) return;
        _ = ShowAIReaction(new AIReactions.Request
        {
            Key = "idle",
            Happened = PickIdleTheme(),
            Cooldown = idleInterval,
            WithContext = true,
        }, null, false, idle: true);
    }

    /// <summary>
    /// The user is away when the pointer has not moved (and no window was focused, see HyprlandManager) for
    /// <see cref="awayAfterMinutes"/>: no idle lines then, and a welcome back when they return.
    /// </summary>
    void PollActivity()
    {
        if (Time.unscaledTime < nextActivityPoll) return;
        nextActivityPoll = Time.unscaledTime + 0.5f;

        var wm = WindowManager.Instance;
        if (wm != null)
        {
            var cursor = wm.GetMousePosition();
            if (cursor != lastCursor)
            {
                lastCursor = cursor;
                AvatarReactionEvents.Activity();
            }
        }
        if (MEInput.anyKey) AvatarReactionEvents.Activity();

        double idle = AvatarReactionEvents.IdleSeconds;
        if (!away && idle > awayAfterMinutes * 60f)
        {
            away = true;
            awaySince = Time.unscaledTime - (float)idle;
        }
        else if (away && idle < 2.0)
        {
            away = false;
            // she waves (if she stands by herself), with or without a line
            AvatarWindowHandler.Active?.WaveAtUser();
            WelcomeBack((Time.unscaledTime - awaySince) / 60f);
        }
    }

    void WelcomeBack(float minutes)
    {
        if (!welcomeBackOn) return;
        if (!enableRandomMessages || !AIReactions.Enabled || IsBlockedByObjects()) return;
        if (!AIReactions.CanRequest("welcome", 60f)) return;
        RemoveBubble(BubbleExit.DriftAway);
        string duration = minutes < 1.5f ? "about a minute"
            : minutes < 90f ? $"about {Mathf.RoundToInt(minutes)} minutes"
            : $"about {minutes / 60f:0.#} hours";
        _ = ShowAIReaction(new AIReactions.Request
        {
            Key = "welcome",
            Happened = $"The user was away from the computer for {duration} and just came back.",
            Cooldown = 60f,
            WithContext = true,
        }, null, false);
    }

    private bool GetGlobalEnabled()
    {
        return SaveLoadHandler.Instance != null ? SaveLoadHandler.Instance.data.enableRandomMessages : enableRandomMessages;
    }

    private void ApplyEnableStateImmediate(bool enabled)
    {
        if (enabled)
        {
            if (loopCoroutine == null) loopCoroutine = StartCoroutine(RandomMessageLoop());
        }
        else
        {
            if (loopCoroutine != null) { StopCoroutine(loopCoroutine); loopCoroutine = null; }
            RemoveBubble();
        }
    }

    IEnumerator RandomMessageLoop()
    {
        while (true)
        {
            if (!enableRandomMessages) { yield return null; continue; }
            if (!isBubbleActive && messages.Count > 0)
            {
                float wait = UnityEngine.Random.Range(minDelay, maxDelay + 1);
                yield return new WaitForSeconds(wait);

                if (!enableRandomMessages) continue;
                if (IsBlockedByObjects()) { yield return new WaitForSeconds(1f); continue; }
                if (useAllowedStatesWhitelist && !IsInAllowedState()) { yield return new WaitForSeconds(1f); continue; }

                ShowRandomMessage();
            }
            else yield return null;
        }
    }

    void ShowRandomMessage()
    {
        if (!enableRandomMessages) return;
        var idlePool = messages.FindAll(m => !m.onActive && IsMessageAllowedByGender(m));
        if (idlePool.Count == 0) return;
        ShowSpecificMessage(idlePool[UnityEngine.Random.Range(0, idlePool.Count)]);
    }

    void ShowSpecificMessage(AvatarMessage msg)
    {
        if (msg == null) return;
        ShowText(ResolveText(msg));
    }

    /// <summary>Shows <paramref name="text"/> in a new bubble, typed out.</summary>
    void ShowText(string text, bool idle = false)
    {
        if (!enableRandomMessages || !CreateBubble()) return;
        bubbleIsIdle = idle;
        StartStreaming(text);
    }

    bool CreateBubble()
    {
        if (chatContainer == null) return false;
        RemoveBubble(BubbleExit.DriftAway);
        // next to the head, where there is room (see ReactionBubblePlacer)
        if (placer == null && chatContainer is RectTransform panel) placer = new ReactionBubblePlacer(panel);
        placer?.Reset();
        lastShownAt = Time.unscaledTime;

        var ui = new LLMUnitySamples.BubbleUI
        {
            sprite = bubbleSprite,
            font = font,
            fontSize = fontSize,
            fontColor = fontColor,
            bubbleColor = bubbleColor,
            bottomPosition = 0,
            leftPosition = 1,
            textPadding = textPadding,
            bubbleOffset = bubbleSpacing,
            bubbleWidth = bubbleWidth,
            bubbleHeight = -1
        };

        activeBubble = new LLMUnitySamples.Bubble(placer != null ? placer.Anchor : chatContainer, ui, "RandomBubble", "");
        var img = activeBubble.GetRectTransform().GetComponentInChildren<Image>(true);
        if (img != null && bubbleMaterial != null) img.material = bubbleMaterial;
        LateUpdate();

        isBubbleActive = true;
        return true;
    }

    void StartStreaming(string text)
    {
        if (streamAudioSource != null) { streamAudioSource.Stop(); streamAudioSource.Play(); }
        if (streamCoroutine != null) StopCoroutine(streamCoroutine);

        if (avatarAnimator != null) avatarAnimator.SetBool("isTalking", true);

        streamCoroutine = StartCoroutine(FakeStreamText(text));
        if (despawnCoroutine != null) StopCoroutine(despawnCoroutine);
        despawnCoroutine = StartCoroutine(DespawnAfterDelay());
    }

    /// <summary>
    /// Asks the chat engine for a line and shows it (the preset one if that fails). With <paramref name="placeholder"/> a
    /// "..." bubble shows at once; otherwise the line shows when it is there, unless another bubble came meanwhile.
    /// </summary>
    async System.Threading.Tasks.Task ShowAIReaction(AIReactions.Request request, string preset, bool placeholder,
        bool replaceIdle = false, bool idle = false)
    {
        if (placeholder)
        {
            if (!CreateBubble()) return;
            activeBubble.SetText("...");
        }
        else if (replaceIdle && isBubbleActive && bubbleIsIdle)
            RemoveBubble(BubbleExit.DriftAway);
        int id = ++reactionId;
        reactionCts?.Cancel();
        reactionCts = new System.Threading.CancellationTokenSource();
        string line = await AIReactions.Generate(request, reactionCts.Token);
        // removed, replaced, switched off or disabled meanwhile
        if (this == null || id != reactionId) return;
        if (!enableRandomMessages || !isActiveAndEnabled)
        {
            if (placeholder) RemoveBubble();
            return;
        }
        string text = string.IsNullOrWhiteSpace(line) ? preset : line;
        if (placeholder)
        {
            if (activeBubble == null) return;
            if (string.IsNullOrEmpty(text)) RemoveBubble();
            else
            {
                StartStreaming(text);
                if (text == line) AIReactions.AddToChat(line);
            }
        }
        else if (!string.IsNullOrEmpty(text) && (!isBubbleActive || (replaceIdle && bubbleIsIdle)) && !IsBlockedByObjects())
        {
            ShowText(text, idle);
            if (text == line) AIReactions.AddToChat(line);
        }
    }

    string ResolveText(AvatarMessage msg)
    {
        if (!string.IsNullOrEmpty(msg.locKey))
        {
            try
            {
                string localized = LocalizationSettings.StringDatabase.GetLocalizedString(localizationTable, msg.locKey);
                if (!string.IsNullOrEmpty(localized))
                    return localized;
            }
            catch { }
        }
        return msg.text;
    }

    IEnumerator FakeStreamText(string fullText)
    {
        if (activeBubble == null) yield break;
        ReserveBubbleSize(fullText);
        // (no empty bubble first: the "..." or the last line gives way to the first letter)
        int length = 0;
        float delay = 1f / Mathf.Max(streamSpeed, 1);
        while (length < fullText.Length)
        {
            if (!enableRandomMessages) yield break;
            length++;
            activeBubble.SetText(fullText.Substring(0, length));
            yield return new WaitForSeconds(delay);
            if (activeBubble == null) yield break;
        }
        activeBubble.SetText(fullText);
        if (streamAudioSource != null && streamAudioSource.isPlaying) streamAudioSource.Stop();

        if (avatarAnimator != null) avatarAnimator.SetBool("isTalking", false);

        streamCoroutine = null;
    }

    /// <summary>Tells the placer how big the bubble gets with the whole line, so it stays put while it is typed.</summary>
    void ReserveBubbleSize(string fullText)
    {
        var rt = activeBubble?.GetRectTransform();
        var text = rt != null ? rt.GetComponent<Text>() : null;
        if (placer == null || text == null) return;
        var fitter = rt.GetComponent<ContentSizeFitter>();
        bool fitsWidth = fitter != null && fitter.horizontalFit == ContentSizeFitter.FitMode.PreferredSize;
        string shown = text.text;
        text.text = fullText;
        var size = new Vector2(fitsWidth ? text.preferredWidth : rt.rect.width, text.preferredHeight);
        text.text = shown;
        placer.Reserve(size);
    }

    IEnumerator DespawnAfterDelay()
    {
        float t = 0f;
        while (t < despawnTime)
        {
            if (!enableRandomMessages) yield break;
            t += Time.deltaTime;
            yield return null;
        }
        RemoveBubble(BubbleExit.Fade);
    }

    enum BubbleExit { Immediate, Fade, DriftAway }

    void RemoveBubble() => RemoveBubble(BubbleExit.Immediate);

    /// <summary>
    /// Ends the bubble: at once, fading out where it is (its time is up), or drifting away from the head while fading
    /// (a new line replaces it).
    /// </summary>
    void RemoveBubble(BubbleExit exit)
    {
        reactionId++;
        if (reactionCts != null) { reactionCts.Cancel(); reactionCts = null; }
        if (streamCoroutine != null) { StopCoroutine(streamCoroutine); streamCoroutine = null; }
        if (despawnCoroutine != null) { StopCoroutine(despawnCoroutine); despawnCoroutine = null; }
        if (activeBubble != null)
        {
            var go = activeBubble.bubbleObject;
            if (exit == BubbleExit.Immediate || go == null || !go.activeInHierarchy) activeBubble.Destroy();
            else
            {
                var rt = activeBubble.GetRectTransform();
                // away from the head: up, and out to the side the bubble is on
                Vector2 drift = exit == BubbleExit.DriftAway
                    ? new Vector2(rt.pivot.x > 0.5f ? -60f : 60f, 70f)
                    : new Vector2(0f, 15f);
                BubbleFadeOut.Begin(go, drift, exit == BubbleExit.DriftAway ? 1.2f : 0.6f);
            }
            activeBubble = null;
        }
        if (streamAudioSource != null && streamAudioSource.isPlaying) streamAudioSource.Stop();
        isBubbleActive = false;
        bubbleIsIdle = false;
        bubbleIsDrag = false;

        if (avatarAnimator != null) avatarAnimator.SetBool("isTalking", false);
    }

    bool IsInAllowedState()
    {
        if (avatarAnimator == null || allowedStates == null || allowedStates.Length == 0) return true;
        var current = avatarAnimator.GetCurrentAnimatorStateInfo(0);
        foreach (var s in allowedStates) if (!string.IsNullOrEmpty(s) && current.IsName(s)) return true;
        return false;
    }

    bool IsBlockedByObjects()
    {
        // no bubble over an open menu, the radial menu or the chat
        if (MenuActions.IsAnyMenuOpen()) return true;
        if (blockObjects == null || blockObjects.Count == 0) return false;
        foreach (var go in blockObjects) if (go != null && go.activeInHierarchy) return true;
        return false;
    }

    bool IsMessageAllowedByGender(AvatarMessage msg)
    {
        if (avatarAnimator == null) return true;
        if (!HasParam(isMaleHash)) return true;
        bool isMale = avatarAnimator.GetFloat(isMaleHash) > 0.5f;
        return msg.isHusbando ? isMale : !isMale;
    }

    bool HasParam(int hash)
    {
        var ps = avatarAnimator.parameters;
        for (int i = 0; i < ps.Length; i++)
            if (ps[i].nameHash == hash) return true;
        return false;
    }

    string GetCurrentStateName(AnimatorStateInfo stateInfo)
    {
        if (avatarAnimator == null) return "";
        var clips = avatarAnimator.GetCurrentAnimatorClipInfo(0);
        if (clips.Length > 0 && clips[0].clip != null) return clips[0].clip.name;
        return stateInfo.IsName("") ? "" : stateInfo.shortNameHash.ToString();
    }
}
