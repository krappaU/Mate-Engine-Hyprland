using System.Collections.Generic;
using UnityEngine;
using UniVRM10;
using VRM;


public class AvatarGravityController : MonoBehaviour
{
    [Header("Impact Settings")]
    [Tooltip("How much motion from window drag affects SpringBones")]
    public float impactMultiplier = 0.05f;

    [Header("Debug")]
    public bool showDebugForce = true;
    public Color debugColor = Color.cyan;

    private Vector2Int previousWindowPos;
    private Vector3 currentForce;

    private List<VRMSpringBone> springBones = new();
    private List<VRM10SpringBoneJoint> springBoneJoints = new();
    private Vrm10Instance vrm10Instance;

    void Start()
    {
        previousWindowPos = GetWindowPosition();

        // VRM0 spring bones
        springBones.AddRange(GetComponentsInChildren<VRMSpringBone>(true));

        FindSleeves();

        // VRM1 spring joints
        springBoneJoints.AddRange(GetComponentsInChildren<VRM10SpringBoneJoint>(true));

        DampSkirts();

        // VRM1 runtime handler
        vrm10Instance = GetComponentInParent<Vrm10Instance>();
    }

    void Update()
    {
        Vector2Int currentWindowPos = GetWindowPosition();
        Vector2Int delta = currentWindowPos - previousWindowPos;

        // (not while she walks: the window moves under her feet, she doesn't fly through the air)
        if (delta != Vector2Int.zero && !AvatarWindowHandler.Walking && !AvatarWindowHandler.GroundMoved)
        {
            Vector3 impact = new Vector3(-delta.x, delta.y, 0).normalized * impactMultiplier;
            // (on her bed, floating slowly: a breeze)
            currentForce = AvatarWindowHandler.BedFloating ? impact * 0.2f : impact;
        }
        else
        {
            currentForce = Vector3.zero;
        }

        // VRM0: set external force
        foreach (var spring in springBones)
        {
            if (spring != null)
                spring.ExternalForce = currentForce + SleeveWeight(spring);
        }

        // VRM1: apply gravity dir/power and notify runtime
        foreach (var joint in springBoneJoints)
        {
            if (joint == null) continue;

            joint.m_gravityDir = currentForce.normalized;
            joint.m_gravityPower = currentForce.magnitude;

            if (vrm10Instance != null && vrm10Instance.Runtime != null)
            {
                vrm10Instance.Runtime.SpringBone.SetJointLevel(joint.transform, joint.Blittable);
            }
        }

        previousWindowPos = currentWindowPos;
    }

    // Cloth on her arms (a shoulder cape, sleeves) turns with them: with the arms up, as when she hangs from a bar, it
    // stood up like wings, because most models give it no weight. It gets some, the more the higher the arm is above
    // level; below that the model's own shape is right.
    const float ClothWeight = 1.5f;

    readonly Dictionary<VRMSpringBone, (Transform upper, Transform lower)> sleeves = new();

    void FindSleeves()
    {
        var animator = GetComponentInChildren<Animator>();
        if (animator == null || !animator.isHuman) return;
        foreach (var (upperBone, lowerBone) in new[] { (HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm), (HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm) })
        {
            Transform upper = animator.GetBoneTransform(upperBone), lower = animator.GetBoneTransform(lowerBone);
            if (upper == null || lower == null) continue;
            foreach (var spring in springBones)
                if (spring != null && spring.m_gravityPower <= 0f && spring.RootBones.Exists(b => b != null && b.IsChildOf(upper)))
                    sleeves[spring] = (upper, lower);
        }
    }

    // Many models (VRoid's among them) give skirts next to no damping: they swing for a second after every movement, as if
    // they weighed nothing. More weight isn't an answer: a skirt without colliders would hang through her legs when she sits.
    const float SkirtDrag = 0.25f;

    void DampSkirts()
    {
        var animator = GetComponentInChildren<Animator>();
        if (animator == null || !animator.isHuman) return;
        Transform hips = animator.GetBoneTransform(HumanBodyBones.Hips), spine = animator.GetBoneTransform(HumanBodyBones.Spine);
        if (hips == null) return;
        // (what hangs from her hips and legs; hair, sleeves and the rest are above the spine)
        bool Below(Transform bone) => bone != null && bone.IsChildOf(hips) && (spine == null || !bone.IsChildOf(spine));
        foreach (var spring in springBones)
            if (spring != null && spring.m_dragForce < SkirtDrag && spring.RootBones.Exists(Below))
                spring.m_dragForce = SkirtDrag;
        foreach (var joint in springBoneJoints)
            if (joint != null && joint.m_dragForce < SkirtDrag && Below(joint.transform))
                joint.m_dragForce = SkirtDrag;
    }

    Vector3 SleeveWeight(VRMSpringBone spring)
    {
        if (!sleeves.TryGetValue(spring, out var arm) || arm.upper == null || arm.lower == null) return Vector3.zero;
        float raised = (arm.lower.position - arm.upper.position).normalized.y;
        return raised > 0f ? Vector3.down * (raised * ClothWeight) : Vector3.zero;
    }

    void OnDrawGizmos()
    {
        if (!showDebugForce) return;

        Gizmos.color = debugColor;
        Gizmos.DrawLine(transform.position, transform.position + currentForce);
        Gizmos.DrawSphere(transform.position + currentForce, 0.02f);
    }

    #region Linux API

    private Vector2Int GetWindowPosition()
    {
        Vector2 vect = WindowManager.Instance.GetWindowPosition();
        return new Vector2Int((int)vect.x, (int)vect.y);
    }

    #endregion
}
