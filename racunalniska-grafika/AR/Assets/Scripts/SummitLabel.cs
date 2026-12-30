using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;
// Lebdeča oznaka sledi projekciji vrha na zaslon.

public class SummitLabel : MonoBehaviour
{
    [SerializeField] Camera arCamera;
    [SerializeField] Text title, elevation;
    [SerializeField] float gap = 9f;
    bool hasData;

    public void SetData(MountainData data)
    {
        hasData = data != null;
        title.text = hasData ? data.name : "";
        float width = Mathf.Clamp(Mathf.Ceil(title.preferredWidth), 68f, 144f);
        title.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
        elevation.rectTransform.anchoredPosition = new Vector2(width + 12f, 0f);
        ((RectTransform)transform).SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width + 76f);

        elevation.text = hasData ? data.elevationMeters + " m" : "";
    }

    public void Follow(Transform summit, ARSessionState state, RectTransform header, RectTransform panel)
    {
        bool visible = hasData && summit && arCamera && state == ARSessionState.SessionTracking;
        if (visible)
            visible = PositionAbove(summit.position, header, panel);

        if (gameObject.activeSelf != visible)
            gameObject.SetActive(visible);
    }

    bool PositionAbove(Vector3 worldPoint, RectTransform header, RectTransform panel)
    {
        Vector3 screen = arCamera.WorldToScreenPoint(worldPoint);
        if (screen.z < arCamera.nearClipPlane || screen.z > arCamera.farClipPlane)
            return false;

        var badge = (RectTransform)transform;
        var safe = (RectTransform)badge.parent;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(safe, screen, null, out var point)
            || !safe.rect.Contains(point))
            return false;

        float half = badge.rect.width / 2;
        float x = Mathf.Clamp(point.x, safe.rect.xMin + half, safe.rect.xMax - half);
        float y = point.y + gap;
        if (y + badge.rect.height > safe.rect.yMax || safe.rect.width < badge.rect.width)
            return false;

        badge.localPosition = new Vector3(x, y, 0);
        Rect bounds = BoundsInParent(badge);
        return !bounds.Overlaps(BoundsInParent(header)) && !bounds.Overlaps(BoundsInParent(panel));
    }

    static Rect BoundsInParent(RectTransform item)
    {
        return new Rect((Vector2)item.localPosition + item.rect.min, item.rect.size);
    }
}


