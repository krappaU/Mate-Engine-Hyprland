using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Animations that aren't in the repository, because their author doesn't allow publishing them (the Steam version's):
/// whoever owns them can put them in Assets/Private/Resources/PrivateClips, which git ignores, and build with them. The
/// controller's states for them play empty clips named SLOT_* (<c>AddMoveStates</c>); PET_* of the same name takes their
/// place here. What needs a clip that isn't there stays off.
/// </summary>
public static class PrivateClips
{
    public const string Slot = "SLOT_";
    static Dictionary<string, AnimationClip> _clips;
    static readonly Dictionary<RuntimeAnimatorController, AnimatorOverrideController> _filled =
        new Dictionary<RuntimeAnimatorController, AnimatorOverrideController>();

    static Dictionary<string, AnimationClip> Clips
    {
        get
        {
            if (_clips != null) return _clips;
            _clips = new Dictionary<string, AnimationClip>();
            // MATEENGINE_PRIVATE_CLIPS=0: as in a build without them (for testing)
            if (System.Environment.GetEnvironmentVariable("MATEENGINE_PRIVATE_CLIPS") == "0") return _clips;
            foreach (var clip in Resources.LoadAll<AnimationClip>("PrivateClips")) _clips[clip.name] = clip;
            return _clips;
        }
    }

    /// <summary>This build has the clip for the slot <paramref name="name"/> (without SLOT_).</summary>
    public static bool Has(string name) => Clips.ContainsKey("PET_" + name);

    /// <summary>Puts the clips there are into the slots of her controller. (This resets the animator: before anything plays.)</summary>
    public static void FillSlots(Animator animator)
    {
        var controller = animator != null ? animator.runtimeAnimatorController : null;
        if (controller == null || controller is AnimatorOverrideController || Clips.Count == 0) return;
        if (!_filled.TryGetValue(controller, out var filled) || filled == null)
        {
            filled = new AnimatorOverrideController(controller);
            var overrides = new List<KeyValuePair<AnimationClip, AnimationClip>>();
            filled.GetOverrides(overrides);
            for (int i = 0; i < overrides.Count; i++)
            {
                var slot = overrides[i].Key;
                if (slot != null && slot.name.StartsWith(Slot) && Clips.TryGetValue("PET_" + slot.name.Substring(Slot.Length), out var clip))
                    overrides[i] = new KeyValuePair<AnimationClip, AnimationClip>(slot, clip);
            }
            filled.ApplyOverrides(overrides);
            _filled[controller] = filled;
        }
        animator.runtimeAnimatorController = filled;
    }

    /// <summary>A new override of <paramref name="controller"/> that keeps the clips it has, should it be one itself.</summary>
    public static AnimatorOverrideController Override(RuntimeAnimatorController controller)
    {
        if (controller is not AnimatorOverrideController had) return new AnimatorOverrideController(controller);
        var made = new AnimatorOverrideController(had.runtimeAnimatorController);
        var overrides = new List<KeyValuePair<AnimationClip, AnimationClip>>();
        had.GetOverrides(overrides);
        made.ApplyOverrides(overrides);
        return made;
    }
}
