using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LLMUnity;
using UnityEngine;
using Application = UnityEngine.Application;

namespace ollama
{
    public static partial class Ollama
    {
        public static List<ChatMessage> ChatHistory;
        private static int HistoryLimit = 100;

        public static string playerName = "user";

        public static string AIName = "assistant";

        /// <summary>The result of <see cref="ChatStreamAsync"/>.</summary>
        public struct ChatResult
        {
            /// <summary>The reply (what arrived of it when cancelled or failed midway).</summary>
            public string text;
            /// <summary>What went wrong, for the user; null when the reply is complete or was cancelled.</summary>
            public string error;
            public bool cancelled;
            public bool Ok => error == null && !cancelled;
        }

        /// <summary>Start a brand new chat</summary>
        /// <param name="historyLimit">Number of messages to keep in memory <i>(includes both prompt and response, but <b>not</b> system)</i></param>
        /// <param name="system">Add a <b>System</b> prompt that is always active</param>
        public static void InitChat(int historyLimit = 100, string system = null)
        {
            if (ChatHistory == null)
                ChatHistory = new List<ChatMessage>();
            else
                ChatHistory.Clear();

            HistoryLimit = historyLimit;

            if (!string.IsNullOrEmpty(system))
                SetSystemPrompt(system);
        }

        /// <summary>
        /// Mate Engine: what she said by herself (a reaction). In the history for the dialogue shown and saved; the model
        /// gets it with the user's next message (<see cref="Messages"/>), as models expect the two to take turns.
        /// </summary>
        public const string ReactionRole = "reaction";
        /// <summary>Mate Engine: from here on another system prompt (its hash). What was said before stays, but isn't sent.</summary>
        public const string PromptRole = "prompt";
        const int MaxReactions = 20;

        /// <summary>Whether a message of the history is something to show (the marks: as a notice).</summary>
        public static bool IsDialogue(ChatMessage m) => m.role != "system";

        /// <summary>Adds what she said by herself (after <see cref="UsePrompt"/>); the oldest ones go, so that they don't push the dialogue out.</summary>
        public static void AddReaction(string text)
        {
            ChatHistory.Add(new ChatMessage { role = ReactionRole, content = text });
            if (ChatHistory.FindAll(m => m.role == ReactionRole).Count > MaxReactions)
                ChatHistory.RemoveAt(ChatHistory.FindIndex(m => m.role == ReactionRole));
            TrimHistory();
        }

        /// <summary>
        /// Sets the system prompt. If it isn't the one of the dialogue so far, that is left behind: a model goes on in the
        /// manner of the replies it is shown, whatever the prompt says. Returns whether there was anything to leave.
        /// </summary>
        public static bool UsePrompt(string system)
        {
            if (ChatHistory == null) LoadChatHistory(null, HistoryLimit > 0 ? HistoryLimit : 100);
            if (string.IsNullOrWhiteSpace(system)) RemoveSystemPrompt();
            else SetSystemPrompt(system);
            string hash = IO.Hash(system ?? "");
            int first = HasSystemPrompt() ? 1 : 0;
            int last = ChatHistory.FindLastIndex(m => m.role == PromptRole);
            if (last >= 0 && ChatHistory[last].content == hash) return false;
            var mark = new ChatMessage { role = PromptRole, content = hash };
            if (last < 0)
            {
                // a dialogue from before there were marks
                ChatHistory.Insert(first, mark);
                return false;
            }
            bool said = ChatHistory.Count > last + 1;
            ChatHistory.Add(mark);
            return said;
        }

        /// <summary>What the model gets: the system prompt, the dialogue since it is in use, and <paramref name="prompt"/>.</summary>
        public static List<ChatMessage> Messages(string prompt)
        {
            var messages = new List<ChatMessage>();
            if (HasSystemPrompt()) messages.Add(ChatHistory[0]);
            var remarks = new List<string>();
            void AddUser(string content)
            {
                int most = AIReactions.RecentCount;
                if (remarks.Count > most) remarks.RemoveRange(0, remarks.Count - most);
                if (remarks.Count > 0)
                    content = "(Before this message you said by yourself, on the desktop: \"" + string.Join("\" / \"", remarks) + "\")\n\n" + content;
                remarks.Clear();
                messages.Add(new ChatMessage { role = playerName, content = content });
            }
            for (int i = ChatHistory.FindLastIndex(m => m.role == PromptRole) + 1; i < ChatHistory.Count; i++)
            {
                var m = ChatHistory[i];
                if (m.role == ReactionRole) remarks.Add(m.content);
                else if (m.role == playerName) AddUser(m.content);
                else if (m.role != "system") messages.Add(m);
            }
            AddUser(prompt);
            return messages;
        }

