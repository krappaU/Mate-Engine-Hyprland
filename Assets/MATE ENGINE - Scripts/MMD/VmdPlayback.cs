using CustomDancePlayer;
using UnityEngine;

namespace MateEngine.Mmd
{
    // Run after Mecanim, before the engine's expression and spring bone passes.
    [DefaultExecutionOrder(-200)]
    public sealed class VmdPlayback : MonoBehaviour
    {
        AvatarDanceHandler owner;
        VmdPlayer driver;
        PmxExpressions expressions;
        bool expressionsWereEnabled;

        public void Bind(AvatarDanceHandler player, Animator animator, VmdMotion motion)
        {
            Clear();
            owner = player;
            driver = new VmdPlayer(animator, motion);
            expressions = animator.GetComponent<PmxExpressions>();
            if (expressions)
            {
                expressionsWereEnabled = expressions.enabled;
                expressions.enabled = false;
            }
        }

        public void Clear()
        {
            driver?.Reset();
            driver = null;
            sampled = false;
            if (expressions) expressions.enabled = expressionsWereEnabled;
            expressions = null;
        }

        bool sampled;

        // Picked up while she dances: the motion lets go of the bones the other animations don't move.
        void Update()
        {
            if (!sampled || driver == null || !owner || owner.ShowsDance) return;
            sampled = false;
            driver.Reset();
        }

        void LateUpdate()
        {
            if (driver == null || !owner || !owner.isActiveAndEnabled || !owner.IsPlaying || !owner.ShowsDance) return;
            driver.Sample(owner.GetMotionTime());
            sampled = true;
        }
    }
}
