using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using APIs.Wayland;
using PulseAudio;
using UnityEngine;
using Random = UnityEngine.Random;

public class AvatarAnimatorController : MonoBehaviour
{
    [Header("State Values")]
    public Animator animator;
    public float SOUND_THRESHOLD = 0.02f;
    public List<string> allowedApps = new();
    public int totalIdleAnimations = 10;
    public float IDLE_SWITCH_TIME = 12f, IDLE_TRANSITION_TIME = 3f;
    public int DANCE_CLIP_COUNT = 5;

    [Header("Dancing")]
    public bool enableDancing = true;
    public bool enableDanceSwitch = true;
    public float DANCE_SWITCH_TIME = 15f;
    public float DANCE_TRANSITION_TIME = 2f;       

    public bool BlockDraggingOverride;

    private static readonly int danceIndexParam = Animator.StringToHash("DanceIndex");
    private static readonly int isIdleParam = Animator.StringToHash("isIdle");
    private static readonly int isDraggingParam = Animator.StringToHash("isDragging");
    private static readonly int isDancingParam = Animator.StringToHash("isDancing");
    private static readonly int idleIndexParam = Animator.StringToHash("IdleIndex");
    
    private Coroutine soundCheckCoroutine, danceTransitionCoroutine;
    private float lastSoundCheckTime, idleTimer, danceTimer;
    private int idleState, danceState;
    private float dragLockTimer;
    private bool mouseHeld;
    public bool isDragging, isDancing, isIdle;

    [Header("Character Mode")]
    public bool enableHusbandoMode;
    private static readonly int isMaleParam = Animator.StringToHash("isMale");
    private static readonly int isFemaleParam = Animator.StringToHash("isFemale");


    void OnEnable()
    {
        animator ??= GetComponent<Animator>();
        Application.runInBackground = true;

        animator.SetFloat(isFemaleParam, enableHusbandoMode ? 0f : 1f);
        animator.SetFloat(isMaleParam, enableHusbandoMode ? 1f : 0f);

        soundCheckCoroutine = StartCoroutine(CheckSoundContinuously());
    }

    void Start()
    {
        isMutter = false;//WindowManager.Instance.CompositorName.ToLower().Contains("mutter") || WindowManager.Instance.CompositorName.ToLower().Contains("gnome");
        borderHidden = SaveLoadHandler.Instance.data.windowType != WindowType.ShowBorder;
    }

    void OnDisable() => CleanupAudioResources();
    void OnDestroy() => CleanupAudioResources();
    void OnApplicationQuit() => CleanupAudioResources();

    IEnumerator CheckSoundContinuously()
    {
        var wait = new WaitForSeconds(2f);
        while (true) { CheckForSound(); yield return wait; }
    }

    void CheckForSound()
    {
        if (MenuActions.IsMovementBlocked() || !enableDancing)
        {
            if (isDancing) SetDancing(false);
            return;
        }
        if (!isDragging)
        {
            StartCoroutine(IsValidAppPlayingCoroutine(valid =>
                {
                    if (valid && !isDancing) StartDancing();
                    else if (!valid && isDancing) SetDancing(false);
                }
            ));
        }
    }

    void StartDancing()
    {
        isDancing = true;
        danceTimer = 0f;
        // (one of the dances that are on for this model: Settings > Animations)
        var on = AnimationPrefs.OnIndices(Dances, DanceCount);
        danceState = on[Random.Range(0, on.Count)];
        animator.SetBool(isDancingParam, true);
        animator.SetFloat(danceIndexParam, danceState);
    }
    List<AnimationPrefs.Entry> Dances => AnimationPrefs.Dances(enableHusbandoMode);
    int DanceCount => AnimationPrefs.Count(Dances, Dances.Count > 0 ? 1 : DANCE_CLIP_COUNT);

    void SetDancing(bool value)
    {
        isDancing = value;
        animator.SetBool(isDancingParam, value);
        if (!value && danceTransitionCoroutine != null)
        {
            StopCoroutine(danceTransitionCoroutine);
            danceTransitionCoroutine = null;
        }
    }

