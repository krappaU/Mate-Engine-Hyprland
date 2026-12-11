using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// The AI system prompt field: shows and edits the current model's prompt (<see cref="AIPrompt"/>), and gives it to
/// the LLMUnity chat character; another model's prompt shows when the model changes.
/// </summary>
[DefaultExecutionOrder(-1000)]
public class AISystemPromptBinder : MonoBehaviour
{
    [Header("References")]
    public InputField input;
    public LLMUnity.LLMCharacter target;

    [Header("Behavior")]
    public bool liveSave = true;

    string _shownFor;

    void Reset()
    {
        if (!input) input = GetComponent<InputField>();
        if (!target) target = FindObjectOfType<LLMUnity.LLMCharacter>();
    }

    void Awake()
    {
        if (!input) input = GetComponent<InputField>();
        AIPrompt.EnsureShared(target ? target.prompt : "");
        Show();
        input.onValueChanged.AddListener(OnValueChanged);
        input.onEndEdit.AddListener(OnEndEdit);
    }

    void OnEnable() => Show();

    void Update()
    {
        if (_shownFor != AnimationPrefs.ModelKey) Show();
    }

    /// <summary>The current model's prompt in the field (without saving it as the model's own) and in the chat.</summary>
    void Show()
    {
        if (!input) return;
        _shownFor = AnimationPrefs.ModelKey;
        input.SetTextWithoutNotify(AIPrompt.Current ?? (target ? target.prompt : ""));
        AIPrompt.ApplyTo(target);
    }

    void OnDestroy()
    {
        if (input != null)
        {
            input.onValueChanged.RemoveListener(OnValueChanged);
            input.onEndEdit.RemoveListener(OnEndEdit);
        }
    }

    void OnValueChanged(string s)
    {
        AIPrompt.Set(s, false);
        if (liveSave) AIPrompt.ApplyTo(target);
    }

    void OnEndEdit(string s)
    {
        AIPrompt.Set(s, true);
        AIPrompt.ApplyTo(target);
    }
}
