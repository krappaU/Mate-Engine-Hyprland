using System;
using System.Collections.Generic;
using LLMUnity;
using Newtonsoft.Json;
using UnityEngine;

namespace ollama
{
    public static partial class Ollama
    {
        private static class Request
        {
            public abstract class Base
            {
                public string model;
                public int keep_alive;
            }

            public class Generate : Base
            {
                public string prompt;
                public bool stream;
                public string format;
                public string[] images;

                public Generate(string model, string prompt, bool stream, int keep_alive, string format = null, string[] images = null)
                {
                    this.model = model;
                    this.prompt = prompt;
                    this.stream = stream;
                    this.format = format;
                    this.images = images;
                    this.keep_alive = keep_alive;
                }
            }

            public class Chat : Base
            {
                public List<ChatMessage> messages;
                [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
                public List<Tool> tools;
                public bool stream;
                /// <summary>false/true, or "low"/"medium"/"high" (gpt-oss); null: the model's default</summary>
                [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
                public object think;
                /// <summary>Model options (temperature, num_predict, ...); null: the model's defaults</summary>
                [JsonProperty(NullValueHandling = NullValueHandling.Ignore)]
                public Dictionary<string, object> options;

                public Chat(string model, List<ChatMessage> messages, bool stream, int keep_alive, List<Tool> tools)
                {
                    this.model = model;
                    this.messages = messages;
                    this.tools = tools;
                    this.stream = stream;
                    this.keep_alive = keep_alive;
                }
            }

            public class Embeddings : Base
            {
                public string[] input;

                public Embeddings(string model, string input, int keep_alive)
                {
                    this.model = model;
                    this.input = new string[] { input };
                    this.keep_alive = keep_alive;
                }

                public Embeddings(string model, string[] input, int keep_alive)
                {
                    this.model = model;
                    this.input = input;
                    this.keep_alive = keep_alive;
                }
            }
        }

        private static class Response
        {
            public abstract class Base { };

            public class Generate : BaseResponse
            {
                public string response;
            }

            public class Chat : BaseResponse
            {
                public ReplyMessage message;
            }

            public abstract class BaseResponse : Base
            {
                public string model;
                public DateTime created_at;
                public bool done;
                public string done_reason;
                /// <summary>Set when Ollama reports an error (also in the middle of a stream).</summary>
                public string error;
#if OLLAMA_ADVANCED
                public int[] context;
                public long total_duration;
                public long load_duration;
                public int prompt_eval_count;
                public long prompt_eval_duration;
                public int eval_count;
                public long eval_duration;
#endif
            }

            public class Show : Base
            {
                public string[] capabilities;
                public Newtonsoft.Json.Linq.JObject details;
            }

            public class List : Base
            {
                public Model[] models;
            }

            public class Embeddings : Base
            {
                public float[][] embeddings;
#if OLLAMA_ADVANCED
                public string model;
                public long total_duration;
                public long load_duration;
                public int prompt_eval_count;
#endif
            }
        }

        /// <summary>A message in a chat reply.</summary>
        public class ReplyMessage
        {
            public string role;
            public string content;
            /// <summary>Reasoning of thinking models (when "think" is on)</summary>
            public string thinking;
            public ToolCall[] tool_calls;
        }

        public class Model
        {
            public string name;
            public DateTime modified_at;
            public long size;
            public string digest;
            public ModelDetail details;

            public class ModelDetail
            {
                public string format;
                public string family;
                public string[] families;
                public string parameter_size;
                public string quantization_level;
            }
        }

        private class Message
        {
            public string role;
            public string content;
            public string[] images;
            public ToolCall[] tool_calls;

            public Message(string role, string content, string image = null)
            {
                this.role = role;
                this.content = content;
                this.images = (image == null) ? null : new string[] { image };
            }
        }


        private static string[] EncodeTextures(Texture2D[] textures, bool fullQuality = true)
        {
            if (textures == null)
                return null;

            int l = textures.Length;
            string[] imagesBase64 = new string[l];

            for (int i = 0; i < l; i++)
                imagesBase64[i] = Texture2Base64(textures[i], fullQuality);

            return imagesBase64;
        }

        private static string Texture2Base64(Texture2D texture, bool fullQuality = true)
        {
            if (texture == null) return null;
            return Convert.ToBase64String(fullQuality ? texture.EncodeToPNG() : texture.EncodeToJPG());
        }
    }
}
