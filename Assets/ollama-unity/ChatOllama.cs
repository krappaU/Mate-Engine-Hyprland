using System;
using UnityEngine;
using System.Collections.Generic;
using ollama;
using UnityEngine.UI;
using System.Collections;
using System.Linq;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using LLMUnitySamples;

public class ChatOllama : MonoBehaviour, IChatBackend
{
    [Header("Containers")]
    public Transform chatContainer;
    public Transform inputContainer;

    [Header("Colors & Font")]
    public Color playerColor = new Color32(81, 164, 81, 255);
    public Color aiColor = new Color32(29, 29, 73, 255);
    public Color fontColor = Color.white;
    public Font font;
    public int fontSize = 16;

    [Header("Bubble Layout")]
    public int bubbleWidth = 600;
    public float textPadding = 10f;
    public float bubbleSpacing = 10f;
    public float bottomPadding = 10f;
    public Sprite sprite;
    public Sprite roundedSprite16;
    public Sprite roundedSprite32;
    public Sprite roundedSprite64;

    [Header("Input Settings")]
    public string inputPlaceholder = "Message me";

    [Header("Streaming Audio")]
    public AudioSource streamAudioSource;

    [Header("Bubble Materials")]
    public Material playerMaterial;
    public Material aiMaterial;
    [Header("Text Materials")]
    public Material playerTextMaterial;
    public Material aiTextMaterial;
    [Header("Scroll")]
    public ScrollRect scrollRect;
    public bool autoScrollOnNewMessage = true;
    public bool respectUserScroll = true;

    [Header("History")]
    [Min(0)] public int maxMessages = 100;
    public bool trimOnlyWhenAtBottom = true;
    public bool enableOffscreenTrim = false;

    [Header("Font Colors (per side)")]
    public Color playerFontColor = Color.white;
    public Color aiFontColor = Color.white;

    [Header("Rounded Sprite Radius")]
    [Range(0, 64)]
    public int cornerRadius = 16;

    private bool layoutDirty;

    private InputBubble inputBubble;
    private ChatToolbar toolbar;
    private List<Bubble> chatBubbles = new List<Bubble>();
    private bool blockInput = true;
    private BubbleUI playerUI, aiUI;
    private bool warmUpDone = false;
    private int lastBubbleOutsideFOV = -1;
    // the scene's chat list positions the bubbles with a layout group: then they are left to it
    private bool containerHasLayout;

    private Animator avatarAnimator;
    private Animator lastAvatarAnimator;
    private static readonly int isTalkingHash = Animator.StringToHash("isTalking");

    private Text aiBubbleText;
    private MarkdownTextAutoConverter markdowner;

    // the reply being generated
    private readonly ConcurrentQueue<string> tokenQueue = new ConcurrentQueue<string>();
    private volatile bool thinking;
    private bool gotText;
    private bool busy;
    private int requestId;
    private CancellationTokenSource cts;
    // a prompt whose reply failed (not in the history): Retry sends it again
    private string failedPrompt;

    private static string ActiveEngine => RemoteAI.ActiveEngine;
    private string Model => RemoteAI.GetModel(ActiveEngine);
    private string currentEngine;
    private bool started;

    public string EngineName => RemoteAI.Name(ActiveEngine);
    public bool Busy => busy;