        static string DefaultHistoryPath => Path.Combine(Application.persistentDataPath, "ZomeAI.json");

        /// <summary>Save the current Chat History (without the system prompt, like LLMUnity, which shares the file)</summary>
        /// <param name="fileName">If not provided, defaults to <see href="https://docs.unity3d.com/ScriptReference/Application-persistentDataPath.html">Application.persistentDataPath</see></param>
        public static void SaveChatHistory(string fileName = null)
        {
            if (string.IsNullOrEmpty(fileName))
                fileName = DefaultHistoryPath;
            var messages = new List<ChatMessage>();
            if (ChatHistory != null)
                foreach (var m in ChatHistory)
                    if (m.role != "system")
                        messages.Add(m);
            try
            {
                File.WriteAllText(fileName, JsonUtility.ToJson(new ChatListWrapper { chat = messages }));
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Ollama] cannot save the chat history to \"{fileName}\": {e.Message}");
            }
        }

        /// <summary>Load a Chat History</summary>
        /// <param name="fileName">If not provided, defaults to <see href="https://docs.unity3d.com/ScriptReference/Application-persistentDataPath.html">Application.persistentDataPath</see></param>
        /// <param name="historyLimit">Number of messages to keep in memory <i>(includes both prompt and response, but <b>not</b> system)</i></param>
        public static int LoadChatHistory(string fileName = null, int historyLimit = 100)
        {
            if (string.IsNullOrEmpty(fileName))
                fileName = DefaultHistoryPath;

            InitChat(historyLimit);
            if (!File.Exists(fileName))
                return 0;

            try
            {
                var loaded = JsonUtility.FromJson<ChatListWrapper>(File.ReadAllText(fileName))?.chat;
                if (loaded != null)
                    foreach (var m in loaded)
                        if (m.role != "system" && m.content != null)
                            ChatHistory.Add(m);
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Ollama] cannot read the chat history \"{fileName}\": {e.Message}");
            }
            TrimHistory();
            return ChatHistory.Count;
        }

        static void TrimHistory()
        {
            bool system = HasSystemPrompt();
            int limit = HistoryLimit + (system ? 1 : 0);
            while (ChatHistory.Count > limit)
            {
                // (the last mark stays)
                int first = system ? 1 : 0;
                if (ChatHistory[first].role == PromptRole && ChatHistory.FindLastIndex(m => m.role == PromptRole) == first) first++;
                if (first >= ChatHistory.Count) break;
                ChatHistory.RemoveAt(first);
            }
        }

        static readonly ConcurrentDictionary<string, object> thinkByModel = new();

        /// <summary>
        /// What to send as "think" for a model: thinking is slow for a chat, so it is turned off for models that can
        /// think (gpt-oss can't turn it off: "low"). null for models without thinking (sending false there is an error
        /// in some Ollama versions) and when the model can't be asked.
        /// </summary>
        public static async Task<object> ThinkSetting(string model, CancellationToken token = default)
        {
            if (string.IsNullOrEmpty(model)) return null;
            if (thinkByModel.TryGetValue(model, out var known)) return known;
            var info = await PostRequest<Response.Show>(JsonConvert.SerializeObject(new { model }), Endpoints.SHOW, token).ConfigureAwait(false);
            if (info == null)
                return null;
            object think = null;
            bool thinks = info.capabilities != null && Array.IndexOf(info.capabilities, "thinking") >= 0;
            if (thinks)
            {
                string family = info.details?["family"]?.ToString() ?? "";
                think = family.StartsWith("gptoss") || family.StartsWith("gpt-oss") || model.StartsWith("gpt-oss") ? "low" : (object)false;
            }
            thinkByModel[model] = think;
            return think;
        }

        /// <summary>
        /// Sends <paramref name="prompt"/> with the chat history and streams the reply. Doesn't change
        /// <see cref="ChatHistory"/> (it may be cleared meanwhile): add the exchange with <see cref="AddExchange"/>.
        /// Callbacks run on a worker thread.
        /// </summary>
        public static async Task<ChatResult> ChatStreamAsync(string model, string prompt, Action<string> onText,
            Action<string> onThinking = null, CancellationToken token = default, int keep_alive = 300)
        {
            if (ChatHistory == null) InitChat();
            var messages = Messages(prompt);

            var request = new Request.Chat(model, messages, true, keep_alive, null)
            {
                think = await ThinkSetting(model, token).ConfigureAwait(false)
            };
            StringBuilder reply = new StringBuilder();
            bool ok = await PostRequestStream(SerializeWithParameters(request), Endpoints.CHAT, (Response.Chat chunk) =>
            {
                if (chunk.message == null) return;
                if (!string.IsNullOrEmpty(chunk.message.thinking))
                    onThinking?.Invoke(chunk.message.thinking);
                if (!string.IsNullOrEmpty(chunk.message.content))
                {
                    reply.Append(chunk.message.content);
                    onText?.Invoke(chunk.message.content);
                }
            }, token).ConfigureAwait(false);

            var result = new ChatResult
            {
                text = reply.ToString(),
                cancelled = !ok && token.IsCancellationRequested,
            };
            if (!ok && !result.cancelled)
                result.error = LastError ?? "Ollama did not answer";
            else if (ok && reply.Length == 0)
                result.error = "The model sent an empty reply";
            return result;
        }

        /// <summary>Adds a prompt and its reply to the history.</summary>
        public static void AddExchange(string prompt, string reply)
        {
            if (ChatHistory == null) InitChat();
            ChatHistory.Add(new ChatMessage { role = playerName, content = prompt });
            ChatHistory.Add(new ChatMessage { role = AIName, content = reply });
            TrimHistory();
        }

        /// <summary>
        /// One reply to <paramref name="messages"/>, without the chat history. null on errors (see <see cref="LastError"/>).
        /// </summary>
        public static async Task<string> Complete(string model, List<ChatMessage> messages, Dictionary<string, object> options = null,
            CancellationToken token = default, int keep_alive = 300)
        {
            var request = new Request.Chat(model, messages, false, keep_alive, null)
            {
                think = await ThinkSetting(model, token).ConfigureAwait(false),
                options = options
            };
            var response = await PostRequest<Response.Chat>(SerializeWithParameters(request), Endpoints.CHAT, token).ConfigureAwait(false);
            return response?.message?.content;
        }

        /// <summary>Generate a response from prompt, with chat context/history</summary>
        /// <param name="model">Ollama Model Syntax (<b>eg.</b> gemma3:4b)</param>
        /// <param name="keep_alive">The duration <i>(in seconds)</i> to keep the model in memory</param>
        /// <returns>response string from the LLM, null on errors</returns>
        public static async Task<string> Chat(string model, string prompt, int keep_alive = 300, Texture2D image = null)
        {
            if (ChatHistory == null) InitChat();
            var messages = Messages(prompt);
            string reply = await Complete(model, messages, null, default, keep_alive);
            if (reply != null) AddExchange(prompt, reply);
            return reply;
        }

        /// <summary>Stream a response from prompt, with chat context/history</summary>
        /// <param name="onTextReceived">The callback to handle the streaming chunks</param>
        /// <param name="model">Ollama Model Syntax (<b>eg.</b> gemma3:4b)</param>
        /// <param name="keep_alive">The duration <i>(in seconds)</i> to keep the model in memory</param>
        public static async Task ChatStream(Action<string> onTextReceived, string model, string prompt,
            int keep_alive = 300, Texture2D image = null)
        {
            var result = await ChatStreamAsync(model, prompt, onTextReceived, null, default, keep_alive);
            if (!string.IsNullOrEmpty(result.text)) AddExchange(prompt, result.text);
            OnStreamFinished?.Invoke();
        }

        /// <summary>Removes the last exchange (the last user message and what follows it). Returns that user message.</summary>
        public static string RemoveLastExchange()
        {
            if (ChatHistory == null) return null;
            for (int i = ChatHistory.Count - 1; i >= 0; i--)
            {
                if (ChatHistory[i].role != playerName) continue;
                string prompt = ChatHistory[i].content;
                // (what she said by herself since then was no reply)
                ChatHistory.RemoveRange(i, 1);
                int reply = ChatHistory.FindIndex(i, m => m.role == AIName);
                if (reply >= 0) ChatHistory.RemoveAt(reply);
                return prompt;
            }
            return null;
        }

        public static bool HasSystemPrompt() => (ChatHistory != null) && (ChatHistory.Count > 0) && (ChatHistory[0].role == "system");

        public static void SetSystemPrompt(string system)
        {
            if (ChatHistory == null) InitChat();
            if (HasSystemPrompt())
                ChatHistory[0] = new ChatMessage{role = "system", content = system};
            else
                ChatHistory.Insert(0, new ChatMessage { role = "system", content = system });
        }

        public static string GetSystemPrompt()
        {
            return HasSystemPrompt() ? ChatHistory[0].content : null;
        }

        public static void RemoveSystemPrompt()
        {
            if (HasSystemPrompt()) ChatHistory.RemoveAt(0);
        }
    }
}