    private IEnumerator IsValidAppPlayingCoroutine(Action<bool> onComplete)
    {
        bool result = false;
        List<AudioProgram> audioPrograms = new List<AudioProgram>();
        bool isComplete = false;
        while (!PulseAudioManager.Instance.allSet || PulseAudioManager.Instance.callbackRunning)
        {
            yield return null;
        }
        PulseAudioManager.Instance.GetPlayingAudioPrograms(programs =>
        {
            audioPrograms = programs;
            isComplete = true;
            for (var i = 0; i < programs.Count; i++)
            {
                foreach (var t in allowedApps.Where(t => audioPrograms[i].Name.StartsWith(t, StringComparison.OrdinalIgnoreCase) | audioPrograms[i].ProcessName.StartsWith(t, StringComparison.OrdinalIgnoreCase)))
                {
                    PulseAudioManager.Instance.StartMonitoringStream(audioPrograms[i].NodeId);
                }
            }
        });
        while (!isComplete)
        {
            yield return null;
        }
        if (audioPrograms.Count > 0)
        {
            for (int i = 0; i < audioPrograms.Count; i++)
            {
                for (int j = 0; j < allowedApps.Count; j++)
                {
                    if (audioPrograms[i].Name.StartsWith(allowedApps[j], StringComparison.OrdinalIgnoreCase) | audioPrograms[i].ProcessName.StartsWith(allowedApps[j], StringComparison.OrdinalIgnoreCase))
                    {
                        var peak = PulseAudioManager.Instance.ProgramPeaks[audioPrograms[i].NodeId];
                        if (peak > SOUND_THRESHOLD)
                        {
                            result = true;
                            break;
                        }
                    }
                }
                if (result) break;
            }
        }
        onComplete?.Invoke(result);
    }

    void Update()
    {
        animator.SetFloat(isFemaleParam, enableHusbandoMode ? 0f : 1f);
        animator.SetFloat(isMaleParam, enableHusbandoMode ? 1f : 0f);

        if (BlockDraggingOverride || MenuActions.IsMovementBlocked() || TutorialMenu.IsActive)
        {
            if (isDragging) SetDragging(false);
            if (isDancing) SetDancing(false);
            return;
        }
        if (MEInput.GetMouseButtonDown(0))
        {
            SetDragging(true);
            mouseHeld = true;
            dragLockTimer = 0.30f;
            SetDancing(false);
        }
        if (MEInput.GetMouseButtonUp(0)) mouseHeld = false;
        if (dragLockTimer > 0f)
        {
            dragLockTimer -= Time.deltaTime;
            animator.SetBool(isDraggingParam, true);
        }
        else if (!mouseHeld && isDragging) SetDragging(false);

        UpdateIdleSwitch();
        UpdateIdleStatus();

        if (isDancing && enableDanceSwitch)
        {
            danceTimer += Time.deltaTime;
            if (danceTimer > DANCE_SWITCH_TIME)
            {
                danceTimer = 0f;
                int nextDance = AnimationPrefs.Next(Dances, danceState, DanceCount);
                if (danceTransitionCoroutine != null) StopCoroutine(danceTransitionCoroutine);
                danceTransitionCoroutine = null;
                if (nextDance == danceState + 1) danceTransitionCoroutine = StartCoroutine(SmoothDanceTransition(nextDance));
                // (not the next one in the blend tree: straight there, not through all the others)
                else if (nextDance != danceState)
                {
                    BlendFromPose(Mathf.Min(DANCE_TRANSITION_TIME, 0.8f));
                    animator.SetFloat(danceIndexParam, nextDance);
                }
                danceState = nextDance;
            }
        }

        if (isMutter && !borderHidden && SaveLoadHandler.Instance.data.windowType != WindowType.ShowBorder)
        {
            if (borderHideCounter < borderShowDuration)
            {
                borderHideCounter += Time.deltaTime;
                return;
            }

            borderHidden = true;
            WindowManager.Instance.SetWindowBorderless(true);
        }
    }
    void SetDragging(bool value)
    {
        if (isMutter && SaveLoadHandler.Instance.data.windowType != WindowType.ShowBorder)
        {
            switch (isDragging)
            {
                case false when value:
                    WindowManager.Instance.SetWindowBorderless(false);
                    break;
                case true:
                    borderHideCounter = 0f;
                    break;
            }

            if (!value) borderHidden = false;
        }
        
        isDragging = value;
        animator.SetBool(isDraggingParam, value);
    }

    private bool isMutter;

    private float borderShowDuration = 3f;

    private float borderHideCounter;

    private bool borderHidden;

    /// <summary>
    /// Plays idle <paramref name="index"/> now (Settings > Animations' preview); the cycle goes on from it. False when
    /// she isn't standing idle (sitting, held, dancing, walking).
    /// </summary>
    public bool PreviewIdle(int index)
    {
        if (animator == null || isDragging || isDancing || animator.IsInTransition(0) ||
            !animator.GetCurrentAnimatorStateInfo(0).IsName("Idle")) return false;
        PlayIdle(index);
        return true;
    }

    // the idles still to come, in a random order: each clip that is on once, then again
    private readonly List<int> idleBag = new();
    private bool idleBagMale;
    private AvatarWindowHandler windowHandler;
    private static readonly int idleStateHash = Animator.StringToHash("Base Layer.Idle");

    // MATEENGINE_IDLE=<part of a clip name>: only the idles with it in their name, in order (for trying them out)
    private static readonly string onlyIdles = Environment.GetEnvironmentVariable("MATEENGINE_IDLE");

