using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LLMUnity;

/// <summary>
/// The remote chat engines (Ollama, OpenAI and llama-swap): per-engine settings, the model lists, streaming chat and
/// one-shot completions (reactions). The chat history itself stays in <see cref="ollama.Ollama"/> and is shared by all
/// of them. OpenAI and llama-swap both go through <see cref="OpenAICompatible"/>; llama-swap is an OpenAI-compatible
/// proxy in front of local llama.cpp servers.
/// </summary>
public static class RemoteAI
{
    public const string Ollama = ChatEngineSelector.Ollama;
    public const string OpenAI = ChatEngineSelector.OpenAI;
    public const string LlamaSwap = ChatEngineSelector.LlamaSwap;

    public const string OpenAiDefaultBaseUrl = "https://api.openai.com/v1";
    public const string LlamaSwapDefaultBaseUrl = "http://127.0.0.1:8080/v1";

    static SaveLoadHandler.SettingsData Data => SaveLoadHandler.Instance?.data;

    /// <summary>Whether <paramref name="engine"/> is one of the remote engines (not the built-in one, not "ask").</summary>
    public static bool IsRemote(string engine) => engine == Ollama || engine == OpenAI || engine == LlamaSwap;
    public static bool IsOpenAICompatible(string engine) => engine == OpenAI || engine == LlamaSwap;

    // the remote engine in use last: "ask" keeps the chat that is open
    static string lastRemote = Ollama;

    /// <summary>The choice shown for "ask" has Ollama and the built-in engine.</summary>
    public static void ForgetLast() => lastRemote = Ollama;

    /// <summary>The engine the remote chat and the model settings use: the picked remote engine, else the last one (Ollama at first).</summary>
    public static string ActiveEngine
    {
        get
        {
            string engine = ChatEngineSelector.Current;
            if (IsRemote(engine)) lastRemote = engine;
            return lastRemote;
        }
    }

    public static string Name(string engine)
    {
        if (engine == Ollama) return "Ollama";
        if (engine == OpenAI) return "OpenAI";
        if (engine == LlamaSwap) return "llama-swap";
        if (engine == ChatEngineSelector.LLMUnity) return "LLMUnity";
        return "Ask";
    }

    public static string DefaultBaseUrl(string engine) =>
        engine == OpenAI ? OpenAiDefaultBaseUrl : engine == LlamaSwap ? LlamaSwapDefaultBaseUrl : "";

    public static string GetBaseUrl(string engine)
    {
        if (!IsOpenAICompatible(engine)) return "";
        var data = Data;
        string value = engine == OpenAI ? data?.openAiBaseUrl : data?.llamaSwapBaseUrl;
        return OpenAICompatible.NormalizeBaseUrl(value, DefaultBaseUrl(engine));
    }

    public static void SetBaseUrl(string engine, string value)
    {
        var data = Data;
        if (data == null) return;
        if (engine == OpenAI) data.openAiBaseUrl = value ?? "";
        else if (engine == LlamaSwap) data.llamaSwapBaseUrl = value ?? "";
    }

    /// <summary>OpenAI itself, which wants a key; other servers may do without.</summary>
    public static bool NeedsKey(string engine) => engine == OpenAI && GetBaseUrl(engine).StartsWith("https://api.openai.com", StringComparison.OrdinalIgnoreCase);

    public static string GetApiKey(string engine)
    {
        if (!IsOpenAICompatible(engine)) return "";
        var data = Data;
        return (engine == OpenAI ? data?.openAiApiKey : data?.llamaSwapApiKey) ?? "";
    }

    public static void SetApiKey(string engine, string value)
    {
        var data = Data;
        if (data == null) return;
        if (engine == OpenAI) data.openAiApiKey = value ?? "";
        else if (engine == LlamaSwap) data.llamaSwapApiKey = value ?? "";
    }

    public static string GetModel(string engine)
    {
        var data = Data;
        if (data == null) return "";
        if (engine == OpenAI) return data.openAiModel ?? "";
        if (engine == LlamaSwap) return data.llamaSwapModel ?? "";
        return data.ollamaModel ?? "";
    }

    public static void SetModel(string engine, string model)
    {
        var data = Data;
        if (data == null) return;
        if (engine == OpenAI) data.openAiModel = model ?? "";
        else if (engine == LlamaSwap) data.llamaSwapModel = model ?? "";
        else if (engine == Ollama) data.ollamaModel = model ?? "";
    }

    /// <summary>The reaction model picked for <paramref name="engine"/> (empty: the chat's model).</summary>
    public static string GetReactionModel(string engine)
    {
        var data = Data;
        if (data == null) return "";
        if (engine == OpenAI) return data.reactionOpenAiModel ?? "";
        if (engine == LlamaSwap) return data.reactionLlamaSwapModel ?? "";
        return data.reactionModel ?? "";
    }

    public static void SetReactionModel(string engine, string model)
    {
        var data = Data;
        if (data == null) return;
        if (engine == OpenAI) data.reactionOpenAiModel = model ?? "";
        else if (engine == LlamaSwap) data.reactionLlamaSwapModel = model ?? "";
        else if (engine == Ollama) data.reactionModel = model ?? "";
    }

    /// <summary>The model for a reaction: the reaction model if one was picked, else the chat's.</summary>
    public static string GetReactionOrDefaultModel(string engine)
    {
        string reaction = GetReactionModel(engine);
        return string.IsNullOrEmpty(reaction) ? GetModel(engine) : reaction;
    }

