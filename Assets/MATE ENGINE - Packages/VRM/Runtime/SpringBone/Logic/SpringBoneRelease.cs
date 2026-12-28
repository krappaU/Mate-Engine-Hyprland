using System.Collections.Generic;
using UnityEngine;

namespace VRM.SpringBone
{
    /// <summary>
    /// Mate Engine: frees bones that are caught on the wrong side of their colliders.
    ///
    /// Skirts are kept off the legs by big spheres that overlap. A leg that moves fast (sitting down, a new pose) puts a
    /// bone's tail behind the middle of one, which then pushes it out on the far side: the strip is turned inside out, and
    /// stays that way, because the spheres around it leave no way back that the weak pull to its own shape could follow.
    ///
    /// Where the tail should be can be worked out: it moves on a sphere around the bone's head, each collider covers a
    /// round cap of that, and of the directions left free the one nearest to the bone's own is on the edge of a cap or
    /// where two edges cross. A bone that stays much further away than that is moved there, through the colliders, and kept
    /// there until its own direction is free again: the simulation resolves one collider after the other and would push it
    /// right back.
    /// </summary>
    static class SpringBoneRelease
    {
        /// <summary>Per joint, what has to be kept from frame to frame.</summary>
        public struct State
        {
            public float Caught; // seconds
            public bool Releasing;
            public float Clear; // seconds
        }

        /// <summary>Per joint: whether she moves, seen from the bone.</summary>
        public struct Motion
        {
            public float Fast; // seconds left
            Vector3 own;
            Vector3[] colliders;

            /// <summary>For the first bone of a strip; the ones below take its answer.</summary>
            public void Watch(float deltaTime, Vector3 head, Vector3 ownNow, List<SphereCollider> all)
            {
                if (deltaTime <= 0f) return;
                bool known = colliders != null && colliders.Length == all.Count;
                bool moved = known && Vector3.Angle(own, ownNow) > BodyTurns * deltaTime;
                if (!known) colliders = new Vector3[all.Count];
                for (int i = 0; i < all.Count; i++)
                {
                    Vector3 to = (Vector3)all[i].Position - head;
                    if (known && !moved) moved = Vector3.Angle(colliders[i], to) > LegTurns * deltaTime;
                    colliders[i] = to;
                }
                own = ownNow;
                Fast = moved ? FastFor : Mathf.Max(0f, Fast - deltaTime);
            }
        }

        const float Excess = 25f; // degrees further from its own direction than it has to be
        const float Most = 60f; // and never further than this: cloth inside a leg looks better than cloth turned over
        const float Patience = 0.2f;
        const float Speed = 300f; // degrees per second, at most
        const float Ease = 10f; // of what is left, per second
        // The same while she moves (dropped, sitting down, getting up): cloth falls, it doesn't float down. Not in a pose
        // she keeps: where a strip has no good place, it would shake.
        const float FastPatience = 0.05f;
        const float FastSpeed = 900f;
        const float FastEase = 30f;
        const float FastFor = 0.5f; // seconds after the movement
        const float BodyTurns = 100f; // degrees per second: that's movement
        const float LegTurns = 300f; // (walking isn't)
        const float Free = 3f;
        const float Margin = 6f; // degrees between its own direction and the colliders, to leave it to the simulation
        const float AsGood = 12f; // degrees: a place this much further, but closer to where it is, will do
        const float Slack = 1e-3f;

        struct Cap
        {
            public Vector3 Axis;
            public float Cos; // directions with a larger cosine to the axis are inside the collider
        }

        static readonly List<Cap> s_caps = new();
        static bool s_enclosed;

        /// <summary>
        /// The tail for this frame, if the bone is caught or on its way out (false: leave it to the simulation).
        /// </summary>
        public static bool Step(ref State state, float deltaTime, Vector3 head, float length, Vector3 own, Vector3 tail, bool touched, bool parentHeld, bool fast,
            List<SphereCollider> colliders, float hitRadius, out Vector3 nextTail)
        {
            nextTail = tail;
            if (deltaTime <= 0f || length < 1e-5f) return false;
            Vector3 now = (tail - head).normalized;
            float patience = fast ? FastPatience : Patience;
            float away = Vector3.Angle(own, now);
            // (what hangs from a bone held here is held too: against the same colliders the simulation would shake it)
            if (!state.Releasing && touched && parentHeld)
                state.Releasing = true;
            if (!state.Releasing)
            {
                bool inside = false;
                if (touched)
                {
                    FindCaps(head, length, colliders, hitRadius);
                    inside = Inside(now);
                }
                if (!inside && (!touched || away < Excess))
                {
                    state.Caught = Mathf.Max(0f, state.Caught - deltaTime * 0.5f);
                    return false;
                }
                if (inside)
                {
                    // pushed out of one collider into another, frame after frame
                    state.Caught += deltaTime;
                    if (state.Caught < patience) return false;
                    state.Releasing = true;
                }
            }

            Vector3 best = Nearest(head, length, own, colliders, hitRadius, now, out float needed);
            if (!state.Releasing)
            {
                state.Caught = away > needed + Excess || away > Most + 10f ? state.Caught + deltaTime : Mathf.Max(0f, state.Caught - deltaTime * 0.5f);
                if (state.Caught < patience) return false;
                state.Releasing = true;
            }

            Vector3 goal = needed > Most ? Vector3.RotateTowards(own, best, Most * Mathf.Deg2Rad, 0f) : best;
            float left = Vector3.Angle(now, goal);
            float turn = Mathf.Min((fast ? FastSpeed : Speed) * deltaTime, left * (1f - Mathf.Exp(-(fast ? FastEase : Ease) * deltaTime)));
            Vector3 next = Vector3.RotateTowards(now, goal, turn * Mathf.Deg2Rad, 0f);
            state.Clear = left < Free && !parentHeld && Clear(own) ? state.Clear + deltaTime : 0f;
            if (state.Clear > Patience)
                state = default;
            nextTail = head + next * length;
            return true;
        }

