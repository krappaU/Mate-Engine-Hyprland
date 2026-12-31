using UnityEngine;
using TMPro;
using System.Collections.Generic;
using System.Threading.Tasks;
using ollama;

public class SettingsHandlerDropdowns : MonoBehaviour
{
    public TMP_Dropdown graphicsDropdown;
    public TMP_Dropdown contextLengthDropdown;
    public TMP_Dropdown ollamaModelDropdown;

    [System.Serializable]
    public class ParticleThemeEntry
    {
        public string id = "Standard";
        public string display = "Standard";
    }

    [Header("Particle Theme")]
    public TMP_Dropdown particleDropdown;
    public List<ParticleThemeEntry> particleThemes = new List<ParticleThemeEntry>();

    public LLMUnity.LLM llm;

    private readonly int[] contextOptions = { 2048, 4096, 8192, 16384, 32768 };
    private readonly List<string> ollamaModelOptions = new();
    private string modelsEngine;
    private int modelsRequestId;
    private bool hasModels;

    void Start()
    {
        if (graphicsDropdown != null)
        {
            graphicsDropdown.ClearOptions();
            graphicsDropdown.AddOptions(new List<string> { "ULTRA", "VERY HIGH", "HIGH", "NORMAL", "LOW" });
            graphicsDropdown.onValueChanged.AddListener(OnGraphicsChanged);
        }

        if (contextLengthDropdown != null)
        {
            contextLengthDropdown.ClearOptions();
            var labels = new List<string>();
            foreach (int c in contextOptions) labels.Add($"{c / 1024}K");
            contextLengthDropdown.AddOptions(labels);
            contextLengthDropdown.onValueChanged.AddListener(OnContextChanged);
        }

        if (ollamaModelDropdown != null)
        {
            ollamaModelDropdown.onValueChanged.AddListener(OnOllamaModelChanged);
            AIChatSettingsRows.Install(this, ollamaModelDropdown);
            SettingsMenuTidy.Install(ollamaModelDropdown.transform);
            // (not awaited: the rest of the settings must not wait for the server)
            RefreshModelsIfEngineChanged();
        }

        if (particleDropdown != null)
        {
            BuildParticleDropdown();
            particleDropdown.onValueChanged.AddListener(OnParticleChanged);
        }

        LoadSettings();
        ApplySettings();
    }

    void BuildParticleDropdown()
    {
        if (particleDropdown == null) return;

        if (particleThemes == null) particleThemes = new List<ParticleThemeEntry>();
        if (particleThemes.Count == 0)
            particleThemes.Add(new ParticleThemeEntry { id = "Standard", display = "Standard" });

        var options = new List<string>();
        for (int i = 0; i < particleThemes.Count; i++)
        {
            var d = string.IsNullOrWhiteSpace(particleThemes[i].display) ? particleThemes[i].id : particleThemes[i].display;
            options.Add(d);
        }

        particleDropdown.ClearOptions();
        particleDropdown.AddOptions(options);

        string sel = SaveLoadHandler.Instance.data.selectedParticleTheme;
        int idx = Mathf.Max(0, particleThemes.FindIndex(e => e.id == sel));
        particleDropdown.SetValueWithoutNotify(idx);
    }

    void OnParticleChanged(int index)
    {
        if (particleThemes == null || index < 0 || index >= particleThemes.Count) return;
        SaveLoadHandler.Instance.data.selectedParticleTheme = particleThemes[index].id;
        SaveLoadHandler.ApplyAllSettingsToAllAvatars();
        SaveLoadHandler.Instance.SaveToDisk();
    }

    void OnGraphicsChanged(int index)
    {
        SaveLoadHandler.Instance.data.graphicsQualityLevel = index;
        QualitySettings.SetQualityLevel(index, true);
        SaveLoadHandler.Instance.SaveToDisk();
    }

    void OnContextChanged(int index)
    {
        if (llm != null) llm.contextSize = contextOptions[index];
        SaveLoadHandler.Instance.data.contextLength = contextOptions[index];
        SaveLoadHandler.Instance.SaveToDisk();
    }
    
    /// <summary>Lists the active remote engine's models in the dropdown (again: models may have changed since).</summary>
    public Task RefreshOllamaModels() => RefreshModels();