    void Start()
    {
        avatarAnimator = GetComponent<Animator>();
        markdowner = FindFirstObjectByType<MarkdownTextAutoConverter>();
        containerHasLayout = chatContainer != null && chatContainer.GetComponent<LayoutGroup>() != null;

        if (font == null) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (cornerRadius <= 16) sprite = roundedSprite16;
        else if (cornerRadius <= 32) sprite = roundedSprite32;
        else sprite = roundedSprite64;

        playerUI = new BubbleUI
        {
            sprite = sprite,
            font = font,
            fontSize = fontSize,
            fontColor = playerFontColor,
            bubbleColor = playerColor,
            bottomPosition = 0,
            leftPosition = 0,
            textPadding = textPadding,
            bubbleOffset = bubbleSpacing,
            bubbleWidth = bubbleWidth,
            bubbleHeight = -1
        };

        aiUI = new BubbleUI
        {
            sprite = sprite,
            font = font,
            fontSize = fontSize,
            fontColor = aiFontColor,
            bubbleColor = aiColor,
            bottomPosition = 0,
            leftPosition = 1,
            textPadding = textPadding,
            bubbleOffset = bubbleSpacing,
            bubbleWidth = bubbleWidth,
            bubbleHeight = -1
        };

        Transform inputParent = inputContainer != null ? inputContainer : chatContainer;

        inputBubble = new InputBubble(inputParent, playerUI, "InputBubble", "Loading...", 4);
        inputBubble.AddSubmitListener(onInputFieldSubmit);
        inputBubble.AddValueChangedListener(onValueChanged);
        inputBubble.setInteractable(false);
        toolbar = ChatToolbar.Create(this, (RectTransform)inputParent, inputBubble.GetOuterRectTransform(), font,
            Mathf.Max(12, fontSize - 4), sprite, new Color(0.12f, 0.12f, 0.12f, 0.92f), Color.white);

        Ollama.AIName = "assistant";
        Ollama.playerName = "user";
        Ollama.LoadChatHistory(null, maxMessages > 0 ? maxMessages : 100);
        RebuildBubbles();
        instance = this;
        FindAvatarSmart();
        WarmUpCallback();
        currentEngine = ActiveEngine;
        started = true;
        _ = CheckServer();
    }

    /// <summary>
    /// Switches the remote chat to the engine picked in the settings or with /engine (Ollama, OpenAI, llama-swap).
    /// </summary>
    public void SyncEngine()
    {
        if (!started) return; // (Start reads the active engine itself)
        string engine = ActiveEngine;
        if (engine == currentEngine) return;
        currentEngine = engine;
        failedPrompt = null;
        if (busy) StopReply();
        _ = CheckServer();
    }

    /// <summary>The address or key in the settings was edited: is there a server, and does it have the model?</summary>
    public static void EndpointChanged()
    {
        if (instance == null || !instance.started) return;
        string endpoint = Endpoint;
        if (endpoint == instance.checkedEndpoint) return;
        _ = instance.CheckServer();
    }

    private string checkedEndpoint;
    private static string Endpoint => ActiveEngine + " " + RemoteAI.GetBaseUrl(ActiveEngine) + " " + RemoteAI.GetApiKey(ActiveEngine);

