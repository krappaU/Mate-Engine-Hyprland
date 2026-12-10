using System;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// "Move on her own" (Window Feature, and the radial menu): while she sits on a window, a bar or the screen's edge,
/// she changes pose now and then. Not while something else is going on (a menu or the chat open, talking, dancing,
/// sleeping, being dragged).
/// </summary>
public class AvatarAutoMove : MonoBehaviour
{
    // MATEENGINE_AUTOMOVE_FAST=1: every ~10 s instead of every few minutes (for trying it out)
    static readonly bool Fast = Environment.GetEnvironmentVariable("MATEENGINE_AUTOMOVE_FAST") == "1";
    static readonly string[] BusyBools = { "isTalking", "isDancing", "isCustomDancing", "IsSleeping", "isBigScreen", "isEating", "isDrinking" };

    float nextCheck;
    float nextMoveAt = -1f;

    public static bool Enabled => SaveLoadHandler.Instance != null && SaveLoadHandler.Instance.data.enableAutoMove;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Install()
    {
        var go = new GameObject("AvatarAutoMove");
        DontDestroyOnLoad(go);
        go.AddComponent<AvatarAutoMove>();
    }

    static float Interval() => Fast ? Random.Range(8f, 12f) : Random.Range(120f, 300f);

    void Update()
    {
        if (Time.unscaledTime < nextCheck) return;
        nextCheck = Time.unscaledTime + 1f;

        var handler = Enabled ? AvatarWindowHandler.Active : null;
        // (the time counts from when she sat down)
        if (handler == null || !handler.IsSitting)
        {
            nextMoveAt = -1f;
            return;
        }
        if (nextMoveAt < 0f) nextMoveAt = Time.unscaledTime + Interval();
        if (Time.unscaledTime < nextMoveAt) return;
        // busy: a little later
        if (MenuActions.IsAnyMenuOpen() || Busy(handler.GetComponent<Animator>()))
        {
            nextMoveAt = Time.unscaledTime + 10f;
            return;
        }
        if (handler.SwitchSitPose(random: true)) Debug.Log("[AutoMove] she changes her pose");
        nextMoveAt = Time.unscaledTime + Interval();
    }

    static bool Busy(Animator animator)
    {
        if (animator == null) return true;
        foreach (var p in animator.parameters)
            if (p.type == AnimatorControllerParameterType.Bool && Array.IndexOf(BusyBools, p.name) >= 0 && animator.GetBool(p.nameHash))
                return true;
        return false;
    }
}