    public static string GetParameters(string engine)
    {
        var data = Data;
        if (data == null) return "";
        if (engine == OpenAI) return data.openAiParameters ?? "";
        if (engine == LlamaSwap) return data.llamaSwapParameters ?? "";
        return data.ollamaParameters ?? "";
    }

    public static void SetParameters(string engine, string text)
    {
        var data = Data;
        if (data == null) return;
        if (engine == OpenAI) data.openAiParameters = text ?? "";
        else if (engine == LlamaSwap) data.llamaSwapParameters = text ?? "";
        else data.ollamaParameters = text ?? "";
    }

    public static string ParametersTitle(string engine) =>
        engine == OpenAI ? "OPENAI PARAMETERS" : engine == LlamaSwap ? "LLAMA-SWAP PARAMETERS" : "OLLAMA PARAMETERS";

    public static string ParametersHint(string engine) =>
        engine == OpenAI ? "Sent with every request to OpenAI, one per line" :
        engine == LlamaSwap ? "Sent with every request to llama-swap, one per line" :
        "Sent with every request to Ollama, one per line";

    public static string ParametersExample(string engine) =>
        engine == Ollama ? "keep_alive = 30m\nnum_ctx = 8192" :
        engine == OpenAI ? "max_completion_tokens = 2000" : "temperature = 0.7\nmax_tokens = 2000";

    /// <summary>What is wrong with the parameters' text for <paramref name="engine"/>, or null.</summary>
    public static string ParameterError(string engine, string text)
    {
        if (engine == Ollama)
        {
            ollama.Ollama.ParseParameters(text, out string error);
            return error;
        }
        OpenAICompatible.ParseParameters(text, out string openAiError);
        return openAiError;
    }

    public static OpenAICompatible.Config Config(string engine)
    {
        var config = new OpenAICompatible.Config
        {
            Engine = engine,
            Name = Name(engine),
            Parameters = GetParameters(engine),
            BaseUrl = GetBaseUrl(engine),
            ApiKey = GetApiKey(engine)
        };
        return config;
    }

    /// <summary>The models of <paramref name="engine"/> (Ollama tags, OpenAI's or llama-swap's /v1/models).</summary>
    public static async Task<OpenAICompatible.ModelListResult> ListModels(string engine, float timeoutSeconds = 5f)
    {
        if (engine == Ollama)
        {
            var models = await ollama.Ollama.List();
            return new OpenAICompatible.ModelListResult
            {
                models = models?.Select(m => m.name).ToList(),
                error = models == null
                    ? (ollama.Ollama.LastError ??
                       $"Can't reach Ollama at {ollama.Ollama.Server.TrimEnd('/')}. Is it running? (ollama serve)")
                    : null
            };
        }
        if (NeedsKey(engine) && string.IsNullOrWhiteSpace(GetApiKey(engine)))
            return new OpenAICompatible.ModelListResult { error = "OpenAI needs an API key: set it in Settings > AI." };
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        return await OpenAICompatible.List(Config(engine), cts.Token);
    }

    /// <summary>The model picked when none was set (or Ollama doesn't have the old one anymore).</summary>
    public static string PickDefaultModel(string engine, IReadOnlyList<string> models)
    {
        if (models == null || models.Count == 0) return "";
        if (engine != OpenAI) return models[0];
        string[] preferred =
        {
            "gpt-4o-mini", "gpt-4.1-mini", "gpt-5-mini", "gpt-4o", "gpt-4.1", "gpt-5",
            "o4-mini", "o3-mini", "gpt-4-turbo", "gpt-3.5-turbo"
        };
        foreach (var candidate in preferred)
        {
            string hit = models.FirstOrDefault(m => string.Equals(m, candidate, StringComparison.OrdinalIgnoreCase));
            if (hit != null) return hit;
        }
        string[] nonChat = { "embed", "tts", "whisper", "dall-e", "audio", "realtime", "moderation", "search", "transcribe", "image" };
        foreach (var model in models)
        {
            string lower = model.ToLowerInvariant();
            if (!nonChat.Any(x => lower.Contains(x))) return model;
        }
        return models[0];
    }

    /// <summary>Streams a chat reply with the shared chat history, from <paramref name="engine"/>.</summary>
    public static async Task<ollama.Ollama.ChatResult> ChatStreamAsync(string engine, string model, string prompt,
        Action<string> onText, Action<string> onThinking, CancellationToken token = default)
    {
        if (engine == Ollama)
            return await ollama.Ollama.ChatStreamAsync(model, prompt, onText, onThinking, token);
        var config = Config(engine);
        var messages = ollama.Ollama.Messages(prompt);
        var result = await OpenAICompatible.ChatStreamAsync(config, model, messages, onText, onThinking, token);
        return new ollama.Ollama.ChatResult
        {
            text = result.text,
            error = result.error,
            cancelled = result.cancelled
        };
    }

    /// <summary>One reply with <paramref name="messages"/> (reactions), without the chat history.</summary>
    public static async Task<OpenAICompatible.CompletionResult> Complete(string engine, string model,
        List<ChatMessage> messages, Dictionary<string, object> options = null, CancellationToken token = default)
    {
        if (engine == Ollama)
        {
            string reply = await ollama.Ollama.Complete(model, messages, options, token);
            return new OpenAICompatible.CompletionResult
            {
                text = reply,
                error = reply == null ? ollama.Ollama.LastError : null
            };
        }
        return await OpenAICompatible.Complete(Config(engine), model, messages, options, token);
    }
}
