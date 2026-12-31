using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LLMUnity;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

/// <summary>
/// OpenAI-compatible Chat Completions client: OpenAI, llama-swap and the like. Base URLs are normalized to the
/// <c>.../v1</c> root, models come from <c>GET /models</c> and replies from <c>POST /chat/completions</c> (streaming
/// SSE or one JSON reply). Errors are returned in words, never including the API key.
/// </summary>
public static class OpenAICompatible
{
    public sealed class Config
    {
        public string Engine;
        /// <summary>"OpenAI" or "llama-swap", for messages.</summary>
        public string Name;
        /// <summary>Normalized base URL, without a trailing slash (e.g. https://api.openai.com/v1).</summary>
        public string BaseUrl;
        public string ApiKey;
        public string Parameters;
    }

    public sealed class ChatResult
    {
        public string text;
        public string error;
        public bool cancelled;
        public bool Ok => error == null && !cancelled;
    }

    public sealed class CompletionResult
    {
        public string text;
        public string error;
    }

    public sealed class ModelListResult
    {
        public List<string> models;
        public string error;
        public bool Ok => error == null && models != null;
    }

    static readonly HttpClient httpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

    static readonly HashSet<string> reservedFields = new(StringComparer.OrdinalIgnoreCase)
        { "model", "messages", "prompt", "stream", "tools", "input", "functions", "function_call" };

    static readonly JsonMergeSettings replaceArrays = new()
        { MergeArrayHandling = MergeArrayHandling.Replace, MergeNullValueHandling = MergeNullValueHandling.Merge };

    // reactions are one short line; what a model thinks before it counts too
    const int ThinkingTokens = 1500;
    // models (with their server) that had nothing left to say after thinking: they get room for it right away
    static readonly HashSet<string> thinkers = new();