    /// <summary>Tells the user when the engine can't be reached, its key is missing or the model is missing, and picks a model if none is set.</summary>
    async Task CheckServer()
    {
        string engine = ActiveEngine;
        if (this == null) return;
        checkedEndpoint = Endpoint;
        if (engine == ChatEngineSelector.Ollama)
        {
            string version = await Ollama.Version();
            if (this == null || engine != ActiveEngine) return;
            if (version == null)
            {
                ShowNotice((Ollama.LastError ?? "Can't reach Ollama.") + "\nStart it, then just send your message.");
                return;
            }
        }
        else if (RemoteAI.NeedsKey(engine) && string.IsNullOrWhiteSpace(RemoteAI.GetApiKey(engine)))
        {
            ShowNotice("OpenAI needs an API key: set it in Settings > AI, then just send your message.");
            return;
        }
        var listed = await RemoteAI.ListModels(engine);
        if (this == null || engine != ActiveEngine) return;
        if (listed.models == null)
        {
            string hint = engine == ChatEngineSelector.Ollama ? "\nStart it, then just send your message." :
                engine == ChatEngineSelector.LlamaSwap ? "\nStart it, then just send your message." : "";
            ShowNotice((listed.error ?? $"Can't reach {RemoteAI.Name(engine)}.") + hint);
            return;
        }
        if (listed.models.Count == 0)
        {
            string empty = engine == ChatEngineSelector.Ollama
                ? "Ollama has no models yet: run `ollama pull <model>` (e.g. ollama pull llama3.2), then pick it with /model."
                : engine == ChatEngineSelector.LlamaSwap
                    ? "llama-swap has no models configured. Add one to its config, then pick it with /model."
                    : "OpenAI lists no models for this API key.";
            ShowNotice(empty);
            return;
        }
        string model = RemoteAI.GetModel(engine);
        // (these needn't list all they have: the picked one stays)
        if (RemoteAI.IsOpenAICompatible(engine) && !string.IsNullOrEmpty(model))
        {
            if (!listed.models.Contains(model))
                ShowNotice($"{RemoteAI.Name(engine)} doesn't list the model {model}. If it doesn't answer, pick another in the settings or with /model.");
            return;
        }
        if (string.IsNullOrEmpty(model) || !listed.models.Any(m => string.Equals(m, model, StringComparison.Ordinal)))
        {
            string picked = RemoteAI.PickDefaultModel(engine, listed.models);
            if (string.IsNullOrEmpty(picked)) return;
            RemoteAI.SetModel(engine, picked);
            if (SaveLoadHandler.Instance != null) SaveLoadHandler.Instance.SaveToDisk();
            FindFirstObjectByType<SettingsHandlerDropdowns>(FindObjectsInactive.Include)?.ShowModel(picked);
            ShowNotice(string.IsNullOrEmpty(model)
                ? $"Using the model {picked}. Change it in the settings or with /model."
                : $"The model {model} is not installed; using {picked}. Change it with /model.");
        }
    }

    void OnEnable()
    {
        layoutDirty = true;
        SetUiVisible(true);
        // (the choice may have opened it for another engine)
        SyncEngine();
        if (rebuild && !busy) RebuildBubbles();
    }

    void FindAvatarSmart()
    {
        Animator found = null;
        var loader = FindFirstObjectByType<VRMLoader>();
        if (loader != null)
        {
            var current = loader.GetCurrentModel();
            if (current != null) found = current.GetComponentsInChildren<Animator>(true).FirstOrDefault(a => a && a.gameObject.activeInHierarchy);
        }
        if (found == null)
        {
            var modelParent = GameObject.Find("Model");
            if (modelParent != null) found = modelParent.GetComponentsInChildren<Animator>(true).FirstOrDefault(a => a && a.gameObject.activeInHierarchy);
        }
        if (found == null)
        {
            var all = GameObject.FindObjectsByType<Animator>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            found = all.FirstOrDefault(a => a && a.isActiveAndEnabled);
        }
        if (found != avatarAnimator)
        {
            avatarAnimator = found;
            lastAvatarAnimator = avatarAnimator;
        }
    }

    void RefreshAvatarIfChanged()
    {
        if (avatarAnimator == null || lastAvatarAnimator == null || avatarAnimator != lastAvatarAnimator)
        {
            FindAvatarSmart();
        }
    }

    private void MarkLayoutDirty()
    {
        layoutDirty = true;
    }

    void OnDisable()
    {
        if (streamAudioSource != null && streamAudioSource.isPlaying)
        {
            streamAudioSource.Stop();
            streamAudioSource.volume = 1f;
        }
        if (avatarAnimator != null) avatarAnimator.SetBool(isTalkingHash, false);
        SetUiVisible(false);
    }

    void OnDestroy()
    {
        cts?.Cancel();
    }

    /// <summary>
    /// The input field, toolbar and bubbles are on the chat panel, which the LLMUnity chat shares: hide them while this
    /// chat is off.
    /// </summary>
    void SetUiVisible(bool visible)
    {
        if (inputBubble != null && inputBubble.bubbleObject != null) inputBubble.bubbleObject.SetActive(visible);
        if (toolbar != null) toolbar.gameObject.SetActive(visible);
        foreach (var b in chatBubbles)
            if (b.bubbleObject != null) b.bubbleObject.SetActive(visible);
    }

