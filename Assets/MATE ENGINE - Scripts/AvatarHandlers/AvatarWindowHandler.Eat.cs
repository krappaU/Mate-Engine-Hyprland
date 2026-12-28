using APIs.Wayland;
using UnityEngine;

/// <summary>
/// Eating and drinking what is brought to her mouth (AvatarFoodController), standing or sitting: she takes it, lifts it to
/// her mouth a few times and lowers her arm again. A piece of cake gets smaller with each bite. The arm is moved by
/// <see cref="EatMotion"/>, over the idle or pose she is in. (A drink while she sits has a clip: <see cref="TakeDrink"/>.)
/// </summary>
public partial class AvatarWindowHandler
{
    const float EatTakeSeconds = 0.6f, EatLiftSeconds = 0.55f, EatLowerSeconds = 0.5f, EatEndSeconds = 0.7f, EatStopSeconds = 0.3f;
    // how high she holds it when she has just taken it
    const float TakenRaise = 0.35f;
    static readonly float[] CakeLeft = { 1f, 0.76f, 0.52f, 0f };
    const int EatSips = 3;

    sealed class Meal
    {
        public AvatarFoodController From;
        public FoodEntry Entry;
        public EatMotion Motion;
        public EatMotion.Item Item;
        public GameObject Food;
        // where it was when she took it
        public Vector3 Position;
        public Quaternion Rotation;
        public float Scale;
        public float Time;     // since she took it
        public int Round;      // bites or sips finished
        public float RoundAt;  // when this one started
        public bool Bitten;    // this round's bite was taken
        public float Left = 1f, Shown = 1f; // of a cake
        public float Raise, Weight;
        public float EndFor = -1f, EndWeight, EndRaise; // < 0: still eating; else seconds the arm has to get back
        public float EndTime;
    }

    Meal _meal;
    readonly EatMotion[] _eatMotions = new EatMotion[2];
    UniversalBlendshapes _face;

    static readonly int[] EatingStates = { Animator.StringToHash("Idle"), Animator.StringToHash("WindowSit") };

    /// <summary>She eats or drinks something with her arm moved by code.</summary>
    public bool IsEating => _meal != null;

    // (held by the mouse she is in another state when she stands; a click while she sits doesn't take her food away)
    bool CanEat
    {
        get
        {
            if (animator == null || controller == null || !animator.isHuman) return false;
            if (_trip != null || _preview != null || _push != null || _lean != null || _squeeze != null) return false;
            bool Allowed(AnimatorStateInfo s) => System.Array.IndexOf(EatingStates, s.shortNameHash) >= 0;
            if (!Allowed(animator.GetCurrentAnimatorStateInfo(0)) || animator.IsInTransition(0) && !Allowed(animator.GetNextAnimatorStateInfo(0))) return false;
            return EatMotion.Upright(animator);
        }
    }

    EatMotion EatWith(bool left) => _eatMotions[left ? 0 : 1] ??= new EatMotion(animator, left);

    /// <summary>She takes what is held to her mouth. False when she can't (hanging, lying, both arms needed, busy): it stays where it is.</summary>
    public bool TakeFood(AvatarFoodController from, FoodEntry food, bool drink)
    {
        if (IsEating || IsDrinking || _poseSwitch != null || _sittingWave != null || food?.obj == null || !CanEat || controller.isDragging) return false;
        var source = food.obj.GetComponentInChildren<MeshRenderer>();
        if (source == null) return false;
        if (EatMotion.FreeArm(animator, animator.GetBool("isWindowSit"), source.bounds.center) is not { } left) return false;
        var motion = EatWith(left);
        if (!motion.Valid) return false;
        var copy = drink ? SitProps.MakeCup(food.obj, out var extents) : SitProps.MakeCake(food.obj, out extents);
        if (copy == null) return false;
        foreach (var t in copy.GetComponentsInChildren<Transform>()) t.gameObject.layer = gameObject.layer;
        var model = copy.transform.GetChild(0);
        _meal = new Meal
        {
            From = from,
            Entry = food,
            Motion = motion,
            Item = new EatMotion.Item { Drink = drink, Extents = extents },
            Food = copy,
            Position = source.bounds.center,
            Rotation = source.transform.rotation * Quaternion.Inverse(model.localRotation),
            Scale = source.transform.lossyScale.y / Mathf.Max(1e-5f, model.localScale.y),
        };
        // (shown from this frame on: the one at the pointer goes away in it)
        copy.transform.SetPositionAndRotation(_meal.Position, _meal.Rotation);
        copy.transform.localScale = Vector3.one * _meal.Scale;
        WaylandLayerHost.RequestFullReadback();
        SitDebug($"takes the {(drink ? "drink" : "cake")} with her {(left ? "left" : "right")} hand", false);
        return true;
    }