    /// <summary>Lists the active remote engine's models (Ollama, OpenAI or llama-swap) in the dropdown.</summary>
    public async Task RefreshModels()
    {
        if (ollamaModelDropdown == null) return;
        string engine = RemoteAI.ActiveEngine;
        bool engineChanged = modelsEngine != engine;
        modelsEngine = engine;
        int id = ++modelsRequestId;
        if (engineChanged)
        {
            // don't show the previous engine's models (or save one of them) while the list loads
            ollamaModelOptions.Clear();
            hasModels = false;
            ollamaModelDropdown.ClearOptions();
            ollamaModelDropdown.AddOptions(new List<string> { "..." });
            ollamaModelDropdown.RefreshShownValue();
            ModelsChanged?.Invoke();
        }
        var listed = await RemoteAI.ListModels(engine);
        if (this == null || id != modelsRequestId || engine != RemoteAI.ActiveEngine) return;
        ollamaModelOptions.Clear();
        if (listed.models != null) ollamaModelOptions.AddRange(listed.models);
        ollamaModelDropdown.ClearOptions();
        hasModels = ollamaModelOptions.Count > 0;
        if (!hasModels)
        {
            Debug.LogWarning($"No {RemoteAI.Name(engine)} models found.");
            ollamaModelDropdown.AddOptions(new List<string> { "N/A" });
            ollamaModelDropdown.SetValueWithoutNotify(0);
            ollamaModelDropdown.RefreshShownValue();
            ModelsChanged?.Invoke();
            return;
        }
        string saved = RemoteAI.GetModel(engine);
        // a saved model that is not listed (not installed, another server's, an alias) stays, and is shown: it is what is used
        if (!string.IsNullOrEmpty(saved) && !ollamaModelOptions.Contains(saved)) ollamaModelOptions.Insert(0, saved);
        ollamaModelDropdown.AddOptions(ollamaModelOptions);
        int index = ollamaModelOptions.IndexOf(saved);
        if (index >= 0)
            ollamaModelDropdown.SetValueWithoutNotify(index);
        else
        {
            string picked = RemoteAI.PickDefaultModel(engine, ollamaModelOptions);
            ollamaModelDropdown.SetValueWithoutNotify(Mathf.Max(0, ollamaModelOptions.IndexOf(picked)));
            RemoteAI.SetModel(engine, picked);
            if (SaveLoadHandler.Instance != null) SaveLoadHandler.Instance.SaveToDisk();
        }
        ollamaModelDropdown.RefreshShownValue();
        ModelsChanged?.Invoke();
    }

    /// <summary>Lists the models again if the chat's remote engine changed since the last time.</summary>
    public void RefreshModelsIfEngineChanged()
    {
        if (modelsEngine != RemoteAI.ActiveEngine) _ = RefreshModels();
    }

    /// <summary>Raised after <see cref="RefreshModels"/>.</summary>
    public event System.Action ModelsChanged;

    /// <summary>Shows <paramref name="model"/> (picked elsewhere, e.g. with /model in the chat) in the dropdown.</summary>
    public void ShowModel(string model)
    {
        if (ollamaModelDropdown == null || string.IsNullOrEmpty(model)) return;
        if (!ollamaModelOptions.Contains(model))
        {
            ollamaModelOptions.Insert(0, model);
            ollamaModelDropdown.ClearOptions();
            ollamaModelDropdown.AddOptions(ollamaModelOptions);
            hasModels = true;
        }
        ollamaModelDropdown.SetValueWithoutNotify(ollamaModelOptions.IndexOf(model));
        ollamaModelDropdown.RefreshShownValue();
    }

    /// <summary>The active remote engine's models listed in the dropdown (empty when it could not be reached).</summary>
    public IReadOnlyList<string> OllamaModels => ollamaModelOptions;

    void OnOllamaModelChanged(int index)
    {
        if (!hasModels || index < 0 || index >= ollamaModelOptions.Count) return;
        string engine = RemoteAI.ActiveEngine;
        RemoteAI.SetModel(engine, ollamaModelOptions[index]);
        SaveLoadHandler.Instance.SaveToDisk();
        ModelsChanged?.Invoke();
    }

    public void LoadSettings()
    {
        var data = SaveLoadHandler.Instance.data;

        graphicsDropdown?.SetValueWithoutNotify(data.graphicsQualityLevel);
        QualitySettings.SetQualityLevel(data.graphicsQualityLevel, true);

        int currentContext = data.contextLength > 0 ? data.contextLength : 4096;
        int index = System.Array.IndexOf(contextOptions, currentContext);
        if (index < 0) index = 1;
        contextLengthDropdown?.SetValueWithoutNotify(index);
        if (llm != null) llm.contextSize = contextOptions[index];

        if (particleDropdown != null) BuildParticleDropdown();
    }

    public void ApplySettings()
    {
        var data = SaveLoadHandler.Instance.data;

        data.graphicsQualityLevel = graphicsDropdown?.value ?? data.graphicsQualityLevel;
        QualitySettings.SetQualityLevel(data.graphicsQualityLevel, true);

        if (contextLengthDropdown != null)
        {
            int index = contextLengthDropdown.value;
            data.contextLength = contextOptions[index];
            if (llm != null) llm.contextSize = data.contextLength;
        }

        if (particleDropdown != null)
        {
            int idx = Mathf.Clamp(particleDropdown.value, 0, particleThemes.Count - 1);
            if (particleThemes.Count > 0) data.selectedParticleTheme = particleThemes[idx].id;
        }

        SaveLoadHandler.ApplyAllSettingsToAllAvatars();
        SaveLoadHandler.Instance.SaveToDisk();
    }

    public void ResetToDefaults()
    {
        graphicsDropdown?.SetValueWithoutNotify(1);
        QualitySettings.SetQualityLevel(1, true);
        SaveLoadHandler.Instance.data.graphicsQualityLevel = 1;

        int defaultIndex = 1;
        contextLengthDropdown?.SetValueWithoutNotify(defaultIndex);
        SaveLoadHandler.Instance.data.contextLength = contextOptions[defaultIndex];
        if (llm != null) llm.contextSize = contextOptions[defaultIndex];

        SaveLoadHandler.Instance.data.selectedParticleTheme = "Standard";
        if (particleDropdown != null) BuildParticleDropdown();

        SaveLoadHandler.ApplyAllSettingsToAllAvatars();
        SaveLoadHandler.Instance.SaveToDisk();
    }
}