    Bubble AddBubble(string message, bool isPlayerMessage)
    {
        Bubble bubble = new Bubble(chatContainer, isPlayerMessage ? playerUI : aiUI, isPlayerMessage ? "PlayerBubble" : "AIBubble", message);
        chatBubbles.Add(bubble);
        bubble.OnResize(MarkLayoutDirty);

        var image = bubble.GetRectTransform().GetComponentInChildren<Image>(true);
        if (image != null)
        {
            image.material = isPlayerMessage ? playerMaterial : aiMaterial;
        }
        var text = bubble.GetRectTransform().GetComponentInChildren<Text>(true);
        if (text != null)
        {
            Material m = isPlayerMessage ? playerTextMaterial : aiTextMaterial;
            if (m != null)
            {
                text.material = m;
            }
        }

        if (autoScrollOnNewMessage && (!respectUserScroll || IsAtBottom()))
        {
            StartCoroutine(ScrollToBottomNextFrame());
        }

        TrimHistoryIfNeeded();
        layoutDirty = true;

        return bubble;
    }

    void TrimHistoryIfNeeded()
    {
        if (maxMessages <= 0) return;

        if (chatBubbles.Count > maxMessages)
        {
            if (!trimOnlyWhenAtBottom || IsAtBottom())
            {
                int removeCount = chatBubbles.Count - maxMessages;
                for (int i = 0; i < removeCount; i++)
                {
                    chatBubbles[i].Destroy();
                }
                chatBubbles.RemoveRange(0, removeCount);
                UpdateBubblePositions();
            }
        }
    }

    bool IsAtBottom(float tolerance = 0.01f)
    {
        if (scrollRect == null) return true;
        return scrollRect.verticalNormalizedPosition <= tolerance;
    }

    /// <summary>Shows the dialogue in <see cref="Ollama.ChatHistory"/>.</summary>
    const string PromptChanged = "The system prompt changed: she starts over from here and doesn't know what is above.";

    void RebuildBubbles()
    {
        rebuild = false;
        ClearBubbles();
        var history = Ollama.ChatHistory;
        if (history == null) return;
        var messages = history.Where(Ollama.IsDialogue).ToList();
        int start = maxMessages > 0 ? Mathf.Max(0, messages.Count - maxMessages) : 0;
        for (int i = start; i < messages.Count; i++)
        {
            if (messages[i].role != Ollama.PromptRole) AddBubble(messages[i].content, messages[i].role == Ollama.playerName);
            else if (i > start) ShowNotice(PromptChanged);
        }
        StartCoroutine(ScrollToBottomNextFrame());
    }

    void ClearBubbles()
    {
        foreach (var bubble in chatBubbles) bubble.Destroy();
        chatBubbles.Clear();
        lastBubbleOutsideFOV = -1;
        aiBubbleText = null;
        layoutDirty = true;
    }

    public void ShowNotice(string text)
    {
        if (chatContainer == null) return;
        var bubble = AddBubble(text, false);
        var t = bubble.bubbleObject.GetComponent<Text>();
        if (t != null) t.fontStyle = FontStyle.Italic;
        var image = bubble.GetRectTransform().GetComponentInChildren<Image>(true);
        if (image != null) image.color = new Color(image.color.r, image.color.g, image.color.b, image.color.a * 0.6f);
    }

    void onInputFieldSubmit(string newText)
    {
        inputBubble.ActivateInputField();
        if (blockInput)
        {
            StartCoroutine(BlockInteraction());
            return;
        }
        if (MEInput.GetKey(KeyCode.LeftShift) || MEInput.GetKey(KeyCode.RightShift))
        {
            // Shift+Enter: a new line (the field submits on Enter)
            inputBubble.SetText(inputBubble.GetText() + "\n");
            StartCoroutine(BlockInteraction());
            return;
        }

        string message = inputBubble.GetText().Replace("\v", "\n");
        if (message.Trim() == "")
        {
            StartCoroutine(BlockInteraction());
            return;
        }
        inputBubble.SetText("");
        if (ChatCommands.TryHandle(message, this))
        {
            StartCoroutine(BlockInteraction());
            return;
        }
        Send(ChatCommands.Unescape(message).Trim());
    }