    /// <summary>After the animation and the pose blend, before the cloth: her arm, and what is in her hand.</summary>
    void UpdateEating()
    {
        if (_meal is not { } m) return;
        float dt = Time.deltaTime;
        m.Time += dt;
        if (m.EndFor < 0f)
        {
            if (!CanEat || m.From == null || !m.From.featureEnabled)
            {
                SitDebug("stops eating", false);
                EndMeal(m, EatStopSeconds);
            }
            else UpdateRounds(m);
        }
        if (m.EndFor >= 0f)
        {
            m.EndTime += dt;
            float back = Mathf.SmoothStep(0f, 1f, m.EndTime / m.EndFor);
            m.Weight = m.EndWeight * (1f - back);
            m.Raise = m.EndRaise * (1f - back);
            // (an empty glass, or what she didn't get to eat, goes away)
            m.Left = 0f;
            SetMouth(0f);
        }
        m.Shown = Mathf.MoveTowards(m.Shown, m.Left, dt / PropSeconds);

        var item = m.Item;
        if (!item.Drink) item.Extents *= Mathf.Max(0.2f, m.Shown);
        var pose = m.Motion.Apply(item, m.Raise, m.Weight);
        if (m.Food != null)
        {
            float taken = Mathf.SmoothStep(0f, 1f, m.Time / EatTakeSeconds);
            m.Food.transform.SetPositionAndRotation(Vector3.Lerp(m.Position, pose.position, taken), Quaternion.Slerp(m.Rotation, pose.rotation, taken));
            m.Food.transform.localScale = Vector3.one * (Mathf.Lerp(m.Scale, SitProps.Size(animator), taken) * m.Shown);
            if (m.Shown <= 0f)
            {
                Destroy(m.Food);
                m.Food = null;
            }
        }
        if (m.EndFor >= 0f && m.EndTime >= m.EndFor) StopEating();
    }

    void UpdateRounds(Meal m)
    {
        if (m.Time < EatTakeSeconds)
        {
            m.Weight = Mathf.SmoothStep(0f, 1f, m.Time / EatTakeSeconds);
            m.Raise = TakenRaise * m.Weight;
            m.RoundAt = EatTakeSeconds;
            return;
        }
        m.Weight = 1f;
        bool drink = m.Item.Drink;
        float hold = drink ? 1.2f : 0.4f, rest = drink ? 0.7f : 1.1f;
        float biteAt = EatLiftSeconds + (drink ? 0.1f : 0.2f);
        float t = m.Time - m.RoundAt;
        float from = m.Round == 0 ? TakenRaise : 0f;
        m.Raise = t < EatLiftSeconds + hold ? Mathf.Lerp(from, 1f, Mathf.SmoothStep(0f, 1f, t / EatLiftSeconds))
            : 1f - Mathf.SmoothStep(0f, 1f, (t - EatLiftSeconds - hold) / EatLowerSeconds);
        if (!m.Bitten && t >= biteAt)
        {
            m.Bitten = true;
            m.From.Sip(m.Entry);
            if (!drink) m.Left = CakeLeft[Mathf.Min(m.Round + 1, CakeLeft.Length - 1)];
        }
        // she opens her mouth for a bite, and chews
        if (!drink)
        {
            float open = Mathf.SmoothStep(0f, 1f, (t - biteAt + 0.35f) / 0.25f) * (1f - Mathf.SmoothStep(0f, 1f, (t - biteAt) / 0.12f));
            float chews = Mathf.Sin((t - biteAt) * Mathf.PI * 2.4f);
            SetMouth(t < biteAt + 0.12f ? 0.8f * open : 0.3f * chews * chews);
        }
        bool last = m.Round + 1 >= (drink ? EatSips : CakeLeft.Length - 1);
        // (nothing left to lower after the last bite; the last sip's glass is lowered first)
        if (last && t >= EatLiftSeconds + hold + (drink ? EatLowerSeconds : 0f))
        {
            SitDebug($"has finished her {(drink ? "drink" : "cake")}", false);
            EndMeal(m, EatEndSeconds);
            return;
        }
        if (t < EatLiftSeconds + hold + EatLowerSeconds + rest) return;
        m.Round++;
        m.RoundAt = m.Time;
        m.Bitten = false;
    }

    static void EndMeal(Meal m, float seconds)
    {
        m.EndFor = seconds;
        m.EndWeight = m.Weight;
        m.EndRaise = m.Raise;
    }

    void SetMouth(float open)
    {
        if (_face == null) _face = GetComponentInChildren<UniversalBlendshapes>();
        if (_face != null) _face.Mouth = open;
    }

    /// <summary>At once, without lowering her arm.</summary>
    void StopEating()
    {
        if (_meal == null) return;
        if (_meal.Food != null) Destroy(_meal.Food);
        _meal = null;
        SetMouth(0f);
    }
}