    private int NextIdle()
    {
        var idles = AnimationPrefs.Idles(enableHusbandoMode);
        if (!string.IsNullOrEmpty(onlyIdles))
        {
            var these = idles.Where(e => e.clip.Contains(onlyIdles)).Select(e => e.index).OrderBy(i => i).ToList();
            if (these.Count > 0) return these.Any(i => i > idleState) ? these.First(i => i > idleState) : these[0];
        }
        var on = AnimationPrefs.OnIndices(idles, AnimationPrefs.Count(idles, totalIdleAnimations));
        if (idleBagMale != enableHusbandoMode) idleBag.Clear();
        idleBagMale = enableHusbandoMode;
        // (turned off since)
        idleBag.RemoveAll(i => !on.Contains(i));
        // (the blend tree has some clips more than once)
        string now = AnimationPrefs.ClipAt(idles, idleState);
        if (idleBag.Count == 0)
            idleBag.AddRange(on.Where(i => AnimationPrefs.ClipAt(idles, i) is var clip && (clip == null ? i != idleState : clip != now))
                .GroupBy(i => AnimationPrefs.ClipAt(idles, i) ?? i.ToString()).Select(g => g.First()).OrderBy(_ => Random.value));
        // (only this one is on)
        if (idleBag.Count == 0) return on.Contains(idleState) ? idleState : on[0];
        int next = idleBag[idleBag.Count - 1];
        idleBag.RemoveAt(idleBag.Count - 1);
        return next;
    }

    /// <summary>She is in the middle of an idle that shouldn't be cut off (a turn, a jump, a small performance).</summary>
    public bool Performing
    {
        get
        {
            if (animator == null) return false;
            var state = animator.GetCurrentAnimatorStateInfo(0);
            if (state.fullPathHash != idleStateHash) return false;
            if (!AnimationPrefs.Performance(AnimationPrefs.ClipAt(AnimationPrefs.Idles(enableHusbandoMode), idleState), out float from, out float to)) return false;
            float at = Mathf.Repeat(state.normalizedTime, 1f);
            return at > from && at < to;
        }
    }

    void UpdateIdleSwitch()
    {
        bool blending = animator.IsInTransition(0);
        if (animator.GetCurrentAnimatorStateInfo(0).fullPathHash != idleStateHash)
        {
            // doing something else: another idle when she comes back to it
            if (!blending && idleTimer > 0f)
            {
                idleState = NextIdle();
                animator.SetFloat(idleIndexParam, idleState);
                idleTimer = 0f;
            }
            return;
        }
        idleTimer += Time.deltaTime;
        if (idleTimer <= IDLE_SWITCH_TIME || blending || Performing) return;
        if (windowHandler == null) windowHandler = GetComponent<AvatarWindowHandler>();
        if (windowHandler != null && windowHandler.Occupied) return;
        int next = NextIdle();
        var idles = AnimationPrefs.Idles(enableHusbandoMode);
        if (next != idleState && (AnimationPrefs.ClipAt(idles, next) is not { } clip || clip != AnimationPrefs.ClipAt(idles, idleState))) PlayIdle(next);
        idleTimer = 0f;
    }

    /// <summary>Idle <paramref name="index"/> from its start, from the pose she has now.</summary>
    void PlayIdle(int index)
    {
        BlendFromPose(Mathf.Clamp(IDLE_TRANSITION_TIME, 0.2f, 2f));
        idleState = index;
        idleTimer = 0f;
        animator.SetFloat(idleIndexParam, index);
        animator.Play(idleStateHash, 0, 0f);
        if (WaylandLayerHost.DebugLog)
            WaylandLayerHost.Log($"idle {index}: {AnimationPrefs.ClipAt(AnimationPrefs.Idles(enableHusbandoMode), index)}");
    }

    void BlendFromPose(float seconds)
    {
        if (windowHandler == null) windowHandler = GetComponent<AvatarWindowHandler>();
        if (windowHandler != null) windowHandler.BlendFromPose(seconds);
    }

    void UpdateIdleStatus()
    {
        bool inIdle = animator.GetCurrentAnimatorStateInfo(0).IsName("Idle");
        if (isIdle != inIdle)
        {
            isIdle = inIdle;
            animator.SetBool(isIdleParam, isIdle);
        }
    }

    IEnumerator SmoothDanceTransition(int newDance)
    {
        float elapsed = 0f, start = animator.GetFloat(danceIndexParam);
        while (elapsed < DANCE_TRANSITION_TIME)
        {
            elapsed += Time.deltaTime;
            animator.SetFloat(danceIndexParam, Mathf.Lerp(start, newDance, elapsed / DANCE_TRANSITION_TIME));
            yield return null;
        }
        animator.SetFloat(danceIndexParam, newDance);
    }

    public bool IsInIdleState() => isIdle;

    void CleanupAudioResources()
    {
        if (soundCheckCoroutine != null) { StopCoroutine(soundCheckCoroutine); soundCheckCoroutine = null; }
        if (danceTransitionCoroutine != null) { StopCoroutine(danceTransitionCoroutine); danceTransitionCoroutine = null; }
    }
}
