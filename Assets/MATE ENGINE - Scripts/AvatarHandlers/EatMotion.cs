using System;
using System.Collections.Generic;
using MateEngine.Mmd;
using UniVRM10;
using UnityEngine;
using VRM;

/// <summary>
/// One of her arms holding something to eat or drink, moved by code over whatever animation plays: there are no clips for
/// it. Everything is measured on the model (its arm, its fingers, where its mouth is), so it fits any avatar. Call
/// <see cref="Apply"/> each frame after the animation.
/// </summary>
public sealed class EatMotion
{
    /// <summary>What she holds, in parts of her size (<see cref="SitProps.Size"/>).</summary>
    public struct Item
    {
        public bool Drink;
        public Vector3 Extents; // half its width, height and depth
    }

    static readonly HumanBodyBones[][] Fingers =
    {
        new[] { HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal },
        new[] { HumanBodyBones.LeftMiddleProximal, HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal },
        new[] { HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal },
        new[] { HumanBodyBones.LeftLittleProximal, HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal },
    };
    // how far each joint is bent from the back of the hand, in degrees
    static readonly float[] CupCurl = { 35f, 80f, 110f }, CakeCurl = { 12f, 32f, 50f };
    // further than this a wrist doesn't bend
    const float WristLimit = 60f;
    const float NodDegrees = 7f;

    readonly Animator _animator;
    readonly Transform _root, _head, _upper, _lower, _hand;
    readonly Transform[][] _fingers;
    // the hand's own directions, in its space: along the fingers, and out of the palm
    readonly Vector3 _alongFingers, _outOfPalm, _palm;
    readonly Vector3 _headForward, _headUp;
    // forward in the space of the arm's bones when the model stands with its arms out: the elbow bends that way
    readonly Vector3? _upperForward, _lowerForward;
    readonly Quaternion? _handRest;
    readonly Vector3 _mouth;

    public readonly bool Left;
    public readonly bool Valid;

    public Vector3 Mouth => _head != null ? _head.TransformPoint(_mouth) : _root.position;
    float Size => SitProps.Size(_animator);

    public EatMotion(Animator animator, bool left)
    {
        _animator = animator;
        Left = left;
        _root = animator.transform;
        Transform Bone(HumanBodyBones l, HumanBodyBones r) => animator.GetBoneTransform(left ? l : r);
        _head = animator.GetBoneTransform(HumanBodyBones.Head);
        _upper = Bone(HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm);
        _lower = Bone(HumanBodyBones.LeftLowerArm, HumanBodyBones.RightLowerArm);
        _hand = Bone(HumanBodyBones.LeftHand, HumanBodyBones.RightHand);
        if (_head == null || _upper == null || _lower == null || _hand == null) return;

        int right = HumanBodyBones.RightIndexProximal - HumanBodyBones.LeftIndexProximal;
        _fingers = Array.ConvertAll(Fingers, f => Array.ConvertAll(f, b => animator.GetBoneTransform(left ? b : b + right)));
        Transform index = _fingers[0][0], middle = _fingers[1][0] ?? index, little = _fingers[3][0] ?? _fingers[2][0];
        bool hasFingers = index != null && middle != null && little != null && little != index;
        if (hasFingers)
        {
            _alongFingers = _hand.InverseTransformPoint(middle.position).normalized;
            var across = _hand.InverseTransformPoint(index.position) - _hand.InverseTransformPoint(little.position);
            _outOfPalm = (Vector3.Cross(_alongFingers, across) * (left ? -1f : 1f)).normalized;
            _palm = _hand.InverseTransformPoint(middle.position) * 0.85f;
        }

        var skins = Skins(animator);
        var bindHead = Bind(skins, _root, _head);
        _headForward = bindHead?.forward ?? _head.InverseTransformDirection(_root.forward);
        _headUp = bindHead?.up ?? _head.InverseTransformDirection(_root.up);
        _upperForward = Bind(skins, _root, _upper)?.forward;
        var bindLower = Bind(skins, _root, _lower);
        _lowerForward = bindLower?.forward;
        if (bindLower is { } bl && Bind(skins, _root, _hand) is { } bh)
        {
            _handRest = Quaternion.LookRotation(bl.forward, bl.up) * Quaternion.Inverse(Quaternion.LookRotation(bh.forward, bh.up));
            if (!hasFingers)
            {
                // on from the forearm, the palm down when her arms are out
                _alongFingers = Quaternion.Inverse(_handRest.Value) * _lower.InverseTransformPoint(_hand.position).normalized;
                _outOfPalm = Vector3.ProjectOnPlane(-bh.up, _alongFingers).normalized;
                float forearm = Vector3.Distance(_lower.position, _hand.position) / Mathf.Max(1e-5f, Mathf.Abs(_hand.lossyScale.y));
                _palm = _alongFingers * (0.3f * forearm);
            }
        }
        if (_outOfPalm.sqrMagnitude < 0.5f) return;
        _mouth = FindMouth(skins);
        Valid = true;
    }