    void Send(string message)
    {
        if (string.IsNullOrEmpty(Model))
        {
            ShowNotice(RemoteAI.NeedsKey(ActiveEngine) && string.IsNullOrWhiteSpace(RemoteAI.GetApiKey(ActiveEngine))
                ? "OpenAI needs an API key: set it in Settings > AI, then send it again."
                : $"No {EngineName} model is picked yet: pick one in the settings or with /model <name>, then send it again.");
            inputBubble.SetText(message);
            AllowInput();
            return;
        }
        failedPrompt = null;
        blockInput = true;
        busy = true;
        if (Ollama.UsePrompt(AIPrompt.Current ?? ""))
            ShowNotice(PromptChanged);
        AddBubble(message, true);
        Bubble aiBubble = AddBubble("...", false);
        aiBubbleText = aiBubble.bubbleObject.GetComponent<Text>();

        while (tokenQueue.TryDequeue(out _)) { }
        thinking = false;
        gotText = false;

        cts?.Dispose();
        cts = new CancellationTokenSource();
        int id = ++requestId;
        var task = RemoteAI.ChatStreamAsync(ActiveEngine, Model, message, token => tokenQueue.Enqueue(token), _ => thinking = true, cts.Token);
        _ = FinishReply(task, id, message, aiBubbleText);
    }

    /// <summary>Runs on the main thread once the reply is complete, failed or was stopped.</summary>
    async Task FinishReply(Task<Ollama.ChatResult> task, int id, string prompt, Text bubbleText)
    {
        Ollama.ChatResult result;
        try { result = await task; }
        catch (Exception e) { result = new Ollama.ChatResult { error = e.Message }; }
        if (this == null || id != requestId) return; // destroyed, or the chat was cleared meanwhile

        FlushTokens();
        busy = false;
        thinking = false;
        if (!string.IsNullOrEmpty(result.text))
        {
            Ollama.AddExchange(prompt, result.text);
            RecentTalk.AddExchange(prompt, result.text);
            Ollama.SaveChatHistory();
            if (result.cancelled) ShowNotice("Stopped.");
            else if (result.error != null) ShowNotice(result.error);
        }
        else
        {
            failedPrompt = prompt;
            string note = result.cancelled ? "Stopped." : result.error ?? "No reply.";
            if (!result.cancelled) note += "\nRetry sends it again.";
            if (bubbleText != null) SetBubbleText(bubbleText, note, true);
        }

        if (avatarAnimator != null) avatarAnimator.SetBool(isTalkingHash, false);
        if (streamAudioSource != null && streamAudioSource.isPlaying)
            StartCoroutine(FadeOutStreamAudio());
        AllowInput();
        layoutDirty = true;
        AddWaitingReactions();
    }

    // what she said by herself while a reply was being written: goes below it
    private static readonly List<string> waitingReactions = new List<string>();
    private static ChatOllama instance;
    private bool rebuild;

    /// <summary>
    /// Something she said by herself (a reaction): it belongs to the chat too. Shown there, and the model hears of it with
    /// the next message.
    /// </summary>
    public static void AddReaction(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        waitingReactions.Add(text);
        if (instance == null || !instance.busy) AddWaitingReactions();
    }

    static void AddWaitingReactions()
    {
        if (waitingReactions.Count == 0) return;
        // (without an instance they are shown from the history when the chat starts)
        bool shown = instance != null && instance.isActiveAndEnabled;
        if (instance != null && !shown) instance.rebuild = true;
        if (Ollama.UsePrompt(AIPrompt.Current ?? "") && shown) instance.ShowNotice(PromptChanged);
        foreach (var text in waitingReactions)
        {
            Ollama.AddReaction(text);
            if (shown) instance.AddBubble(text, false);
        }
        waitingReactions.Clear();
        Ollama.SaveChatHistory();
    }

