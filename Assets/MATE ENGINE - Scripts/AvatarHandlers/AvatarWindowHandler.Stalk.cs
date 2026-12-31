using UnityEngine;

/// <summary>
/// Before she jumps at the cursor (AvatarWindowHandler.Catch.cs) she shows it, like a cat: she looks up at it and follows it
/// with her head, then crouches and wiggles, and only then jumps. If it goes away meanwhile she loses interest. There are no
/// clips for this: her head and legs are moved over whatever idle or sit pose plays (sitting, she only looks; she
/// crouches once she got up).
/// </summary>
public partial class AvatarWindowHandler
{
    // she looks at it this long in all, the last part of it crouched, and the end of that wiggling
    const float StalkLeast = 1.5f, StalkMost = 2.4f, CrouchSeconds = 0.9f, WiggleSeconds = 0.65f;
    // sitting she looks this long before she gets up (and crouches then)
    const float StalkSittingLeast = 0.9f, StalkSittingMost = 1.5f;
    // out of reach (by more than this, in her size) for this long, or in all this long: she loses interest
    const float StalkSlack = 0.35f, StalkLostSeconds = 0.6f, StalkAtMost = 6f;
    // in her size: how far she crouches, and sways; and how many times a second
    const float CrouchDepth = 0.15f, WiggleWidth = 0.032f, WigglesPerSecond = 3.4f;
    const float LookUpMost = 42f, LookUpLeast = 12f, LookAsideMost = 55f;

    sealed class Stalk
    {
        public float Since, Left, LastLook;
        public float LostSince = -1f;
        public bool InReach = true;
    }

    Stalk _stalk;
    float _lookWeight, _lookVel, _crouchWeight, _crouchVel, _wiggle;
    Vector3 _lookWay;
    Vector3? _headForward;

    /// <summary>She has her eyes on the cursor and is about to jump at it: not the time for anything else.</summary>
    public bool Stalking => _stalk != null;

    void BeginStalk()
    {
        float now = Time.unscaledTime;
        bool standing = snappedHWND == System.IntPtr.Zero && _lean == null;
        _stalk = new Stalk
        {
            Since = now, LastLook = now,
            Left = standing ? Random.Range(StalkLeast, StalkMost) : Random.Range(StalkSittingLeast, StalkSittingMost),
        };
        SitDebug("has her eyes on the cursor", false);
    }

    void EndStalk(string why)
    {
        if (_stalk == null) return;
        _stalk = null;
        SitDebug($"loses interest in the cursor: {why}", false);
    }

    /// <summary>Each look at the cursor: she jumps at it when she is ready.</summary>
    void UpdateStalk(Vector2 pointer, float now)
    {
        var s = _stalk;
        float dt = now - s.LastLook;
        s.LastLook = now;
        if (CatchBlocker() is { } blocker)
        {
            EndStalk(blocker);
            CatchAgainIn(Random.Range(1f, 3f));
            return;
        }
        s.InReach = InReach(pointer, out _);
        if (s.InReach || InReach(pointer, out _, StalkSlack)) s.LostSince = -1f;
        else if (s.LostSince < 0f) s.LostSince = now;
        if (s.LostSince >= 0f && now - s.LostSince > StalkLostSeconds || now - s.Since > StalkAtMost)
        {
            EndStalk("it went away");
            CatchAgainIn(Random.Range(2f, 5f));
            return;
        }
        // (a little too far: she waits for it, not crouched)
        if (!s.InReach)
        {
            s.Left = Mathf.Max(s.Left, CrouchSeconds);
            return;
        }
        s.Left -= dt;
        if (s.Left > 0f) return;
        _stalk = null;
        StartCatch(pointer);
    }

    /// <summary>After the animation (and the head tracking): her head goes toward the cursor, and she crouches.</summary>
    void ApplyStalk()
    {
        float dt = Mathf.Min(Time.unscaledDeltaTime, 0.05f), now = Time.unscaledTime;
        bool catching = _trip is { Catch: true };
        bool looks = _stalk != null || catching && _trip.Phase is 20 or 89 or 90 or 91;
        bool crouches = catching && _trip.Phase == 89 ||
                        _stalk is { InReach: true } && _stalk.Left < CrouchSeconds && snappedHWND == System.IntPtr.Zero && _lean == null;
        float before = _stalk != null ? _stalk.Left - (now - _stalk.LastLook) : catching && _trip.Phase == 89 ? CrouchSeconds - (now - _trip.PhaseStart) : 0f;
        _lookWeight = Mathf.SmoothDamp(_lookWeight, looks ? 1f : 0f, ref _lookVel, looks ? 0.14f : 0.2f, 100f, dt);
        // (up again fast: the jump starts from there)
        _crouchWeight = Mathf.SmoothDamp(_crouchWeight, crouches ? 1f : 0f, ref _crouchVel, crouches ? 0.1f : 0.06f, 100f, dt);
        _wiggle = Mathf.MoveTowards(_wiggle, crouches && before < WiggleSeconds ? 1f : 0f, dt / 0.12f);
        if (!looks && _lookWeight < 0.003f && _crouchWeight < 0.003f)
        {
            _lookWeight = _crouchWeight = _lookVel = _crouchVel = 0f;
            _lookWay = Vector3.zero;
            return;
        }
        float unit = PushUnitPx(), px = PxPerWorldUnit();
        if (unit < 12f || px <= 0f || targetCamera == null) return;
        if (_crouchWeight > 0.003f)
            Crouch(CrouchDepth * unit / px * _crouchWeight,
                WiggleWidth * unit / px * _wiggle * _crouchWeight * Mathf.Sin(now * WigglesPerSecond * 2f * Mathf.PI));
        LookAtCursor(unit, dt);
    }