    // --- which arm ---

    /// <summary>Her torso is upright enough to eat.</summary>
    public static bool Upright(Animator animator)
    {
        var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        var neck = animator.GetBoneTransform(HumanBodyBones.Neck) ?? animator.GetBoneTransform(HumanBodyBones.Head);
        return hips != null && neck != null && Vector3.Dot((neck.position - hips.position).normalized, animator.transform.up) > 0.75f;
    }

    /// <summary>
    /// The arm she doesn't lean on (null: she needs both), of two free ones the one on <paramref name="from"/>'s side. After
    /// the animation, before anything else moves the arms.
    /// </summary>
    public static bool? FreeArm(Animator animator, bool sitting, Vector3 from)
    {
        var hips = animator.GetBoneTransform(HumanBodyBones.Hips);
        var head = animator.GetBoneTransform(HumanBodyBones.Head);
        if (hips == null || head == null) return null;
        bool Free(HumanBodyBones upper, HumanBodyBones lower, HumanBodyBones hand)
        {
            var u = animator.GetBoneTransform(upper);
            var l = animator.GetBoneTransform(lower);
            var h = animator.GetBoneTransform(hand);
            if (u == null || l == null || h == null) return false;
            if (!sitting) return true;
            // (a hand on what she sits on, the arm nearly straight)
            float reach = Vector3.Distance(u.position, h.position) / (Vector3.Distance(u.position, l.position) + Vector3.Distance(l.position, h.position));
            return reach < 0.85f || Vector3.Dot(h.position - hips.position, animator.transform.up) > 0.02f * SitProps.Size(animator);
        }
        bool left = Free(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand);
        bool right = Free(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand);
        if (left && right) return Vector3.Dot(from - head.position, animator.transform.right) < 0f;
        return left ? true : right ? false : (bool?)null;
    }

    // --- measuring the model ---

    static List<(SkinnedMeshRenderer skin, Transform[] bones)> Skins(Animator animator)
    {
        var pmx = animator.GetComponent<PmxRig>();
        var skins = new List<(SkinnedMeshRenderer, Transform[])>();
        foreach (var skin in animator.GetComponentsInChildren<SkinnedMeshRenderer>())
            if (skin.sharedMesh != null && skin.sharedMesh.isReadable)
                skins.Add((skin, Array.ConvertAll(skin.bones, b => b != null ? PmxRig.AvatarBone(pmx, b) : null)));
        return skins;
    }

    /// <summary>The way her face looks, in the head's space.</summary>
    public static Vector3 HeadForward(Animator animator)
    {
        var head = animator.GetBoneTransform(HumanBodyBones.Head);
        return Bind(Skins(animator), animator.transform, head)?.forward ?? head.InverseTransformDirection(animator.transform.forward);
    }