    void SetBubbleText(Text text, string value, bool notice)
    {
        if (markdowner != null) markdowner.SetText(text, value);
        else text.text = value;
        if (notice) text.fontStyle = FontStyle.Italic;
        layoutDirty = true;
    }

    void FlushTokens()
    {
        if (aiBubbleText == null) { while (tokenQueue.TryDequeue(out _)) { } return; }
        while (tokenQueue.TryDequeue(out string token))
        {
            if (!gotText)
            {
                gotText = true;
                SetBubbleText(aiBubbleText, "", false);
            }
            if (markdowner != null) markdowner.AppendText(aiBubbleText, token);
            else aiBubbleText.text += token;
            layoutDirty = true;

            if (streamAudioSource != null && !streamAudioSource.isPlaying)
                streamAudioSource.Play();
            if (avatarAnimator != null) avatarAnimator.SetBool(isTalkingHash, true);
        }
    }

    public void StopReply()
    {
        cts?.Cancel();
    }

    public bool RetryLast()
    {
        if (busy) return false;
        string prompt = failedPrompt;
        if (prompt == null)
        {
            prompt = Ollama.RemoveLastExchange();
            if (prompt == null) return false;
            RecentTalk.RemoveLast();
            Ollama.SaveChatHistory();
        }
        RebuildBubbles();
        Send(prompt);
        return true;
    }

    public bool UndoLast()
    {
        if (busy) return false;
        string prompt = failedPrompt;
        failedPrompt = null;
        if (prompt == null)
        {
            prompt = Ollama.RemoveLastExchange();
            if (prompt == null) return false;
            RecentTalk.RemoveLast();
            Ollama.SaveChatHistory();
        }
        RebuildBubbles();
        // back in the input, to edit it
        inputBubble.SetText(prompt);
        AllowInput();
        return true;
    }

    public void ClearDialogue()
    {
        requestId++;
        cts?.Cancel();
        busy = false;
        waitingReactions.Clear();
        RecentTalk.Clear();
        AIReactions.ForgetLines();
        failedPrompt = null;
        while (tokenQueue.TryDequeue(out _)) { }
        Ollama.InitChat(maxMessages > 0 ? maxMessages : 100);
        DeleteAIHistory.DeleteFiles();
        ClearBubbles();
        if (streamAudioSource != null && streamAudioSource.isPlaying) streamAudioSource.Stop();
        if (avatarAnimator != null) avatarAnimator.SetBool(isTalkingHash, false);
        if (warmUpDone) AllowInput();
    }

    public bool HandleEngineCommand(string command, string argument)
    {
        if (command != "model") return false;
        _ = ModelCommand(argument);
        return true;
    }

    async Task ModelCommand(string argument)
    {
        string engine = ActiveEngine;
        if (string.IsNullOrEmpty(argument))
        {
            string list = await ChatCommands.DescribeModels(engine, RemoteAI.GetModel(engine));
            if (this != null && engine == ActiveEngine) ShowNotice(list);
            return;
        }
        var (model, isListed) = await ChatCommands.ResolveModel(engine, argument);
        if (this == null || engine != ActiveEngine) return;
        if (model == null)
        {
            ShowNotice($"No single {RemoteAI.Name(engine)} model matches \"{argument}\". /model lists them.");
            return;
        }
        RemoteAI.SetModel(engine, model);
        if (SaveLoadHandler.Instance != null) SaveLoadHandler.Instance.SaveToDisk();
        FindFirstObjectByType<SettingsHandlerDropdowns>(FindObjectsInactive.Include)?.ShowModel(model);
        ShowNotice($"Model: {model}" + (isListed ? "" : $"\n({RemoteAI.Name(engine)} doesn't list it: /model shows what it lists.)"));
    }

