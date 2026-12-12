using System;
using System.Collections.Generic;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// "Move on her own" (Window Feature, and the radial menu): now and then she changes pose where she sits, walks to
/// another spot of what she sits or stands on (the window, bar or screen edge; the bottom of the screen) and sits down
/// there, floats over to another window's top edge, a bar or the screen's bottom edge, or gets up and stands on the
/// bottom of the screen; standing, she goes to sit somewhere after a while. On her monitor, or on all of them with "Move to other
/// monitors" (only what they show). Not while something else is going on (a menu or the chat open, talking, dancing,
/// sleeping, being dragged), and the time counts again from when she was put down or arrived.
/// </summary>
public class AvatarAutoMove : MonoBehaviour
{
    // MATEENGINE_AUTOMOVE_FAST=1: every ~10 s instead of every few minutes (for trying it out)
    static readonly bool Fast = Environment.GetEnvironmentVariable("MATEENGINE_AUTOMOVE_FAST") == "1";
    static readonly string[] BusyBools =
        { "isTalking", "isDancing", "isCustomDancing", "IsSleeping", "isBigScreen", "isEating", "isDrinking", "HideLeft", "HideRight" };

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

    static float Interval(bool sitting)
    {
        if (Fast) return Random.Range(8f, 12f);
        var data = SaveLoadHandler.Instance.data;
        float minutes = Mathf.Max(0.5f, sitting ? data.autoMoveSittingMinutes : data.autoMoveStandingMinutes);
        return minutes * 60f * Random.Range(0.6f, 1.4f);
    }

    void Update()
    {
        if (Time.unscaledTime < nextCheck) return;
        nextCheck = Time.unscaledTime + 0.5f;

        var handler = Enabled ? AvatarWindowHandler.Active : null;
        var controller = handler != null ? handler.GetComponent<AvatarAnimatorController>() : null;
        // off, on her way, or in the user's hands: the time counts from when she is put down or arrives
        if (handler == null || controller == null || AvatarWindowHandler.Traveling || controller.isDragging || MEInput.GetMouseButton(0))
        {
            nextMoveAt = -1f;
            return;
        }
        bool sitting = handler.IsSitting;
        if (nextMoveAt < 0f) nextMoveAt = Time.unscaledTime + Interval(sitting);
        if (Time.unscaledTime < nextMoveAt) return;
        // peeking from a side edge by herself: she comes out first, and goes on a moment later
        if (handler.Hide is { ComingOut: true })
        {
            nextMoveAt = Time.unscaledTime + 0.5f;
            return;
        }
        if (handler.Hide is { PeekingByHerself: true } hide && !MenuActions.IsAnyMenuOpen())
        {
            hide.StopPeeking();
            Debug.Log("[AutoMove] she comes out from the side");
            nextMoveAt = Time.unscaledTime + 1.2f;
            return;
        }
        // busy: a little later
        if (MenuActions.IsAnyMenuOpen() || Busy(handler.GetComponent<Animator>()))
        {
            nextMoveAt = Time.unscaledTime + 10f;
            return;
        }
        Act(handler, sitting);
        nextMoveAt = Time.unscaledTime + Interval(sitting);
    }

    static void Act(AvatarWindowHandler handler, bool sitting)
    {
        var data = SaveLoadHandler.Instance.data;
        var targets = handler.FindMoveTargets(data.autoMoveOtherMonitors);
        var seats = data.enableWindowSitting ? targets.FindAll(t => !t.Stands && !t.Hang) : new List<AvatarWindowHandler.MoveTarget>();
        var stands = targets.FindAll(t => t.Stands && !t.Peek);
        var hangs = targets.FindAll(t => t.Hang);
        var peeks = targets.FindAll(t => t.Peek);
        // along what she sits or stands on: she walks there (seats on it only if she may sit)
        var along = targets.FindAll(t => t.Along && !t.Peek && (t.Stands || data.enableWindowSitting));
        var elsewhere = seats.FindAll(t => !t.Along);
        float roll = Random.value;
        // hanging: she lets go, onto a seat mostly, or down to the bottom of the monitor
        if (handler.IsHanging)
        {
            if (seats.Count > 0 && (roll < 0.7f || stands.Count == 0)) Go(handler, seats);
            else if (stands.Count > 0) Go(handler, stands);
            return;
        }
        // now and then she goes to hang under a bar (MATEENGINE_HANG=1: whenever there is one)
        if (hangs.Count > 0 && (ForceHang || Random.value < 0.15f))
        {
            Go(handler, hangs);
            return;
        }
        // or to a side edge of the screen, to peek out from behind it (MATEENGINE_PEEK=1: whenever she can)
        if (peeks.Count > 0 && (ForcePeek || Random.value < 0.12f))
        {
            Go(handler, peeks);
            return;
        }
        if (sitting)
        {
            // a new pose, a walk along her seat, another seat; now and then she gets up
            if (roll < 0.35f || seats.Count + stands.Count == 0)
            {
                if (handler.SwitchSitPose(random: true)) Debug.Log("[AutoMove] she changes her pose");
                return;
            }
            if (roll < 0.65f && along.Count > 0) Go(handler, along);
            else if (roll < 0.9f && elsewhere.Count > 0) Go(handler, elsewhere);
            else if (stands.Count > 0) Go(handler, stands);
            else Go(handler, seats);
            return;
        }
        // standing (or left somewhere): mostly she goes to sit somewhere; on the bottom of a monitor or a window's top
        // edge, half the time she walks along it (to stand somewhere else, or to sit on it or its screen edge)
        if (handler.StandsOnSomething && along.Count > 0 && roll < 0.5f) Go(handler, along);
        else if (elsewhere.Count > 0 && (roll < 0.85f || stands.Count == 0)) Go(handler, elsewhere);
        else if (stands.Count > 0) Go(handler, stands);
    }

    /// <summary>To one of <paramref name="options"/>, nearer ones likelier.</summary>
    static void Go(AvatarWindowHandler handler, List<AvatarWindowHandler.MoveTarget> options)
    {
        var wm = WindowManager.Instance;
        Vector2 here = wm.GetWindowRect(wm.UnityWindow, out RectInt w) ? w.center : Vector2.zero;
        float total = 0f;
        var weights = new float[options.Count];
        for (int i = 0; i < options.Count; i++)
        {
            weights[i] = 1f / (1f + Vector2.Distance(here, options[i].Spot) / 800f);
            total += weights[i];
        }
        float pick = Random.value * total;
        int chosen = options.Count - 1;
        for (int i = 0; i < options.Count; i++)
        {
            pick -= weights[i];
            if (pick <= 0f) { chosen = i; break; }
        }
        var target = options[chosen];
        if (handler.StartTrip(target)) Debug.Log($"[AutoMove] she {(target.Along ? "walks" : "goes")} to {target.Name}");
    }

    static readonly bool ForceHang = Environment.GetEnvironmentVariable("MATEENGINE_HANG") == "1";
    static readonly bool ForcePeek = Environment.GetEnvironmentVariable("MATEENGINE_PEEK") == "1";

    static bool Busy(Animator animator)
    {
        if (animator == null) return true;
        foreach (var p in animator.parameters)
            if (p.type == AnimatorControllerParameterType.Bool && Array.IndexOf(BusyBools, p.name) >= 0 && animator.GetBool(p.nameHash))
                return true;
        return false;
    }
}