    /// <summary>The model's forward and up in a bone's space, in the pose its mesh was made in.</summary>
    static (Vector3 forward, Vector3 up)? Bind(List<(SkinnedMeshRenderer skin, Transform[] bones)> skins, Transform root, Transform bone)
    {
        foreach (var (skin, bones) in skins)
        {
            int i = Array.IndexOf(bones, bone);
            var bind = skin.sharedMesh.bindposes;
            if (i < 0 || i >= bind.Length) continue;
            var forward = bind[i].MultiplyVector(skin.transform.InverseTransformDirection(root.forward)).normalized;
            var up = bind[i].MultiplyVector(skin.transform.InverseTransformDirection(root.up)).normalized;
            if (forward.sqrMagnitude > 0.5f && up.sqrMagnitude > 0.5f) return (forward, up);
        }
        return null;
    }

    /// <summary>Where her mouth is, in the head's space: what moves when she says "a"; without that, from her eyes.</summary>
    Vector3 FindMouth(List<(SkinnedMeshRenderer skin, Transform[] bones)> skins)
    {
        // (without the chibi effect: it is kept for later, in the head's space)
        float headScale = _head.lossyScale.y / (_animator.TryGetComponent(out ChibiToggle chibi) ? Mathf.Max(1e-5f, chibi.HeadScale) : 1f);
        float unit = SitProps.FullSize(_animator) / Mathf.Max(1e-5f, headScale);
        foreach (var (skin, bones) in skins)
        {
            int bone = Array.IndexOf(bones, _head), shape = MouthShape(skin);
            var mesh = skin.sharedMesh;
            if (bone < 0 || shape < 0 || bone >= mesh.bindposes.Length) continue;
            var vertices = mesh.vertices;
            var moved = new Vector3[vertices.Length];
            mesh.GetBlendShapeFrameVertices(shape, mesh.GetBlendShapeFrameCount(shape) - 1, moved, null, null);
            float most = 0f, total = 0f;
            foreach (var m in moved) most = Mathf.Max(most, m.magnitude);
            if (most <= 0f) continue;
            var bind = mesh.bindposes[bone];
            var middle = Vector3.zero;
            float front = float.NegativeInfinity;
            for (int i = 0; i < vertices.Length; i++)
            {
                float by = moved[i].magnitude;
                if (by < 0.2f * most) continue;
                var at = bind.MultiplyPoint3x4(vertices[i]);
                middle += at * by;
                total += by;
                front = Mathf.Max(front, Vector3.Dot(at, _headForward));
            }
            middle /= total;
            middle += _headForward * (front - Vector3.Dot(middle, _headForward));
            // (on her face? some models have something else under that name)
            float up = Vector3.Dot(middle, _headUp) / unit, ahead = Vector3.Dot(middle, _headForward) / unit;
            if (up > -0.08f && up < 0.3f && ahead > 0.02f && ahead < 0.35f) return middle;
        }
        var left = _animator.GetBoneTransform(HumanBodyBones.LeftEye);
        var right = _animator.GetBoneTransform(HumanBodyBones.RightEye);
        if (left != null && right != null)
        {
            var eyes = _head.InverseTransformPoint((left.position + right.position) / 2f);
            return _headUp * (Vector3.Dot(eyes, _headUp) * 0.35f) + _headForward * (Vector3.Dot(eyes, _headForward) + 0.03f * unit);
        }
        return (_headUp * 0.05f + _headForward * 0.09f) * unit;
    }

    static readonly HashSet<string> MouthNames = new(StringComparer.OrdinalIgnoreCase) { "a", "aa", "あ", "mouth_a", "mouth_aa", "jawopen" };