    void LookAtCursor(float unit, float dt)
    {
        if (boneHead == null || _lookWeight <= 0.003f) return;
        _headForward ??= EatMotion.HeadForward(animator);
        var forward = _headForward.Value;
        var cam = targetCamera.transform;
        if (WindowManager.Instance.GetDesktopPointer(out var pointer) && ComputeDesktopFromWorld(boneHead.position, out float x, out float y))
        {
            // (the cursor is a little in front of her: straight up, there would be no face to see)
            float ahead = 0.4f * unit, aside = pointer.x - x, up = y - pointer.y;
            float yaw = Mathf.Clamp(Mathf.Atan2(aside, ahead) * Mathf.Rad2Deg, -LookAsideMost, LookAsideMost) * Mathf.Deg2Rad;
            float pitch = Mathf.Clamp(Mathf.Atan2(up, Mathf.Sqrt(ahead * ahead + aside * aside)) * Mathf.Rad2Deg, LookUpLeast, LookUpMost) * Mathf.Deg2Rad;
            var way = (cam.right * Mathf.Sin(yaw) - cam.forward * Mathf.Cos(yaw)) * Mathf.Cos(pitch) + cam.up * Mathf.Sin(pitch);
            _lookWay = _lookWay == Vector3.zero ? way : Vector3.Slerp(_lookWay, way, 1f - Mathf.Exp(-12f * dt));
        }
        if (_lookWay == Vector3.zero) return;
        // part of it from her chest (sitting, that would lift her hands off the seat) and her neck, the rest from her head
        void Turn(Transform bone, float part)
        {
            if (bone == null) return;
            var turn = Quaternion.FromToRotation(boneHead.rotation * forward, _lookWay);
            bone.rotation = Quaternion.Slerp(Quaternion.identity, turn, part * _lookWeight) * bone.rotation;
        }
        if (snappedHWND == System.IntPtr.Zero)
            Turn(animator.GetBoneTransform(HumanBodyBones.UpperChest) ?? animator.GetBoneTransform(HumanBodyBones.Chest), 0.18f);
        Turn(animator.GetBoneTransform(HumanBodyBones.Neck), 0.4f);
        Turn(boneHead, 1f);
    }

    /// <summary>Her hips go down and to the side (world units); her feet stay where they are.</summary>
    void Crouch(float down, float aside)
    {
        var legs = new[]
        {
            (animator.GetBoneTransform(HumanBodyBones.LeftUpperLeg), animator.GetBoneTransform(HumanBodyBones.LeftLowerLeg), animator.GetBoneTransform(HumanBodyBones.LeftFoot)),
            (animator.GetBoneTransform(HumanBodyBones.RightUpperLeg), animator.GetBoneTransform(HumanBodyBones.RightLowerLeg), animator.GetBoneTransform(HumanBodyBones.RightFoot)),
        };
        if (boneHips == null) return;
        foreach (var (thigh, shin, foot) in legs)
            if (thigh == null || shin == null || foot == null) return;
        var feet = System.Array.ConvertAll(legs, l => (l.Item3.position, l.Item3.rotation));
        var root = animator.transform;
        boneHips.position += targetCamera.transform.right * aside - root.up * down;
        for (int i = 0; i < 2; i++)
        {
            var (thigh, shin, foot) = legs[i];
            var (at, turned) = feet[i];
            float a = Vector3.Distance(thigh.position, shin.position), b = Vector3.Distance(shin.position, foot.position);
            var way = at - thigh.position;
            float d = Mathf.Clamp(way.magnitude, Mathf.Abs(a - b) * 1.01f + 1e-5f, (a + b) * 0.9999f);
            way.Normalize();
            // (the knee bends the way it does, or forward when the leg is straight)
            var bend = Vector3.ProjectOnPlane(shin.position - thigh.position + root.forward * (0.15f * (a + b)), way);
            if (bend.sqrMagnitude < 1e-10f) continue;
            float along = (a * a - b * b + d * d) / (2f * d);
            var knee = thigh.position + way * along + bend.normalized * Mathf.Sqrt(Mathf.Max(0f, a * a - along * along));
            thigh.rotation = Quaternion.FromToRotation(shin.position - thigh.position, knee - thigh.position) * thigh.rotation;
            shin.rotation = Quaternion.FromToRotation(foot.position - shin.position, at - shin.position) * shin.rotation;
            foot.rotation = turned;
        }
    }
}
