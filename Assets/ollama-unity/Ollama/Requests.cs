using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace ollama
{
    /// <summary> https://github.com/ollama/ollama/blob/main/docs/api.md </summary>
    public static partial class Ollama
    {
        /// <summary>
        /// Server address: <c>OLLAMA_HOST</c> like the ollama CLI (<c>host</c>, <c>host:port</c> or a URL), else
        /// http://127.0.0.1:11434.
        /// </summary>
        public static readonly string Server = ResolveServer(Environment.GetEnvironmentVariable("OLLAMA_HOST"));

        /// <summary>The last request error in words, for showing to the user (null after a successful request).</summary>
        public static string LastError { get; private set; }

        // one client for everything; no overall timeout (streams and model loads can take minutes): requests
        // that need one pass a token
        private static readonly HttpClient httpClient = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        private static class Endpoints
        {
            public const string GENERATE = "api/generate";
            public const string CHAT = "api/chat";
            public const string LIST = "api/tags";
            public const string SHOW = "api/show";
            public const string VERSION = "api/version";
            public const string EMBEDDINGS = "api/embed";
        }

        static string ResolveServer(string host)
        {
            host = host?.Trim();
            if (string.IsNullOrEmpty(host))
                return "http://127.0.0.1:11434/";
            if (!host.Contains("://"))
                host = "http://" + host;
            if (Uri.TryCreate(host, UriKind.Absolute, out var uri))
            {
                var b = new UriBuilder(uri);
                // "0.0.0.0" is where a server listens, not an address to connect to
                if (b.Host == "0.0.0.0") b.Host = "127.0.0.1";
                if (uri.IsDefaultPort && !host.Substring(host.IndexOf("://") + 3).Contains(":")) b.Port = 11434;
                string s = b.Uri.ToString();
                return s.EndsWith("/") ? s : s + "/";
            }
            Debug.LogWarning($"[Ollama] OLLAMA_HOST=\"{host}\" is not an address; using http://127.0.0.1:11434");
            return "http://127.0.0.1:11434/";
        }

        static string Describe(Exception e)
        {
            for (var x = e; x != null; x = x.InnerException)
                if (x is System.Net.Sockets.SocketException)
                    return $"Can't reach Ollama at {Server.TrimEnd('/')}. Is it running? (ollama serve)";
            if (e is HttpRequestException)
                return $"Can't reach Ollama at {Server.TrimEnd('/')}: {e.Message}";
            return e.Message;
        }

        /// <summary>The "error" of an Ollama error reply, or the status line.</summary>
        static string ErrorFrom(int status, string body)
        {
            try
            {
                var err = JObject.Parse(body)?["error"]?.ToString();
                if (!string.IsNullOrEmpty(err))
                {
                    if (status == 404 && err.Contains("not found"))
                        return $"Ollama: {err}. Pick another model in the settings or run `ollama pull <model>`.";
                    return "Ollama: " + err;
                }
            }
            catch { }
            return $"Ollama answered HTTP {status}";
        }

        private static async Task<T> PostRequest<T>(string payload, string endpoint, CancellationToken token = default) where T : Response.Base
        {
            try
            {
                using var content = new StringContent(payload, Encoding.UTF8, "application/json");
                using var response = await httpClient.PostAsync(Server + endpoint, content, token).ConfigureAwait(false);
                string result = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    LastError = ErrorFrom((int)response.StatusCode, result);
                    Debug.LogWarning($"[Ollama] {endpoint}: {LastError}");
                    return default;
                }
                LastError = null;
                return JsonConvert.DeserializeObject<T>(result);
            }
            catch (OperationCanceledException)
            {
                LastError = token.IsCancellationRequested ? null : "Ollama took too long to answer";
                return default;
            }
            catch (Exception e)
            {
                LastError = Describe(e);
                Debug.LogWarning($"[Ollama] {endpoint}: {LastError}");
                return default;
            }
        }

        /// <summary>
        /// Streams an ndjson reply, one chunk per line. Returns false on errors (see <see cref="LastError"/>) and when
        /// cancelled (LastError null).
        /// </summary>
        private static async Task<bool> PostRequestStream<T>(string payload, string endpoint, Action<T> onChunkReceived, CancellationToken token = default) where T : Response.BaseResponse
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, Server + endpoint)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };
                // ResponseHeadersRead: read the chunks as they come
                using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    string body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    LastError = ErrorFrom((int)response.StatusCode, body);
                    Debug.LogWarning($"[Ollama] {endpoint}: {LastError}");
                    return false;
                }
                using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                using var reg = token.Register(() => { try { stream.Dispose(); } catch { } });

                int it = 0;
                while (true)
                {
                    string line = await reader.ReadLineAsync().ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    if (line == null)
                        break;
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    var chunk = JsonConvert.DeserializeObject<T>(line);
                    if (chunk == null) continue;
                    if (!string.IsNullOrEmpty(chunk.error))
                    {
                        // an error in the middle of a stream (e.g. the runner crashed)
                        LastError = "Ollama: " + chunk.error;
                        Debug.LogWarning($"[Ollama] {endpoint}: {LastError}");
                        return false;
                    }
                    if (++it > MaxIterations)
                    {
                        Debug.LogError($"[Ollama] stream has reached {MaxIterations} chunks, stopping it");
                        chunk.done = true;
                    }
                    onChunkReceived?.Invoke(chunk);
                    if (chunk.done)
                        break;
                }
                LastError = null;
                return true;
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                LastError = null;
                return false;
            }
            catch (Exception e)
            {
                LastError = Describe(e);
                Debug.LogWarning($"[Ollama] {endpoint}: {LastError}");
                return false;
            }
        }

        private static async Task<T> GetRequest<T>(string endpoint, CancellationToken token = default) where T : class
        {
            try
            {
                using var response = await httpClient.GetAsync(Server + endpoint, token).ConfigureAwait(false);
                string result = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    LastError = ErrorFrom((int)response.StatusCode, result);
                    return default;
                }
                LastError = null;
                return JsonConvert.DeserializeObject<T>(result);
            }
            catch (OperationCanceledException)
            {
                LastError = token.IsCancellationRequested ? null : $"Ollama at {Server.TrimEnd('/')} does not answer";
                return default;
            }
            catch (Exception e)
            {
                LastError = Describe(e);
                return default;
            }
        }

        /// <summary>Ollama's version, or null when the server can't be reached (in <paramref name="timeoutSeconds"/>).</summary>
        public static async Task<string> Version(float timeoutSeconds = 3f)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
            var v = await GetRequest<JObject>(Endpoints.VERSION, cts.Token).ConfigureAwait(false);
            if (v == null && LastError == null)
                LastError = $"Can't reach Ollama at {Server.TrimEnd('/')}. Is it running? (ollama serve)";
            return v?["version"]?.ToString();
        }
    }
}
