using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ollama
{
    public static partial class Ollama
    {
        /// <summary>
        /// The user's own request parameters as text (Settings > AI > Ollama parameters), read at every chat and
        /// generate request; may be called on a worker thread. See <see cref="ParseParameters"/>.
        /// </summary>
        public static Func<string> UserParameters;

        // request fields of their own; everything else is a model option ("options" in the request)
        static readonly HashSet<string> requestFields = new(StringComparer.OrdinalIgnoreCase)
            { "keep_alive", "think", "format", "truncate", "shift", "logprobs", "top_logprobs" };
        // what the app itself fills in (another value would break the request or reading its reply)
        static readonly HashSet<string> reservedFields = new(StringComparer.OrdinalIgnoreCase)
            { "model", "messages", "prompt", "system", "stream", "tools", "images" };

        /// <summary>
        /// Reads parameters: one "name = value" (or "name: value") per line, "#" comments, or one JSON object. Returns
        /// what to merge into a request; <paramref name="error"/> says what was left out, or is null.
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
                        Add(result, p.Name, p.Value, ref error);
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
                Add(result, name, ParseValue(value), ref error);
            }
            return result;
        }

        static void Add(JObject to, string name, JToken value, ref string error)
        {
            name = name.ToLowerInvariant();
            if (reservedFields.Contains(name))
            {
                error ??= $"\"{name}\" is set by the app";
                return;
            }
            if (requestFields.Contains(name))
            {
                to[name] = value;
                return;
            }
            if (to["options"] is not JObject options) to["options"] = options = new JObject();
            if (name != "options") options[name] = value;
            else if (value is JObject more) options.Merge(more, replaceArrays);
            else error ??= "\"options\" must be a JSON object";
        }

        static readonly JsonMergeSettings replaceArrays = new() { MergeArrayHandling = MergeArrayHandling.Replace };

        /// <summary>A number, true/false, a JSON value, or else the text itself (30m).</summary>
        static JToken ParseValue(string value)
        {
            if (bool.TryParse(value, out bool b)) return b;
            try { return JToken.Parse(value); }
            catch (JsonException) { return value; }
        }

        /// <summary>The JSON of <paramref name="request"/> with the user's parameters, which win over the app's.</summary>
        static string SerializeWithParameters(Request.Base request)
        {
            string text = UserParameters?.Invoke();
            if (string.IsNullOrWhiteSpace(text)) return JsonConvert.SerializeObject(request);
            var json = JObject.FromObject(request);
            json.Merge(ParseParameters(text, out _), replaceArrays);
            return json.ToString(Formatting.None);
        }
    }
}