        /// <summary>The free direction nearest to <paramref name="own"/> (of similar ones, to <paramref name="now"/>); <paramref name="now"/> if there is none.</summary>
        static Vector3 Nearest(Vector3 head, float length, Vector3 own, List<SphereCollider> colliders, float hitRadius, Vector3 now, out float angle)
        {
            FindCaps(head, length, colliders, hitRadius);
            s_free.Clear();
            Consider(own);
            if (s_free.Count == 0)
                for (int i = 0; i < s_caps.Count; i++)
                {
                    Cap a = s_caps[i];
                    Vector3 side = own - a.Axis * Vector3.Dot(own, a.Axis);
                    if (side.sqrMagnitude > 1e-8f)
                        Consider(a.Axis * a.Cos + side.normalized * Mathf.Sqrt(1f - a.Cos * a.Cos));
                    for (int j = i + 1; j < s_caps.Count; j++)
                    {
                        Cap b = s_caps[j];
                        float k = Vector3.Dot(a.Axis, b.Axis), det = 1f - k * k;
                        if (det < 1e-6f) continue;
                        Vector3 mid = ((a.Cos - k * b.Cos) * a.Axis + (b.Cos - k * a.Cos) * b.Axis) / det;
                        float rest = 1f - mid.sqrMagnitude;
                        if (rest < 0f) continue;
                        Vector3 off = Vector3.Cross(a.Axis, b.Axis) * Mathf.Sqrt(rest / det);
                        Consider(mid + off);
                        Consider(mid - off);
                    }
                }

            Vector3 best = now;
            angle = s_free.Count == 0 ? Vector3.Angle(own, now) : 180f;
            foreach (var f in s_free)
                angle = Mathf.Min(angle, Vector3.Angle(own, f));
            float nearest = float.MaxValue;
            foreach (var f in s_free)
            {
                float d = Vector3.Angle(now, f);
                if (d >= nearest || Vector3.Angle(own, f) > angle + AsGood) continue;
                nearest = d;
                best = f;
            }
            return best;
        }

        static void FindCaps(Vector3 head, float length, List<SphereCollider> colliders, float hitRadius)
        {
            s_caps.Clear();
            s_enclosed = false;
            foreach (var c in colliders)
            {
                Vector3 to = (Vector3)c.Position - head;
                float d = to.magnitude, r = c.Radius + hitRadius;
                if (d < 1e-5f) continue;
                float cos = (length * length + d * d - r * r) / (2f * length * d);
                if (cos >= 1f) continue; // out of reach
                if (cos <= -1f)
                {
                    // all around the bone: no direction is any better, but the simulation would still push it about
                    s_enclosed = true;
                    continue;
                }
                s_caps.Add(new Cap { Axis = to / d, Cos = cos });
            }
        }

        static bool Inside(Vector3 direction)
        {
            if (s_enclosed) return true;
            foreach (var c in s_caps)
                if (Vector3.Dot(direction, c.Axis) > c.Cos && Vector3.Angle(direction, c.Axis) < Mathf.Acos(c.Cos) * Mathf.Rad2Deg - Free) return true;
            return false;
        }

        static readonly List<Vector3> s_free = new();

        static bool Clear(Vector3 own)
        {
            if (s_enclosed) return false;
            foreach (var c in s_caps)
                if (Vector3.Angle(own, c.Axis) < Mathf.Acos(c.Cos) * Mathf.Rad2Deg + Margin) return false;
            return true;
        }

        static void Consider(Vector3 direction)
        {
            foreach (var c in s_caps)
                if (Vector3.Dot(direction, c.Axis) > c.Cos + Slack) return;
            s_free.Add(direction);
        }
    }
}
