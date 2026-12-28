using APIs.Wayland;
using UnityEngine;

/// <summary>
/// What she has with her in some sit poses (<see cref="SitProps"/>): the keyboard she types on, and her drink. The
/// drinking pose is none she takes by herself: a drink brought to her mouth while she sits (<see cref="TakeDrink"/>, from
/// AvatarFoodController) ends up in her hand; she drinks for a while, and goes back to the pose she had.
/// </summary>
public partial class AvatarWindowHandler
{
    public const string TypingClip = "PET_SIT_04", DrinkingClip = "PET_SIT_SMOOTHIE_01";
    const float PropSeconds = 0.25f;
    // how often she lifts the cup
    const int DrinkRounds = 2;

    GameObject _keyboard, _cup;
    float _keyboardScale, _cupScale, _keyboardHeight = float.NaN;
    AvatarFoodController _drinkFrom;
    FoodEntry _drink;
    int _drinkBack = -1, _sips;
    float _drinkStart = -1f;

    /// <summary>She has a drink in her hand.</summary>
    public bool IsDrinking => _drinkStart >= 0f;

    /// <summary>The sit poses she may take by herself: those on for this model, without the drinking one.</summary>
    static System.Collections.Generic.List<int> SitPosesOn(int total)
    {
        var poses = AnimationPrefs.Animations.sitPoses;
        bool Drinks(int i) => poses.Exists(e => e.index == i && e.clip == DrinkingClip);
        var on = AnimationPrefs.OnIndices(poses, total).FindAll(i => !Drinks(i));
        if (on.Count > 0) return on;
        for (int i = 0; i < Mathf.Max(1, total); i++)
            if (!Drinks(i)) on.Add(i);
        return on;
    }

    /// <summary>She takes the drink held to her mouth. False when she doesn't sit, or is busy: it stays where it is.</summary>
    public bool TakeDrink(AvatarFoodController from, FoodEntry drink)
    {
        if (!IsSitting || IsDrinking || _poseSwitch != null || animator.IsInTransition(0) || !AnimationPrefs.IsOn(DrinkingClip)) return false;
        int back = Mathf.RoundToInt(animator.GetFloat(windowSitIndexParam));
        _drinkFrom = from;
        _drink = drink;
        if (!PreviewSitPose(DrinkingClip)) return false;
        // (called after this frame's animation: the pose only plays in the next one)
        if (_poseSwitch != null) _poseSwitch.StepFrame = Time.frameCount + 1;
        _drinkBack = back;
        SitDebug("takes the drink", false);
        return true;
    }

    /// <summary>After the animation: the props of the pose she is in go where her hands are; the others go away.</summary>
    void UpdateProps()
    {
        string clip = animator.GetBool("isWindowSit") ? CurrentSitClip() : null;
        bool held = controller.isDragging;
        bool types = clip == TypingClip, drinks = clip == DrinkingClip;

        if (types && !held && _keyboard == null)
        {
            _keyboard = SitProps.MakeKeyboard();
            _keyboard.layer = gameObject.layer;
            _keyboardHeight = float.NaN;
            WaylandLayerHost.RequestFullReadback();
        }
        // (its height only from her typing: not while she still goes over to the pose)
        if (types && (Blending || animator.IsInTransition(0))) _keyboardHeight = float.NaN;
        Show(ref _keyboard, ref _keyboardScale, types && !held);
        if (_keyboard != null) SitProps.PlaceKeyboard(animator, _keyboard.transform, ref _keyboardHeight, _keyboardScale);

        if (drinks && !held && !IsDrinking)
        {
            _drinkStart = Time.unscaledTime;
            _sips = 0;
            // (shown from the Animations page: any drink)
            if (_drinkFrom == null) _drinkFrom = FindFirstObjectByType<AvatarFoodController>(FindObjectsInactive.Include);
            if (_drink == null && _drinkFrom != null) _drink = _drinkFrom.AnyDrink();
        }
        // (put away while the mouse holds her, a click too; the drink goes on after it)
        if (drinks && !held && _cup == null && _drink != null)
        {
            _cup = SitProps.MakeCup(_drink.obj);
            _cupScale = 0f;
            if (_cup != null)
                foreach (var t in _cup.GetComponentsInChildren<Transform>()) t.gameObject.layer = gameObject.layer;
            WaylandLayerHost.RequestFullReadback();
        }
        if (IsDrinking) UpdateDrinking(drinks);
        Show(ref _cup, ref _cupScale, drinks && !held);
        if (_cup != null)
        {
            // (about where her mouth is)
            var head = animator.GetBoneTransform(HumanBodyBones.Head);
            var mouth = (head != null ? head : animator.transform).position + (animator.transform.forward * 0.09f + animator.transform.up * 0.05f) * SitProps.Size(animator);
            SitProps.PlaceCup(animator, _cup.transform, mouth, _cupScale);
        }
    }

    void UpdateDrinking(bool drinks)
    {
        if (drinks)
        {
            var clips = animator.GetCurrentAnimatorClipInfo(0);
            float length = clips.Length > 0 && clips[0].clip != null ? clips[0].clip.length : 6f;
            float rounds = (Time.unscaledTime - _drinkStart) / Mathf.Max(1f, length);
            // (the cup is at her mouth in the middle of the clip)
            float at = animator.GetCurrentAnimatorStateInfo(0).normalizedTime % 1f;
            if (at > 0.4f && at < 0.6f && _sips <= Mathf.FloorToInt(rounds) && _drinkFrom != null && _drink != null)
            {
                _sips = Mathf.FloorToInt(rounds) + 1;
                _drinkFrom.Sip(_drink);
            }
            if (rounds < DrinkRounds || !IsSitting || _poseSwitch != null || animator.IsInTransition(0) || _sitPoseOverride >= 0) return;
            var on = SitPosesOn(SitPoseCount);
            int back = on.Contains(_drinkBack) ? _drinkBack : on[Random.Range(0, on.Count)];
            _poseSwitch = new PoseSwitch { From = DrinkingClip, Random = true };
            BeginPoseBlend();
            animator.SetFloat(windowSitIndexParam, back);
            _poseSwitch.Steps++;
            _poseSwitch.StepFrame = Time.frameCount + 1; // (as in TakeDrink)
            SitDebug("has finished her drink", false);
        }
        _drinkStart = drinks ? _drinkStart : -1f;
        if (drinks) return;
        _drink = null;
        _drinkFrom = null;
        _drinkBack = -1;
    }

    static void Show(ref GameObject prop, ref float scale, bool on)
    {
        if (prop == null) { scale = 0f; return; }
        scale = Mathf.MoveTowards(scale, on ? 1f : 0f, Time.unscaledDeltaTime / PropSeconds);
        if (on || scale > 0f) return;
        Destroy(prop);
        prop = null;
    }

    void RemoveProps()
    {
        if (_keyboard != null) Destroy(_keyboard);
        if (_cup != null) Destroy(_cup);
        _keyboard = _cup = null;
        _drink = null;
        _drinkFrom = null;
        _drinkBack = -1;
        _drinkStart = -1f;
    }
}
