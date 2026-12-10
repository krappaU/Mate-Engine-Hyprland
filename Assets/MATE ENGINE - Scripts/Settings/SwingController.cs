using UnityEngine;
using System.Collections.Generic;

[System.Serializable]
public class SwingFollowEntry
{
    public string label = "Follow";
    public GameObject menuObject;
    public HumanBodyBones targetBone = HumanBodyBones.Head;
    [Range(0f, 1f)] public float smoothness = 0.15f;
    [HideInInspector] public Vector2 baseOffset;
    [HideInInspector] public bool hasBaseOffset;
    [HideInInspector] public Vector2 currentPosition;
    [HideInInspector] public float originalY;
    // on the other side of the head (its own side runs off the screen's edge)
    [HideInInspector] public bool mirrored;
    [HideInInspector] public float nextSideCheck;

    public bool blockYMovement = false;

    [Range(0f, 100f), Tooltip("0 - 100")]
    public float yThreshold = 0f;
}

public class SwingController : MonoBehaviour
{
    public List<SwingFollowEntry> follows = new();

    private Camera mainCam;
    private Transform modelRoot;
    private GameObject currentModel;
    private AvatarAnimatorReceiver currentReceiver;

    void Awake()
    {
        mainCam = Camera.main;
        modelRoot = GameObject.Find("Model")?.transform;
    }

    void UpdateCurrentAvatar()
    {
        if (!modelRoot) return;
        for (int i = 0; i < modelRoot.childCount; i++)
        {
            var child = modelRoot.GetChild(i);
            if (child.gameObject.activeInHierarchy)
            {
                if (currentModel != child.gameObject)
                {
                    currentModel = child.gameObject;
                    currentReceiver = currentModel.GetComponent<AvatarAnimatorReceiver>();
                }
                return;
            }
        }
    }

    void LateUpdate()
    {
        if (mainCam == null)
            mainCam = Camera.main;

        UpdateCurrentAvatar();
        if (currentReceiver == null || currentReceiver.avatarAnimator == null)
            return;

        foreach (var entry in follows)
        {
            if (entry.menuObject == null) continue;

            Transform bone = currentReceiver.avatarAnimator.GetBoneTransform(entry.targetBone);
            if (bone == null) continue;

            RectTransform rect = entry.menuObject.GetComponent<RectTransform>();
            if (rect == null || rect.parent == null) continue;

            Vector3 bonePos = bone.position;
            Vector3 targetScreenPos = mainCam.WorldToScreenPoint(bonePos);

            Vector2 targetLocal = ScreenToLocal(rect, targetScreenPos);
            if (!entry.hasBaseOffset)
            {
                Vector2 currentAnchored = rect.anchoredPosition;
                entry.baseOffset.x = currentAnchored.x - targetLocal.x;
                entry.baseOffset.y = 0f;
                entry.currentPosition = currentAnchored;
                entry.originalY = currentAnchored.y;
                entry.hasBaseOffset = true;
            }

            // at a screen edge, the side the panel is on may run off the screen: then it goes to the other side of the
            // head (checked a few times a second, with the panel at its usual side's spot)
            if (rect.gameObject.activeInHierarchy && Time.unscaledTime >= entry.nextSideCheck)
            {
                entry.nextSideCheck = Time.unscaledTime + 0.2f;
                Vector2 keep = rect.anchoredPosition;
                rect.anchoredPosition = new Vector2(targetLocal.x + entry.baseOffset.x, keep.y);
                float need = Mathf.Abs(SettingsMenuPosition.ShiftOnScreen(rect, true).x);
                rect.anchoredPosition = keep;
                if (!entry.mirrored && need > rect.rect.width * 0.25f) entry.mirrored = true;
                else if (entry.mirrored && need < 1f) entry.mirrored = false;
            }
            Vector2 finalTarget = targetLocal + (entry.mirrored ? new Vector2(-entry.baseOffset.x, entry.baseOffset.y) : entry.baseOffset);

            if (entry.blockYMovement || entry.yThreshold >= 100f)
            {
                finalTarget.y = entry.originalY;
            }
            else
            {
                float boneDeltaY = targetLocal.y - entry.originalY;
                float factor = 1f - (entry.yThreshold / 100f);
                finalTarget.y = entry.originalY + boneDeltaY * factor;
            }

            entry.currentPosition = Vector2.Lerp(entry.currentPosition, finalTarget, 1f - entry.smoothness);
            rect.anchoredPosition = entry.currentPosition;
            // on the screen (at an edge, following the head would take it off): the follow itself stays unclamped
            if (rect.gameObject.activeInHierarchy)
                rect.anchoredPosition += SettingsMenuPosition.ShiftOnScreen(rect);
        }
    }

    Vector2 ScreenToLocal(RectTransform rect, Vector3 screen)
    {
        RectTransform parent = rect.parent as RectTransform;
        Vector2 localPoint;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, screen, mainCam, out localPoint);
        return localPoint;
    }
}
