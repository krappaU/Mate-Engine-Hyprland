using UnityEngine;
using System.Collections.Generic;
using System.Threading.Tasks;
using LLMUnity;
using UnityEngine.UI;
using System.Collections;
using System.Linq;

namespace LLMUnitySamples
{
    public class ChatBot : MonoBehaviour, IChatBackend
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

        [Header("LLM")]
        public LLMCharacter llmCharacter;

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
        private Task chatTask, warmUpTask;
        private bool rebuild; // something was said while the chat was closed
        // the scene's chat list positions the bubbles with a layout group: then they are left to it
        private bool containerHasLayout;
        private List<Bubble> chatBubbles = new List<Bubble>();
        private bool blockInput = true;
        private BubbleUI playerUI, aiUI;
        private bool warmUpDone = false;
        private int lastBubbleOutsideFOV = -1;

        private Animator avatarAnimator;
        private Animator lastAvatarAnimator;
        private static readonly int isTalkingHash = Animator.StringToHash("isTalking");


        void Start()
        {
            avatarAnimator = GetComponent<Animator>();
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

            ShowLoadedMessages();
            warmUpTask = llmCharacter.Warmup(WarmUpCallback);
            FindAvatarSmart();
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

        void OnEnable()
        {
            layoutDirty = true;
            SetUiVisible(true);
            if (rebuild && !Busy) RebuildBubbles();
        }

        /// <summary>She said something by herself (it is in the LLMCharacter's chat already).</summary>
        public void ReactionAdded(string text)
        {
            if (inputBubble == null) return; // (not started: shown with the loaded messages then)
            if (isActiveAndEnabled) AddBubble(text, false);
            else rebuild = true;
        }

        /// <summary>
        /// The input field, toolbar and bubbles are on the chat panel, which the Ollama chat shares: hide them while
        /// this chat is off.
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

        void ShowLoadedMessages()
        {
            var messages = llmCharacter.chat.Where(m => m.role != "system").ToList();
            int start = maxMessages > 0 ? Mathf.Max(0, messages.Count - maxMessages) : 0;
            for (int i = start; i < messages.Count; i++)
            {
                AddBubble(messages[i].content, messages[i].role == llmCharacter.playerName);
            }
            StartCoroutine(ScrollToBottomNextFrame());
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
            blockInput = true;

            AddBubble(message, true);
            Bubble aiBubble = AddBubble("...", false);

            if (streamAudioSource != null)
                streamAudioSource.Play();
            if (avatarAnimator != null) avatarAnimator.SetBool(isTalkingHash, true);

            LLMCharacter.MostReactions = AIReactions.RecentCount;
            // (the current model's prompt: another model may have been loaded since)
            AIPrompt.ApplyTo(llmCharacter);
            chatTask = Reply(
                message,
                (partial) => { if (aiBubble.bubbleObject != null) aiBubble.SetText(partial); layoutDirty = true; },
                () =>
                {
                    if (avatarAnimator != null) avatarAnimator.SetBool(isTalkingHash, false);

                    // the bubble is gone when the chat was cleared meanwhile
                    if (aiBubble.bubbleObject != null)
                    {
                        aiBubble.SetText(aiBubble.GetText());
                        RecentTalk.AddExchange(message, aiBubble.GetText());
                    }
                    layoutDirty = true;

                    if (streamAudioSource != null && streamAudioSource.isPlaying)
                        StartCoroutine(FadeOutStreamAudio());

                    AllowInput();
                }
            );
        }

        async Task Reply(string message, Callback<string> onText, EmptyCallback onDone)
        {
            await BuiltInAI.GiveWay();
            await llmCharacter.Chat(message, onText, onDone);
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

        public void CancelRequests()
        {
            llmCharacter.CancelRequests();
            if (inputBubble != null) AllowInput();
        }

        public string EngineName => "LLMUnity";

        public void StopReply() => CancelRequests();

        /// <summary>Removes the last user message and what follows it from the history; returns that message.</summary>
        string RemoveLastExchange()
        {
            var chat = llmCharacter.chat;
            for (int i = chat.Count - 1; i >= 1; i--)
            {
                if (chat[i].role != llmCharacter.playerName) continue;
                string prompt = chat[i].content;
                // (what she said by herself since then was no reply)
                chat.RemoveAt(i);
                int reply = chat.FindIndex(i, m => m.role == llmCharacter.AIName);
                if (reply >= 0) chat.RemoveAt(reply);
                RecentTalk.RemoveLast();
                if (!string.IsNullOrEmpty(llmCharacter.save)) _ = llmCharacter.Save(llmCharacter.save);
                return prompt;
            }
            return null;
        }

        void RebuildBubbles()
        {
            rebuild = false;
            ClearBubbles();
            ShowLoadedMessages();
        }

        public bool RetryLast()
        {
            if (Busy) return false;
            string prompt = RemoveLastExchange();
            if (prompt == null) return false;
            RebuildBubbles();
            Send(prompt);
            return true;
        }

        public bool UndoLast()
        {
            if (Busy) return false;
            string prompt = RemoveLastExchange();
            if (prompt == null) return false;
            RebuildBubbles();
            // back in the input, to edit it
            inputBubble.SetText(prompt);
            AllowInput();
            return true;
        }

        public void ClearDialogue()
        {
            RecentTalk.Clear();
            AIReactions.ForgetLines();
            if (!isActiveAndEnabled)
            {
                llmCharacter.ClearChat();
                ClearBubbles();
                DeleteAIHistory.DeleteFiles();
                return;
            }
            StartCoroutine(ClearWhenIdle());
        }

        IEnumerator ClearWhenIdle()
        {
            if (Busy)
            {
                CancelRequests();
                float until = Time.realtimeSinceStartup + 5f;
                while (Busy && Time.realtimeSinceStartup < until) yield return null;
            }
            llmCharacter.ClearChat();
            ClearBubbles();
            // after the reply ended: LLMCharacter saves the history when a reply completes
            DeleteAIHistory.DeleteFiles();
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

        public bool HandleEngineCommand(string command, string argument) => false;

        /// <summary>Whether a reply is still being generated.</summary>
        public bool Busy => chatTask != null && !chatTask.IsCompleted;

        /// <summary>Whether the model is still reading the chat so far.</summary>
        public bool WarmingUp => warmUpTask != null && !warmUpTask.IsCompleted;

        /// <summary>
        /// Removes the shown messages (the chat history itself is the LLMCharacter's: clear it there).
        /// </summary>
        public void ClearBubbles()
        {
            foreach (var bubble in chatBubbles) bubble.Destroy();
            chatBubbles.Clear();
            lastBubbleOutsideFOV = -1;
            if (streamAudioSource != null && streamAudioSource.isPlaying) streamAudioSource.Stop();
            if (avatarAnimator != null) avatarAnimator.SetBool(isTalkingHash, false);
            if (chatContainer != null) UpdateBubblePositions();
            if (warmUpDone && inputBubble != null) AllowInput();
        }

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
            if (containerHasLayout)
            {
                // positioning them here too would fight the layout group (bubbles placed after a layout pass sat
                // outside the view until the next one)
                LayoutRebuilder.MarkLayoutForRebuild(chatContainer.GetComponent<RectTransform>());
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
                    float containerHeight = chatContainer.GetComponent<RectTransform>().rect.height;
                    if (y > containerHeight && lastBubbleOutsideFOV == -1)
                    {
                        lastBubbleOutsideFOV = i;
                    }
                }

                y += bubble.GetSize().y + bubbleSpacing;
            }
            var contentRect = chatContainer.GetComponent<RectTransform>();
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

            if (Busy && MEInput.GetKeyDown(KeyCode.Escape))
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

        bool onValidateWarning = true;
        void OnValidate()
        {
            if (cornerRadius <= 16) sprite = roundedSprite16;
            else if (cornerRadius <= 32) sprite = roundedSprite32;
            else sprite = roundedSprite64;

            if (onValidateWarning && llmCharacter != null && !llmCharacter.remote && llmCharacter.llm != null && llmCharacter.llm.model == "")
            {
                Debug.LogWarning($"Please select a model in the {llmCharacter.llm.gameObject.name} GameObject!");
                onValidateWarning = false;
            }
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
}