    /// <summary>
    /// The API root for <paramref name="value"/>, or <paramref name="fallback"/> when it is empty or unusable: adds
    /// https:// when no scheme is given (http:// for this computer and the local network), strips a pasted endpoint (/chat/completions, /models), and adds /v1 when the
    /// address has no path (so http://localhost:8080 works for llama-swap).
    /// </summary>
    public static string NormalizeBaseUrl(string value, string fallback)
    {
        value = (value ?? "").Trim();
        if (value.Length == 0) value = fallback;
        if (string.IsNullOrEmpty(value)) return "";
        if (!value.Contains("://"))
            value = (Uri.TryCreate("http://" + value, UriKind.Absolute, out var bare) && IsLocal(bare) ? "http://" : "https://") + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri))
            value = fallback;
        if (!Uri.TryCreate(value, UriKind.Absolute, out uri))
            return fallback ?? "";
        try
        {
            string path = uri.AbsolutePath;
            foreach (var suffix in new[] { "/chat/completions", "/completions", "/models" })
            {
                if (path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    path = path.Substring(0, path.Length - suffix.Length);
                    break;
                }
            }
            path = path.TrimEnd('/');
            if (path.Length == 0) path = "/v1";
            var b = new UriBuilder(uri)
            {
                Path = path,
                Query = "",
                Fragment = ""
            };
            // "0.0.0.0" is where a server listens, not an address to connect to
            if (b.Host == "0.0.0.0") b.Host = "127.0.0.1";
            return b.Uri.ToString().TrimEnd('/');
        }
        catch
        {
            return fallback ?? "";
        }
    }

    /// <summary>On this computer or the local network: no encryption needed for the key.</summary>
    static bool IsLocal(Uri uri)
    {
        if (uri.IsLoopback || !uri.Host.Contains('.') && uri.HostNameType == UriHostNameType.Dns) return true;
        if (System.Net.IPAddress.TryParse(uri.Host.Trim('[', ']'), out var ip))
        {
            var b = ip.GetAddressBytes();
            return b.Length == 4
                ? b[0] is 0 or 10 or 127 || b[0] == 192 && b[1] == 168 || b[0] == 172 && b[1] is >= 16 and <= 31 ||
                  b[0] == 169 && b[1] == 254 || b[0] == 100 && b[1] is >= 64 and <= 127
                : (b[0] & 0xfe) == 0xfc || ip.IsIPv6LinkLocal;
        }
        foreach (var end in new[] { ".local", ".lan", ".home", ".internal", ".home.arpa", ".localhost" })
            if (uri.Host.EndsWith(end, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Without the API key (servers quote it in their errors) or a password in the address: for messages and the log.</summary>
    static string Safe(Config config, string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        string key = config.ApiKey?.Trim();
        if (!string.IsNullOrEmpty(key) && key.Length >= 4) text = text.Replace(key, "***");
        text = Regex.Replace(text, @"\bsk-[A-Za-z0-9_*.\-]+", "***");
        return Regex.Replace(text, @"://[^/@\s]+@", "://***@");
    }

    /// <summary>
    /// Reads the user's request parameters: one "name = value" (or "name: value") per line, "#" comments, or one JSON
    /// object. They go into the request object itself (temperature, max_tokens, ...). <paramref name="error"/> says
    /// what was left out, or is null.
    /// </summary>
    public static JObject ParseParameters(string text, out string error)
    {
        error = null;
        var result = new JObject();
        text = text?.Trim();
        if (string.IsNullOrEmpty(text)) return result;

        if (text.StartsWith("{"))
        {
            try
            {
                foreach (var p in JObject.Parse(text).Properties())
                    AddParameter(result, p.Name, p.Value, ref error);
            }
            catch (JsonException) { error = "Not valid JSON"; }
            return result;
        }

        var lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i].Trim().TrimEnd(',').Trim();
            if (line.Length == 0 || line.StartsWith("#")) continue;
            int at = line.IndexOfAny(new[] { '=', ':' });
            string name = at > 0 ? line.Substring(0, at).Trim().Trim('"') : "";
            string value = at > 0 ? line.Substring(at + 1).Trim() : "";
            if (name.Length == 0 || name.Contains(" ") || value.Length == 0)
            {
                error ??= $"Line {i + 1} is not \"name = value\"";
                continue;
            }
            AddParameter(result, name, ParseValue(value), ref error);
        }
        return result;
    }

    static void AddParameter(JObject to, string name, JToken value, ref string error)
    {
        name = name.ToLowerInvariant();
        if (reservedFields.Contains(name))
        {
            error ??= $"\"{name}\" is set by the app";
            return;
        }
        to[name] = value;
    }

    static JToken ParseValue(string value)
    {
        if (bool.TryParse(value, out bool b)) return b;
        try { return JToken.Parse(value); }
        catch (JsonException) { return value; }
    }

    static void MergeParameters(JObject request, string parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters)) return;
        var user = ParseParameters(parameters, out _);
        if (user.Count == 0) return;
        // (two names for one thing: the user's replaces the app's)
        if (HasTokenLimit(user))
        {
            request.Remove("max_tokens");
            request.Remove("max_completion_tokens");
        }
        request.Merge(user, replaceArrays);
        // ("temperature = null": leave it out)
        foreach (var p in user.Properties())
            if (p.Value.Type == JTokenType.Null) request.Remove(p.Name);
    }

    static bool HasTokenLimit(JObject o) => o["max_tokens"] != null || o["max_completion_tokens"] != null;

    /// <summary>OpenAI's models that think only know max_completion_tokens; max_tokens is an error there.</summary>
    static void NameTokenLimit(JObject request, Config config, string model)
    {
        if (config.Engine != ChatEngineSelector.OpenAI || !IsReasoningModel(model) || request["max_tokens"] is not { } limit) return;
        request.Remove("max_tokens");
        request["max_completion_tokens"] ??= limit;
    }

    static HttpRequestMessage NewRequest(HttpMethod method, string url, string payload, Config config)
    {
        var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrWhiteSpace(config.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey.Trim());
        if (payload != null)
            request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        return request;
    }

    static string ProviderName(Config config) => string.IsNullOrEmpty(config.Name) ? "OpenAI" : config.Name;

    static string Describe(Exception e, Config config) => Safe(config, DescribeRaw(e, config));

    static string DescribeRaw(Exception e, Config config)
    {
        string name = ProviderName(config);
        string url = (config.BaseUrl ?? "").TrimEnd('/');
        bool local = url.Contains("127.0.0.1") || url.Contains("localhost") || url.Contains("0.0.0.0");
        for (var x = e; x != null; x = x.InnerException)
            if (x is System.Net.Sockets.SocketException)
                return $"Can't reach {name} at {url}." + (local ? " Is it running?" : "");
        if (e is HttpRequestException)
            return $"Can't reach {name} at {url}: {e.Message}";
        return e.Message;
    }

    static string ErrorFrom(Config config, int status, string body) => Safe(config, ErrorFromRaw(config, status, body));

    static string ErrorFromRaw(Config config, int status, string body)
    {
        string name = ProviderName(config);
        string message = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                var root = JObject.Parse(body);
                var err = root["error"];
                if (err is JObject errorObject)
                    message = errorObject["message"]?.ToString() ?? errorObject.ToString(Formatting.None);
                else if (err != null && err.Type != JTokenType.Null)
                    message = err.Type == JTokenType.String ? err.Value<string>() : err.ToString(Formatting.None);
                else if (root["message"] != null)
                    message = root["message"].ToString();
            }
            catch
            {
                string trimmed = body.Trim();
                if (trimmed.Length > 0 && trimmed.Length < 300 && !trimmed.StartsWith("<"))
                    message = trimmed;
            }
        }
        if (status == 401 || status == 403)
            return $"{name}: {(string.IsNullOrEmpty(message) ? "unauthorized (check the API key)" : message)}";
        if (!string.IsNullOrEmpty(message))
        {
            if (status == 404 && message.IndexOf("model", StringComparison.OrdinalIgnoreCase) >= 0)
                return $"{name}: {message}. Pick another model in the settings or with /model.";
            return $"{name}: {message}";
        }
        return $"{name} answered HTTP {status}";
    }

    static string ErrorChunk(Config config, JToken error)
    {
        if (error is JObject errorObject)
            return Safe(config, $"{ProviderName(config)}: {errorObject["message"]?.ToString() ?? errorObject.ToString(Formatting.None)}");
        return Safe(config, $"{ProviderName(config)}: {error}");
    }

    static string StringValue(JToken token)
    {
        if (token == null || token.Type == JTokenType.Null) return null;
        return token.Type == JTokenType.String ? token.Value<string>() : token.ToString();
    }

    static string ContentText(JToken token)
    {
        if (token == null || token.Type == JTokenType.Null) return null;
        if (token.Type == JTokenType.String) return token.Value<string>();
        if (token is JArray parts)
        {
            var text = new StringBuilder();
            foreach (var part in parts)
            {
                if (part is JObject o)
                {
                    string t = StringValue(o["text"]) ?? StringValue(o["content"]);
                    if (!string.IsNullOrEmpty(t)) text.Append(t);
                }
                else if (part.Type == JTokenType.String)
                    text.Append(part.Value<string>());
            }
            return text.ToString();
        }
        return null;
    }

    /// <summary>
    /// A reply as it comes in. Servers that don't tell the model's thinking apart send it at the start of the reply, between
    /// &lt;think&gt; tags (possibly split over several pieces): it is taken out.
    /// </summary>
    sealed class Reply
    {
        const string Open = "<think>", Close = "</think>";
        readonly StringBuilder text = new();
        string held = "";
        bool started, inThinking;

        public bool Thought;        // it thought before (or instead of) answering
        public string FinishReason; // null: the server hasn't said that it is complete
        public string Text => text.ToString();

        public void Add(string piece, Action<string> onText, Action<string> onThinking)
        {
            if (string.IsNullOrEmpty(piece)) return;
            if (started)
            {
                Write(piece, onText);
                return;
            }
            held += piece;
            if (!inThinking)
            {
                string begin = held.TrimStart();
                if (begin.Length < Open.Length && Open.StartsWith(begin, StringComparison.OrdinalIgnoreCase)) return; // (may become the tag)
                if (!begin.StartsWith(Open, StringComparison.OrdinalIgnoreCase))
                {
                    Start(held, onText);
                    return;
                }
                inThinking = Thought = true;
                held = begin.Substring(Open.Length);
            }
            onThinking?.Invoke(piece);
            int end = held.IndexOf(Close, StringComparison.OrdinalIgnoreCase);
            if (end < 0) return;
            inThinking = false;
            string rest = held.Substring(end + Close.Length).TrimStart();
            held = "";
            // (the line breaks after the tag may come in the next piece)
            if (rest.Length > 0) Start(rest, onText);
        }

        /// <summary>Nothing more comes: what looked like the beginning of a tag was the reply.</summary>
        public void End(Action<string> onText)
        {
            if (!started && !inThinking && held.Trim().Length > 0) Start(held, onText);
        }

        void Start(string piece, Action<string> onText)
        {
            started = true;
            held = "";
            Write(Thought ? piece.TrimStart() : piece, onText);
        }

        void Write(string piece, Action<string> onText)
        {
            text.Append(piece);
            onText?.Invoke(piece);
        }

        public string EmptyError => FinishReason == "length"
            ? "The model reached its token limit before it said anything (max_tokens in the parameters)"
            : "The model sent an empty reply";
    }

    static string ApplyChunk(JObject chunk, Config config, Reply reply, Action<string> onText, Action<string> onThinking)
    {
        var error = chunk["error"];
        if (error != null && error.Type != JTokenType.Null)
            return ErrorChunk(config, error);
        if (!(chunk["choices"] is JArray choices) || choices.Count == 0) return null;
        if (!(choices[0] is JObject choice)) return null;
        if (StringValue(choice["finish_reason"]) is { Length: > 0 } finished) reply.FinishReason = finished;
        var delta = choice["delta"] as JObject ?? choice["message"] as JObject;
        if (delta == null) return null;
        string thinking = StringValue(delta["reasoning_content"]) ?? StringValue(delta["reasoning"]);
        if (!string.IsNullOrEmpty(thinking))
        {
            reply.Thought = true;
            onThinking?.Invoke(thinking);
        }
        reply.Add(ContentText(delta["content"]), onText, onThinking);
        return null;
    }

    /// <summary>The model ids the server lists, or null with an error in words. Never throws.</summary>
    public static async Task<ModelListResult> List(Config config, CancellationToken token = default)
    {
        try
        {
            using var request = NewRequest(HttpMethod.Get, config.BaseUrl + "/models", null, config);
            using var response = await httpClient.SendAsync(request, token).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string error = ErrorFrom(config, (int)response.StatusCode, body);
                Debug.LogWarning($"[{ProviderName(config)}] /models: {error}");
                return new ModelListResult { error = error };
            }
            var root = JObject.Parse(body);
            var data = root["data"] as JArray ?? root["models"] as JArray;
            if (data == null)
                return new ModelListResult { models = new List<string>() };
            var ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in data)
            {
                string id = item is JObject o
                    ? (StringValue(o["id"]) ?? StringValue(o["name"]))
                    : StringValue(item);
                if (!string.IsNullOrEmpty(id) && seen.Add(id)) ids.Add(id);
            }
            return new ModelListResult { models = ids };
        }
        catch (OperationCanceledException)
        {
            return new ModelListResult { error = Safe(config, $"Can't reach {ProviderName(config)} at {config.BaseUrl.TrimEnd('/')} (no answer).") };
        }
        catch (Exception e)
        {
            string error = Describe(e, config);
            Debug.LogWarning($"[{ProviderName(config)}] /models: {error}");
            return new ModelListResult { error = error };
        }
    }

    /// <summary>
    /// Streams a chat completion. Callbacks run on a worker thread. <see cref="ChatResult.error"/> is null on
    /// success; text may still hold what arrived before an error or a cancellation.
    /// </summary>
    public static async Task<ChatResult> ChatStreamAsync(Config config, string model, List<ChatMessage> messages,
        Action<string> onText, Action<string> onThinking, CancellationToken token = default)
    {
        var result = new ChatResult();
        var reply = new Reply();
        string name = ProviderName(config);
        try
        {
            var body = new JObject
            {
                ["model"] = model,
                ["messages"] = JToken.FromObject(messages),
                ["stream"] = true
            };
            MergeParameters(body, config.Parameters);
            NameTokenLimit(body, config, model);
            using var request = NewRequest(HttpMethod.Post, config.BaseUrl + "/chat/completions", body.ToString(Formatting.None), config);
            request.Headers.Accept.ParseAdd("text/event-stream");
            using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                string errorBody = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                result.error = ErrorFrom(config, (int)response.StatusCode, errorBody);
                Debug.LogWarning($"[{name}] /chat/completions: {result.error}");
                result.text = reply.Text;
                return result;
            }

            string media = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!string.Equals(media, "text/event-stream", StringComparison.OrdinalIgnoreCase))
            {
                // a server that answered with one JSON document instead of SSE
                string full = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                string trimmed = full.TrimStart();
                if (trimmed.StartsWith("{"))
                {
                    var chunk = JObject.Parse(trimmed);
                    result.error = ApplyChunk(chunk, config, reply, onText, onThinking);
                    reply.End(onText);
                    result.text = reply.Text;
                    if (result.error != null) Debug.LogWarning($"[{name}] /chat/completions: {result.error}");
                    else if (result.text.Length == 0) result.error = reply.EmptyError;
                    return result;
                }
                // otherwise treat it as line-delimited SSE from a string
                foreach (var rawLine in full.Split('\n'))
                {
                    token.ThrowIfCancellationRequested();
                    string error = ApplyStreamLine(rawLine, config, reply, onText, onThinking, out bool done);
                    if (error != null)
                    {
                        result.error = error;
                        Debug.LogWarning($"[{name}] /chat/completions: {error}");
                        result.text = reply.Text;
                        return result;
                    }
                    if (done) break;
                }
                reply.End(onText);
                result.text = reply.Text;
                if (result.text.Length == 0 && result.error == null) result.error = reply.EmptyError;
                return result;
            }

            using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            using var reg = token.Register(() => { try { stream.Dispose(); } catch { } });
            bool complete = false;
            while (true)
            {
                string line = await reader.ReadLineAsync().ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                if (line == null) break;
                string error = ApplyStreamLine(line, config, reply, onText, onThinking, out bool done);
                if (error != null)
                {
                    result.error = error;
                    Debug.LogWarning($"[{name}] /chat/completions: {error}");
                    result.text = reply.Text;
                    return result;
                }
                if (done)
                {
                    complete = true;
                    break;
                }
            }
            reply.End(onText);
            result.text = reply.Text;
            // (a proxy closes the connection properly even when the server behind it died)
            if (!complete && reply.FinishReason == null) result.error = $"{name}: the connection ended before the reply was complete";
            else if (result.text.Length == 0) result.error = reply.EmptyError;
            return result;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            result.text = reply.Text;
            result.cancelled = true;
            return result;
        }
        catch (Exception e)
        {
            result.text = reply.Text;
            result.error = Describe(e, config);
            Debug.LogWarning($"[{name}] /chat/completions: {result.error}");
            return result;
        }
    }

    static string ApplyStreamLine(string line, Config config, Reply reply,
        Action<string> onText, Action<string> onThinking, out bool done)
    {
        done = false;
        if (string.IsNullOrWhiteSpace(line)) return null;
        line = line.TrimEnd('\r');
        if (line.StartsWith(":")) return null;
        string data;
        if (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            data = line.Substring(5).TrimStart();
        else if (line.StartsWith("{"))
            data = line;
        else
            return null;
        if (data.Length == 0) return null;
        if (data == "[DONE]")
        {
            done = true;
            return null;
        }
        try
        {
            var chunk = JObject.Parse(data);
            return ApplyChunk(chunk, config, reply, onText, onThinking);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    static bool IsReasoningModel(string model)
    {
        if (string.IsNullOrEmpty(model)) return false;
        // (o1, o3, o4-mini, ...; gpt-5 and later)
        return Regex.IsMatch(model, @"^(o\d|gpt-([5-9]|\d\d))", RegexOptions.IgnoreCase);
    }

    /// <summary>
    /// One reply without streaming, with <paramref name="messages"/> and optional request options (temperature,
    /// num_predict -> max_tokens / max_completion_tokens), without thinking where that can be turned off. null with <paramref name="result"/>.error on failure or
    /// cancellation.
    /// </summary>
    public static async Task<CompletionResult> Complete(Config config, string model, List<ChatMessage> messages,
        Dictionary<string, object> options = null, CancellationToken token = default)
    {
        string name = ProviderName(config);
        try
        {
            var body = new JObject
            {
                ["model"] = model,
                ["messages"] = JToken.FromObject(messages),
                ["stream"] = false
            };
            bool reasoning = config.Engine == ChatEngineSelector.OpenAI && IsReasoningModel(model);
            string thinker = config.BaseUrl + " " + model;
            bool room;
            lock (thinkers) room = reasoning || thinkers.Contains(thinker);
            if (options != null)
            {
                foreach (var pair in options)
                {
                    string key = pair.Key == "num_predict" ? "max_tokens" : pair.Key;
                    if (key == "think" || key == "num_ctx") continue;
                    // (OpenAI's reasoning models take no temperature)
                    if (reasoning && key == "temperature") continue;
                    body[key] = pair.Value == null ? JValue.CreateNull() : JToken.FromObject(pair.Value);
                }
                if (room && body["max_tokens"] != null) body["max_tokens"] = ThinkingTokens;
            }
            // one short line needs no thinking (as with Ollama); the user's parameters can turn it on
            if (config.Engine == ChatEngineSelector.LlamaSwap)
                body["chat_template_kwargs"] = new JObject { ["enable_thinking"] = false };
            else if (reasoning && !Regex.IsMatch(model, "chat|-pro|^o1-mini", RegexOptions.IgnoreCase))
                body["reasoning_effort"] = "low";
            MergeParameters(body, config.Parameters);
            NameTokenLimit(body, config, model);
            bool ownLimit = HasTokenLimit(ParseParameters(config.Parameters, out _));
            var (responseBody, failed) = await Post(config, body, token).ConfigureAwait(false);
            if (failed != null) return new CompletionResult { error = failed };
            var reply = ReadReply(responseBody, config, out string wrong);
            if (wrong == null && reply.Text.Trim().Length == 0 && (reply.Thought || reply.FinishReason == "length") && !room && !ownLimit)
            {
                // it thinks all the same (gpt-oss, for one): again, with room for that
                lock (thinkers) thinkers.Add(thinker);
                body["max_tokens"] = ThinkingTokens;
                (responseBody, failed) = await Post(config, body, token).ConfigureAwait(false);
                if (failed != null) return new CompletionResult { error = failed };
                reply = ReadReply(responseBody, config, out wrong);
            }
            if (wrong != null) return new CompletionResult { error = wrong };
            string text = reply.Text.Trim();
            return text.Length > 0 ? new CompletionResult { text = text } : new CompletionResult { error = $"{name}: {reply.EmptyError}" };
        }
        catch (OperationCanceledException)
        {
            return new CompletionResult { error = token.IsCancellationRequested ? null : $"{name} took too long to answer" };
        }
        catch (Exception e)
        {
            string error = Describe(e, config);
            Debug.LogWarning($"[{name}] /chat/completions: {error}");
            return new CompletionResult { error = error };
        }
    }

    /// <summary>Sends <paramref name="body"/> to the chat endpoint: the answer, or what went wrong in words.</summary>
    static async Task<(string body, string error)> Post(Config config, JObject body, CancellationToken token)
    {
        using var request = NewRequest(HttpMethod.Post, config.BaseUrl + "/chat/completions", body.ToString(Formatting.None), config);
        using var response = await httpClient.SendAsync(request, token).ConfigureAwait(false);
        string answer = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
        if (response.IsSuccessStatusCode) return (answer, null);
        string error = ErrorFrom(config, (int)response.StatusCode, answer);
        Debug.LogWarning($"[{ProviderName(config)}] /chat/completions: {error}");
        return (null, error);
    }

    static Reply ReadReply(string body, Config config, out string error)
    {
        var reply = new Reply();
        var root = JObject.Parse(body);
        error = ApplyChunk(root, config, reply, null, null);
        if (error != null) return reply;
        if (!(root["choices"] is JArray { Count: > 0 } choices) || !(choices[0] is JObject choice))
        {
            error = $"{ProviderName(config)}: the reply has no choices";
            return reply;
        }
        if (choice["message"] == null) reply.Add(ContentText(choice["text"]), null, null);
        reply.End(null);
        return reply;
    }
}
