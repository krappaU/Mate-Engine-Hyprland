using System;
using System.Collections.Generic;
using UnityEngine;
using Random = UnityEngine.Random;

/// <summary>
/// "Move on her own" (Settings > On her own, and the radial menu): now and then she changes pose where she sits, walks to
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
    bool wasLeaning;
    bool leftBed; // she just got off her bed: not back onto it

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
        if (handler == null || controller == null || AvatarWindowHandler.Traveling || controller.isDragging || handler.Following || MEInput.GetMouseButton(0))
        {
            nextMoveAt = -1f;
            wasLeaning = false;
            return;
        }
        // (on her bed, or leaning on a window, she rests as long as on a seat)
        bool sitting = handler.IsSitting || handler.OnBed || handler.Leaning || handler.IsSqueezed;
        // (she leans a moment after she was put down)
        if (handler.Leaning && !wasLeaning) nextMoveAt = -1f;
        wasLeaning = handler.Leaning;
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
        // on her bed: now and then it floats somewhere else with her; mostly she gets off, and goes on a moment later
        if (handler.OnBed)
        {
            var beds = handler.FindMoveTargets(SaveLoadHandler.Instance.data.autoMoveOtherMonitors).FindAll(t => t.Bed);
            if (beds.Count > 0 && (ForceBed || Random.value < 0.2f) && Go(handler, beds))
            {
                nextMoveAt = Time.unscaledTime + Interval(true);
                return;
            }
            handler.LeaveBed();
            leftBed = true;
            Debug.Log("[AutoMove] she gets off her bed");
            nextMoveAt = Time.unscaledTime + 1.2f;
            return;
        }
        // leaning on a window: she stands up straight, and goes on a moment later
        if (handler.Leaning)
        {
            handler.StopLeaning();
            Debug.Log("[AutoMove] she stops leaning");
            nextMoveAt = Time.unscaledTime + 1.2f;
            return;
        }
        // squeezed between two windows: out of there
        if (handler.IsSqueezed)
        {
            handler.StopSqueeze();
            nextMoveAt = Time.unscaledTime + 3f;
            return;
        }
        // (what she is doing first: a turn, a jump, going over to another idle)
        if (controller.Performing || handler.Blending || handler.Stalking || handler.Pushing || handler.IsDrinking || handler.IsEating) return;
        Act(handler, sitting, !leftBed);
        leftBed = false;
        nextMoveAt = Time.unscaledTime + Interval(sitting);
    }

    static bool Act(AvatarWindowHandler handler, bool sitting, bool mayLieDown)
    {
        var data = SaveLoadHandler.Instance.data;
        var targets = handler.FindMoveTargets(data.autoMoveOtherMonitors);
        var seats = data.enableWindowSitting ? targets.FindAll(t => !t.Stands && !t.Hang && !t.Bed) : new List<AvatarWindowHandler.MoveTarget>();
        var stands = targets.FindAll(t => t.Stands && !t.Peek && t.LeanOn == IntPtr.Zero);
        var hangs = targets.FindAll(t => t.Hang);
        var peeks = targets.FindAll(t => t.Peek);
        var leans = targets.FindAll(t => t.LeanOn != IntPtr.Zero);
        var beds = mayLieDown ? targets.FindAll(t => t.Bed) : new List<AvatarWindowHandler.MoveTarget>();
        // along what she sits or stands on: she walks there (seats on it only if she may sit)
        var along = targets.FindAll(t => t.Along && !t.Peek && t.LeanOn == IntPtr.Zero && (t.Stands || data.enableWindowSitting));
        var elsewhere = seats.FindAll(t => !t.Along);
        float roll = Random.value;
        // hanging: she lets go, onto a seat mostly, or down to the bottom of the monitor
        if (handler.IsHanging)
        {
            // (now and then the other way of hanging first)
            if (Random.value < 0.25f && handler.SwitchHangPose())
            {
                Debug.Log("[AutoMove] she hangs another way");
                return true;
            }
            if (seats.Count > 0 && (roll < 0.7f || stands.Count == 0)) return Go(handler, seats);
            if (stands.Count > 0) return Go(handler, stands);
            return false;
        }
        // sometimes something special. Hanging and her bed have an animation or two each: they are rarer than sitting somewhere,
        // which has many, and what is left out (no bar, turned off) goes to sitting, not to the others.
        // Her bed (MATEENGINE_BED=1: always)
        float special = Random.value;
        if (beds.Count > 0 && (ForceBed || special < 0.07f))
        {
            return Go(handler, beds);
        }
        // hanging under a bar (MATEENGINE_HANG=1: whenever there is one)
        if (hangs.Count > 0 && (ForceHang || special >= 0.07f && special < 0.17f))
        {
            return Go(handler, hangs);
        }
        // to a side edge of the screen, to peek out from behind it (MATEENGINE_PEEK=1: whenever she can)
        if (peeks.Count > 0 && (ForcePeek || special >= 0.17f && special < 0.27f))
        {
            return Go(handler, peeks);
        }
        // to a window's side, to lean on it (MATEENGINE_LEAN=1: whenever there is one). More often than the others: with
        // tiled windows it is what there always is to go to
        if (leans.Count > 0 && (ForceLean || special >= 0.27f && special < 0.52f))
        {
            return Go(handler, leans);
        }
        if (sitting)
        {
            // a new pose, a walk along her seat, another seat; now and then she gets up
            if (roll < 0.35f || seats.Count + stands.Count == 0)
            {
                if (handler.SwitchSitPose(random: true))
                {
                    Debug.Log("[AutoMove] she changes her pose");
                    return true;
                }
                return false;
            }
            if (roll < 0.65f && along.Count > 0) return Go(handler, along);
            if (roll < 0.9f && elsewhere.Count > 0) return Go(handler, elsewhere);
            if (stands.Count > 0) return Go(handler, stands);
            return Go(handler, seats);
        }
        // standing (or left somewhere): mostly she goes to sit somewhere; on the bottom of a monitor or a window's top
        // edge, half the time she walks along it (to stand somewhere else, or to sit on it or its screen edge)
        if (handler.StandsOnSomething && along.Count > 0 && roll < 0.5f) return Go(handler, along);
        if (elsewhere.Count > 0 && (roll < 0.85f || stands.Count == 0)) return Go(handler, elsewhere);
        if (stands.Count > 0) return Go(handler, stands);
        return false;
    }

    /// <summary>To one of <paramref name="options"/>, nearer ones likelier.</summary>
    static bool Go(AvatarWindowHandler handler, List<AvatarWindowHandler.MoveTarget> options)
    {
        if (options.Count == 0) return false;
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
        if (!handler.StartTrip(target)) return false;
        Debug.Log($"[AutoMove] she {(target.Along ? "walks" : "goes")} to {target.Name}");
        return true;
    }

    static readonly bool ForceHang = Environment.GetEnvironmentVariable("MATEENGINE_HANG") == "1";
    static readonly bool ForceBed = Environment.GetEnvironmentVariable("MATEENGINE_BED") == "1";
    static readonly bool ForceLean = Environment.GetEnvironmentVariable("MATEENGINE_LEAN") == "1";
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