    int MouthShape(SkinnedMeshRenderer skin)
    {
        // (as the model's expressions say)
        var clip = _animator.GetComponent<VRMBlendShapeProxy>()?.BlendShapeAvatar?.GetClip(BlendShapePreset.A);
        if (clip?.Values != null)
            foreach (var v in clip.Values)
                if (_root.Find(v.RelativePath) == skin.transform && v.Index < skin.sharedMesh.blendShapeCount) return v.Index;
        var aa = _animator.GetComponent<Vrm10Instance>()?.Vrm?.Expression?.Aa;
        if (aa != null && aa.MorphTargetBindings != null)
            foreach (var v in aa.MorphTargetBindings)
                if (_root.Find(v.RelativePath) == skin.transform && v.Index < skin.sharedMesh.blendShapeCount) return v.Index;
        for (int i = 0; i < skin.sharedMesh.blendShapeCount; i++)
        {
            string name = skin.sharedMesh.GetBlendShapeName(i);
            if (MouthNames.Contains(name) || name.EndsWith("mth_a", StringComparison.OrdinalIgnoreCase) || name.EndsWith("v_aa", StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    // --- moving the arm ---

    /// <summary>
    /// Moves her arm: <paramref name="raise"/> 0 holds the item before her chest, 1 at her mouth; <paramref name="weight"/>
    /// 0 leaves the arm to the animation. Returns where the item is then (its middle), as if the weight were 1.
    /// </summary>
    public Pose Apply(in Item item, float raise, float weight)
    {
        float size = Size;
        // she bends her head to it a little
        _head.rotation = Quaternion.AngleAxis(NodDegrees * raise * weight, _head.TransformDirection(Vector3.Cross(_headUp, _headForward))) * _head.rotation;

        var forward = _head.TransformDirection(_headForward);
        var up = _head.TransformDirection(_headUp);
        var outward = _root.right * (Left ? -1f : 1f);

        // the item: upright before her chest; at her mouth its near edge, or its straw, there
        var neck = _animator.GetBoneTransform(HumanBodyBones.Neck) ?? _head;
        var low = neck.position + (-_root.up * 0.17f + _root.forward * 0.2f + outward * 0.07f) * size;
        var lowRotation = Quaternion.LookRotation(_root.forward, _root.up);
        var highRotation = Quaternion.LookRotation(forward, up);
        if (item.Drink) highRotation *= Quaternion.Euler(-14f, 0f, 0f);
        var touches = item.Drink ? new Vector3(0f, item.Extents.y, 0f) : new Vector3(0f, item.Extents.y * 0.3f, -item.Extents.z);
        var high = Mouth + forward * ((item.Drink ? 0.008f : -0.004f) * size) - highRotation * touches * size;
        // (out and around, not straight up along her chest)
        var middle = Vector3.Lerp(low, high, raise) + _root.forward * (0.05f * size * Mathf.Sin(raise * Mathf.PI));
        var rotation = Quaternion.Slerp(lowRotation, highRotation, raise);

        // the hand on it: a cup from the side, her palm to her; a piece of cake from below
        Vector3 inwardI = Quaternion.Inverse(rotation) * -outward;
        var fingers = item.Drink ? inwardI * 0.8f + Vector3.forward * 0.25f + Vector3.up * 0.2f : inwardI * 0.75f + Vector3.up * 0.3f + Vector3.back * 0.35f;
        var palm = item.Drink ? Vector3.back * 0.85f + inwardI * 0.3f : Vector3.up * 0.85f + inwardI * 0.3f;
        float off = item.Drink ? item.Extents.x + 0.012f : item.Extents.y + 0.014f;
        var hand = rotation * Quaternion.LookRotation(fingers, palm) * Quaternion.Inverse(Quaternion.LookRotation(_alongFingers, _outOfPalm));

        Quaternion upperWas = _upper.localRotation, lowerWas = _lower.localRotation, handWas = _hand.localRotation;
        Vector3 Grip(Quaternion h) => h * Vector3.Scale(_palm, _hand.lossyScale) + h * _outOfPalm * (off * size);
        // (the wrist can't bend any way: what it can do changes where it has to be)
        for (int pass = 0; pass < 3; pass++)
        {
            Reach(middle - Grip(hand), outward);
            if (_handRest is not { } rest) continue;
            var straight = _lower.rotation * rest;
            var axis = (_hand.position - _lower.position).normalized;
            // half of the turn is in her forearm
            var turn = hand * Quaternion.Inverse(straight);
            float twist = 2f * Mathf.Atan2(Vector3.Dot(new Vector3(turn.x, turn.y, turn.z), axis), turn.w) * Mathf.Rad2Deg;
            // (counted the way a hand turns palm up: under a piece of cake it is around half a turn, which must not become half a
            // turn the other way)
            twist = Left ? Mathf.Repeat(twist + 90f, 360f) - 90f : 90f - Mathf.Repeat(90f - twist, 360f);
            twist = Mathf.Clamp(twist, -120f, 120f);
            _lower.rotation = Quaternion.AngleAxis(twist * 0.5f, axis) * _lower.rotation;
            hand = Quaternion.RotateTowards(Quaternion.AngleAxis(twist, axis) * straight, hand, WristLimit);
        }
        _hand.rotation = hand;
        var held = _hand.position + Grip(hand);

        _upper.localRotation = Quaternion.Slerp(upperWas, _upper.localRotation, weight);
        _lower.localRotation = Quaternion.Slerp(lowerWas, _lower.localRotation, weight);
        _hand.localRotation = Quaternion.Slerp(handWas, _hand.localRotation, weight);
        Curl(item.Drink ? CupCurl : CakeCurl, weight);
        return new Pose(held, rotation);
    }

    /// <summary>Her wrist to <paramref name="target"/> (or as near as the arm gets), the elbow down and a little out.</summary>
    void Reach(Vector3 target, Vector3 outward)
    {
        Vector3 shoulder = _upper.position;
        float a = Vector3.Distance(shoulder, _lower.position), b = Vector3.Distance(_lower.position, _hand.position);
        if (a < 1e-5f || b < 1e-5f) return;
        var to = target - shoulder;
        float d = Mathf.Clamp(to.magnitude, Mathf.Abs(a - b) + 0.05f * a, (a + b) * 0.985f);
        var along = to.normalized;
        var pole = Vector3.ProjectOnPlane(-_root.up + outward * 0.55f - _root.forward * 0.15f, along).normalized;
        float cos = Mathf.Clamp((a * a + d * d - b * b) / (2f * a * d), -1f, 1f);
        var elbow = shoulder + along * (a * cos) + pole * (a * Mathf.Sqrt(1f - cos * cos));
        var wrist = shoulder + along * d;
        var hinge = Vector3.Cross(elbow - shoulder, wrist - elbow).normalized;
        Aim(_upper, _lower, elbow - shoulder, hinge, _upperForward);
        Aim(_lower, _hand, wrist - elbow, hinge, _lowerForward);
    }

    static void Aim(Transform bone, Transform next, Vector3 direction, Vector3 hinge, Vector3? forward)
    {
        var now = bone.InverseTransformDirection(next.position - bone.position);
        var axis = forward is { } f ? Vector3.Cross(now, f) : Vector3.zero;
        bone.rotation = axis.sqrMagnitude > 1e-4f * now.sqrMagnitude && hinge.sqrMagnitude > 0.5f
            ? Quaternion.LookRotation(direction, hinge) * Quaternion.Inverse(Quaternion.LookRotation(now, axis))
            : Quaternion.FromToRotation(next.position - bone.position, direction) * bone.rotation;
    }

    void Curl(float[] degrees, float weight)
    {
        var along = _hand.TransformDirection(_alongFingers);
        var palm = _hand.TransformDirection(_outOfPalm);
        var axis = Vector3.Cross(along, palm);
        foreach (var finger in _fingers)
            for (int i = 0; i < 3; i++)
            {
                var bone = finger[i];
                if (bone == null) break;
                var next = i < 2 ? finger[i + 1] : bone.childCount > 0 ? bone.GetChild(0) : null;
                if (next == null) break;
                var direction = next.position - bone.position;
                float bent = Mathf.Atan2(Vector3.Dot(direction, palm), Vector3.Dot(direction, along)) * Mathf.Rad2Deg;
                bone.rotation = Quaternion.AngleAxis(Mathf.DeltaAngle(bent, degrees[i]) * weight, axis) * bone.rotation;
            }
    }
}