    private IEnumerator FadeOutStreamAudio(float duration = 0.5f)
    {
        float startVolume = streamAudioSource.volume;

        while (streamAudioSource.volume > 0f)
        {
            streamAudioSource.volume -= startVolume * Time.deltaTime / duration;
            yield return null;
        }

        streamAudioSource.Stop();
        streamAudioSource.volume = startVolume;
    }

    public void WarmUpCallback()
    {
        warmUpDone = true;
        inputBubble.SetPlaceHolderText(inputPlaceholder);
        AllowInput();
    }

    public void AllowInput()
    {
        blockInput = false;
        inputBubble.ReActivateInputField();
    }

    public void CancelRequests() => StopReply();

    IEnumerator<string> BlockInteraction()
    {
        inputBubble.setInteractable(false);
        yield return null;
        inputBubble.setInteractable(true);
        inputBubble.MoveTextEnd();
    }

    void onValueChanged(string newText)
    {
        if (MEInput.GetKey(KeyCode.Return))
        {
            if (inputBubble.GetText().Trim() == "")
                inputBubble.SetText("");
        }
    }

    public void UpdateBubblePositions()
    {
        var contentRect = chatContainer.GetComponent<RectTransform>();
        if (containerHasLayout)
        {
            // positioning them here too would fight the layout group: bubbles placed by hand after a layout pass sat
            // outside the view until the next pass (the chat seemed to vanish until the next message)
            LayoutRebuilder.MarkLayoutForRebuild(contentRect);
            return;
        }

        float y = bottomPadding;
        for (int i = chatBubbles.Count - 1; i >= 0; i--)
        {
            Bubble bubble = chatBubbles[i];
            RectTransform childRect = bubble.GetRectTransform();
            childRect.anchoredPosition = new Vector2(childRect.anchoredPosition.x, y);

            if (enableOffscreenTrim)
            {
                float containerHeight = contentRect.rect.height;
                if (y > containerHeight && lastBubbleOutsideFOV == -1)
                {
                    lastBubbleOutsideFOV = i;
                }
            }

            y += bubble.GetSize().y + bubbleSpacing;
        }
        contentRect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, y + bottomPadding);
    }

    void Update()
    {
        RefreshAvatarIfChanged();

        if (!inputBubble.inputFocused() && warmUpDone)
        {
            inputBubble.ActivateInputField();
            StartCoroutine(BlockInteraction());
        }

        if (busy && MEInput.GetKeyDown(KeyCode.Escape))
            StopReply();

        if (enableOffscreenTrim && lastBubbleOutsideFOV != -1)
        {
            for (int i = 0; i <= lastBubbleOutsideFOV && i < chatBubbles.Count; i++)
            {
                chatBubbles[i].Destroy();
            }
            chatBubbles.RemoveRange(0, Mathf.Min(lastBubbleOutsideFOV + 1, chatBubbles.Count));
            lastBubbleOutsideFOV = -1;
            UpdateBubblePositions();
        }

        if (busy && !gotText && thinking && aiBubbleText != null && tokenQueue.IsEmpty && aiBubbleText.text == "...")
            SetBubbleText(aiBubbleText, "(thinking...)", false);

        if (aiBubbleText != null && !tokenQueue.IsEmpty)
            FlushTokens();
    }

    public void ExitGame()
    {
        Debug.Log("Exit button clicked");
        Application.Quit();
    }

    IEnumerator ScrollToBottomNextFrame()
    {
        yield return null;
        Canvas.ForceUpdateCanvases();
        if (scrollRect != null)
            scrollRect.verticalNormalizedPosition = 0f;
    }

    void OnValidate()
    {
        if (cornerRadius <= 16) sprite = roundedSprite16;
        else if (cornerRadius <= 32) sprite = roundedSprite32;
        else sprite = roundedSprite64;
    }

    void LateUpdate()
    {
        if (!layoutDirty) return;
        layoutDirty = false;

        UpdateBubblePositions();

        if (autoScrollOnNewMessage && (!respectUserScroll || IsAtBottom()))
        {
            if (scrollRect != null) scrollRect.verticalNormalizedPosition = 0f;
        }
    }
}
