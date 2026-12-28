using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace VRM.SpringBone
{
    class SpringBoneSystem
    {
        Dictionary<Transform, Quaternion> m_initialLocalRotationMap;
        List<(Transform, SpringBoneJointInit, SpringBoneJointState)> m_joints = new();
        Dictionary<Transform, int> m_jointIndexMap = new();
        List<SphereCollider> m_colliders = new();
        List<SpringBoneRelease.State> m_release = new(); // Mate Engine: per joint
        List<SpringBoneRelease.Motion> m_motion = new();

        public void Setup(SceneInfo scene, bool force)
        {
            if (force || m_initialLocalRotationMap == null)
            {
                m_initialLocalRotationMap = new Dictionary<Transform, Quaternion>();
            }
            else
            {
                foreach (var kv in m_initialLocalRotationMap) kv.Key.localRotation = kv.Value;
                m_initialLocalRotationMap.Clear();
            }
            m_joints.Clear();
            m_jointIndexMap.Clear();
            m_release.Clear();
            m_motion.Clear();

            foreach (var go in scene.RootBones)
            {
                if (go != null)
                {
                    foreach (var x in go.transform.GetComponentsInChildren<Transform>(true)) m_initialLocalRotationMap[x] = x.localRotation;

                    SetupRecursive(scene.Center, go);
                }
            }

            for (int i = 0; i < m_joints.Count; ++i)
            {
                m_jointIndexMap[m_joints[i].Item1] = i;
            }
        }

        public void ReinitializeRotation(SceneInfo scene)
        {
            foreach (var go in scene.RootBones)
            {
                if (go != null)
                {
                    ReinitializeRotationRecursive(scene.Center, go);
                }
            }
        }

        public void ReinitializeRotationRecursive(Transform center, Transform parent)
        {
            var index = m_jointIndexMap[parent];
            var (t, init, state) = m_joints[index];
            t.localRotation = m_initialLocalRotationMap[t];

            Vector3 localPosition;
            Vector3 scale;
            if (parent.childCount == 0)
            {
                // 子ノードが無い。7cm 固定
                var delta = parent.position - parent.parent.position;
                var childPosition = parent.position + delta.normalized * 0.07f * parent.UniformedLossyScale();
                localPosition = parent.worldToLocalMatrix.MultiplyPoint(childPosition); // cancel scale
                scale = parent.lossyScale;
            }
            else
            {
                var firstChild = GetChildren(parent).First();
                localPosition = firstChild.localPosition;
                scale = firstChild.lossyScale;
            }
            var localChildPosition = new Vector3(
                        localPosition.x * scale.x,
                        localPosition.y * scale.y,
                        localPosition.z * scale.z
                    );

            m_joints[index] = (t, init, new SpringBoneJointState(localChildPosition, localChildPosition));

            foreach (Transform child in parent) SetupRecursive(center, child);
        }

        private static IEnumerable<Transform> GetChildren(Transform parent)
        {
            for (var i = 0; i < parent.childCount; ++i) yield return parent.GetChild(i);
        }

        private void SetupRecursive(Transform center, Transform parent)
        {
            Vector3 localPosition;
            Vector3 scale;
            if (parent.childCount == 0)
            {
                // 子ノードが無い。7cm 固定
                var delta = parent.position - parent.parent.position;
                var childPosition = parent.position + delta.normalized * 0.07f * parent.UniformedLossyScale();
                localPosition = parent.worldToLocalMatrix.MultiplyPoint(childPosition); // cancel scale
                scale = parent.lossyScale;
            }
            else
            {
                var firstChild = GetChildren(parent).First();
                localPosition = firstChild.localPosition;
                scale = firstChild.lossyScale;
            }

            var localChildPosition = new Vector3(
                        localPosition.x * scale.x,
                        localPosition.y * scale.y,
                        localPosition.z * scale.z
                    );
            m_joints.Add((
                parent,
                new SpringBoneJointInit
                (
                    localRotation: parent.localRotation,
                    boneAxis: localChildPosition.normalized,
                    length: localChildPosition.magnitude
                ),
                SpringBoneJointState.Init(center, parent, localChildPosition)));

            foreach (Transform child in parent) SetupRecursive(center, child);
        }

        public void UpdateProcess(float deltaTime,
            SceneInfo scene,
            SpringBoneSettings settings
            )
        {
            if (m_joints == null || m_joints.Count == 0)
            {
                if (scene.RootBones == null) return;
                Setup(scene, false);
            }

            // collider の収集
            m_colliders.Clear();
            if (scene.ColliderGroups != null)
            {
                foreach (var group in scene.ColliderGroups)
                {
                    if (group != null)
                    {
                        foreach (var collider in group.Colliders)
                        {
                            m_colliders.Add(new SphereCollider(group.transform, collider));
                        }
                    }
                }
            }

            for (int i = 0; i < m_joints.Count; ++i)
            {
                var (transform, init, _state) = m_joints[i];
                var state = _state.ToWorld(scene.Center);

                // Spring処理
                var parentRotation = transform.parent != null ? transform.parent.rotation : Quaternion.identity;
                // true の場合(v0.126)
                //   スケーリングされた SpringBone の角速度が同じくらいなることを念頭に実装した
                // false の場合
                //   拡大すると移動速度はだいたい同じ => SpringBone の角速度が遅くなる
                var scalingFactor = settings.UseRuntimeScalingSupport ? transform.UniformedLossyScale() : 1.0f;
                var nextTail = init.VerletIntegration(deltaTime, parentRotation, settings, state,
                    scalingFactor, scene.ExternalForce);

                // 長さをboneLengthに強制
                nextTail = transform.position + (nextTail - transform.position).normalized * init.Length;

                // Collision
                bool touched = false;
                foreach (var collider in m_colliders)
                {
                    if (collider.TryCollide(settings.HitRadius, scalingFactor, nextTail, out var posFromCollider))
                    {
                        // 長さをboneLengthに強制
                        nextTail = transform.position + ((Vector3)posFromCollider - transform.position).normalized * init.Length;
                        touched = true;
                    }
                }

                // Mate Engine: caught on the wrong side of the colliders
                while (m_release.Count <= i) m_release.Add(default);
                if (VRMSpringBone.FreeCaughtBones)
                {
                    while (m_motion.Count <= i) m_motion.Add(default);
                    var release = m_release[i];
                    var own = parentRotation * init.LocalRotation * init.BoneAxis;
                    int parentIndex = -1;
                    bool hasParent = transform.parent != null && m_jointIndexMap.TryGetValue(transform.parent, out parentIndex) && parentIndex < i;
                    bool parentHeld = hasParent && m_release[parentIndex].Releasing;
                    var motion = m_motion[i];
                    if (hasParent) motion.Fast = m_motion[parentIndex].Fast;
                    else motion.Watch(deltaTime, transform.position, own, m_colliders);
                    m_motion[i] = motion;
                    if (SpringBoneRelease.Step(ref release, deltaTime, transform.position, init.Length, own,
                            release.Releasing ? state.CurrentTail : nextTail, touched, parentHeld, motion.Fast > 0f, m_colliders, settings.HitRadius * scalingFactor, out var freeTail))
                    {
                        nextTail = freeTail;
                        // (without the speed it had)
                        state = new SpringBoneJointState(nextTail, nextTail);
                    }
                    m_release[i] = release;
                }

                // 状態更新
                m_joints[i] = (transform, init, SpringBoneJointState.Make(scene.Center, currentTail: state.CurrentTail, nextTail: nextTail));
                //回転を適用
                transform.rotation = init.WorldRotationFromTailPosition(transform, nextTail);
            }
        }

        public void PlayingGizmo(Transform m_center, SpringBoneSettings settings, Color m_gizmoColor)
        {
            foreach (var (transform, init, state) in m_joints)
            {
                init.DrawGizmo(m_center, transform, settings, m_gizmoColor, state);
            }
        }

        public void EditorGizmo(Transform head, float m_hitRadius)
        {
            Vector3 childPosition;
            Vector3 scale;
            if (head.childCount == 0)
            {
                // 子ノードが無い。7cm 固定
                var delta = head.position - head.parent.position;
                childPosition = head.position + delta.normalized * 0.07f * head.UniformedLossyScale();
                scale = head.lossyScale;
            }
            else
            {
                var firstChild = GetChildren(head).First();
                childPosition = firstChild.position;
                scale = firstChild.lossyScale;
            }

            Gizmos.DrawLine(head.position, childPosition);
            Gizmos.DrawWireSphere(childPosition, m_hitRadius * scale.x);

            foreach (Transform child in head) EditorGizmo(child, m_hitRadius);
        }
    }
}