using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem.EnhancedTouch;
using Touch = UnityEngine.InputSystem.EnhancedTouch.Touch;

using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

[RequireComponent(typeof(ARRaycastManager))]
public class MountainPlacement : MonoBehaviour
{
    [SerializeField] MountainSelector selector;
    [SerializeField] MountainPanel panel;
    public Transform Summit { get; private set; }
    public bool HasMountain => mountain != null;

    ARAnchorManager manager;
    ARAnchor anchor, pendingRemoval;
    Quaternion previousRotation;
    float failedUntil, retryAt, missingSince = -1f;
    public bool Recovering { get; private set; }
    public bool Reposition { get; private set; }
    public bool PlacementFailed => Time.unscaledTime < failedUntil;

    void Attach(ARPlane plane, Vector3 position)
    {
        if (pendingRemoval || !manager.isActiveAndEnabled || manager.subsystem == null ||
            !manager.subsystem.running)
        {
            failedUntil = Time.unscaledTime + 4f;
            return;
        }
        var next = manager.AttachAnchor(plane, new Pose(position, Quaternion.identity));
        failedUntil = next ? 0f : Time.unscaledTime + 4f;
        if (!next)
        {
            Debug.LogWarning("Hribovc: sidro ni ustvarjeno");
            return;
        }
        UseAnchor(next);
        FollowAnchor(true, next.trackingState, Time.unscaledTime);
        RemovePrevious();
    }

    void UseAnchor(ARAnchor next)
    {
        pendingRemoval = anchor;
        anchor = next;
        previousRotation = next.transform.rotation;
        PlaceAt(next.transform.position);
        missingSince = -1f;
        Debug.Log("Hribovc: novo sidro " + next.trackableId);
    }

    void RemovePrevious()
    {
        if (!pendingRemoval || !manager || !manager.isActiveAndEnabled) return;
        retryAt = Time.unscaledTime + 1f;
        if (manager.TryRemoveAnchor(pendingRemoval))
        {
            pendingRemoval = null;
            Debug.Log("Hribovc: odstranjeno prejšnje sidro");
        }
    }

    void OnDestroy()
    {
        RemovePrevious();
        if (anchor && manager && manager.isActiveAndEnabled)
            manager.TryRemoveAnchor(anchor);
        if (mountain && Application.isPlaying) Destroy(mountain);
    }

    // Model je ločen od življenjske dobe sidra. Tudi po izgubi ostane pripravljen za premik.
    void FollowAnchor(bool sessionReady, TrackingState state, float now)
    {
        if (!mountain || !selector.SelectedPrefab) return;
        bool visible = sessionReady && anchor && state == TrackingState.Tracking;
        if (visible)
        {
            Transform pose = anchor.transform;
            Quaternion delta = pose.rotation * Quaternion.Inverse(previousRotation);
            mountain.transform.SetPositionAndRotation(pose.position, delta * mountain.transform.rotation);
            previousRotation = pose.rotation;
            missingSince = -1f;
        }
        else
        {
            hasPreviousPair = false;
            if (!sessionReady) missingSince = -1f;
            else if (missingSince < 0) missingSince = now;
        }

        bool retry = sessionReady && !visible && (!anchor || now - missingSince >= 5f);
        if (mountain.activeSelf != visible || Reposition != retry)
            Debug.Log("Hribovc: " + (visible ? "sidro sledi" : retry ? "ponovi postavitev" : "čakam na sidro"));
        Recovering = !visible;
        Reposition = retry;
        if (mountain.activeSelf != visible) mountain.SetActive(visible);
    }

    ARRaycastManager raycasts;
    GameObject mountain;
    readonly List<ARRaycastHit> hits = new List<ARRaycastHit>();

    void Awake()
    {
        manager = GetComponent<ARAnchorManager>();
        raycasts = GetComponent<ARRaycastManager>();
    }

    const float MinScale = 0.5f;
    const float MaxScale = 2f;
    float scaleFactor = 1f;
    Vector3 originalScale;

    bool multiTouch;
    bool hasPreviousPair;
    int firstId, secondId;
    Vector2 previousLine;

    void OnEnable()
    {
        EnhancedTouchSupport.Enable();
        selector.SelectionChanged += ReplaceModel;
    }

    void OnDisable()
    {
        hasPreviousPair = multiTouch = false;
        selector.SelectionChanged -= ReplaceModel;
        EnhancedTouchSupport.Disable();
    }

    void Update()
    {
        if (pendingRemoval && Time.unscaledTime >= retryAt) RemovePrevious();
        FollowAnchor(ARSession.state == ARSessionState.SessionTracking,
            anchor ? anchor.trackingState : TrackingState.None, Time.unscaledTime);

        var touches = Touch.activeTouches;
        if (touches.Count == 0)
        {
            multiTouch = hasPreviousPair = false;
            return;
        }

        // Po gesti počakamo, da uporabnik dvigne vse prste.
        if (touches.Count > 1)
            multiTouch = true;

        if (multiTouch)
        {
            if (!selector.SelectedPrefab || Recovering || mountain == null || touches.Count != 2 || !touches[0].inProgress ||
                !touches[1].inProgress || ARSession.state != ARSessionState.SessionTracking)
            {
                hasPreviousPair = false;
                return;
            }

            var a = touches[0];
            var b = touches[1];
            if (panel.Blocks(a.startScreenPosition) || panel.Blocks(b.startScreenPosition))
            {
                hasPreviousPair = false;
                return;
            }

            ApplyGesture(a.touchId, b.touchId, b.screenPosition - a.screenPosition);
            return;
        }

        var tap = touches[0];
        if (tap.phase != UnityEngine.InputSystem.TouchPhase.Ended || !tap.isTap)
            return;

        if (selector.TrySelect(tap.startScreenPosition, tap.screenPosition) ||
            panel.ToggleAt(tap.startScreenPosition, tap.screenPosition))
            return;
        if (!panel.Blocks(tap.startScreenPosition) && !panel.Blocks(tap.screenPosition))
            TryPlace(tap.screenPosition);
    }

    void ReplaceModel()
    {
        if (mountain == null)
            return;

        if (!selector.SelectedPrefab)
        {
            mountain.SetActive(false);
            Summit = null;
            return;
        }

        GameObject old = mountain;
        mountain = Instantiate(selector.SelectedPrefab, old.transform.position, old.transform.rotation);
        Summit = mountain.transform.Find("SummitAnchor");
        originalScale = mountain.transform.localScale;
        mountain.transform.localScale = originalScale * scaleFactor;
        mountain.SetActive(old.activeSelf);
        old.SetActive(false);
        if (Application.isPlaying)
            Destroy(old);
        else
            DestroyImmediate(old);

    }

    void ApplyGesture(int idA, int idB, Vector2 line)
    {
        // Pri skoraj združenih prstih je smer nezanesljiva.
        float distance = line.magnitude;
        if (distance < 0.04f * Mathf.Min(Screen.width, Screen.height))
        {
            hasPreviousPair = false;
            return;
        }

        if (hasPreviousPair && firstId == idA && secondId == idB)
        {
            // Če se spremeni samo razdalja med prstoma, je sprememba kota enaka nič.
            float cross = previousLine.x * line.y - previousLine.y * line.x;
            float dot = Vector2.Dot(previousLine, line);
            float angle = Mathf.Atan2(cross, dot) * Mathf.Rad2Deg;
            // Pri križanju prstov prezremo nenaden obrat.
            if (Mathf.Abs(angle) <= 45f)
            {
                mountain.transform.Rotate(Vector3.up, -angle, Space.World);
                ScaleMountain(distance / previousLine.magnitude);
            }
        }

        previousLine = line;
        firstId = idA;
        secondId = idB;
        hasPreviousPair = true;
    }

    void ScaleMountain(float ratio)
    {
        // Nezanesljiv skok meritve preskočimo. Naslednja meritev dobi novo izhodišče.
        if (ratio > 1.35f || ratio < 1f / 1.35f)
            return;

        // Omejimo hitrost posameznega koraka in skupno velikost.
        float step = Mathf.Clamp(ratio, 1f / 1.06f, 1.06f);
        scaleFactor = Mathf.Clamp(scaleFactor * step, MinScale, MaxScale);
        mountain.transform.localScale = originalScale * scaleFactor;
    }

    void TryPlace(Vector2 point)
    {
        if (!selector.SelectedPrefab || ARSession.state != ARSessionState.SessionTracking)
        {
            return;
        }

        if (raycasts.Raycast(point, hits, TrackableType.PlaneWithinPolygon))
        {
            foreach (var hit in hits)
            {
                if (hit.trackable is ARPlane plane &&
                    plane.alignment == PlaneAlignment.HorizontalUp &&
                    plane.trackingState == TrackingState.Tracking &&
                    plane.subsumedBy == null)
                {
                    Attach(plane, hit.pose.position);
                    return;
                }
            }
        }

    }

    void PlaceAt(Vector3 position)
    {
        if (mountain == null)
        {
            mountain = Instantiate(selector.SelectedPrefab, position, Quaternion.identity);
            Summit = mountain.transform.Find("SummitAnchor");
            originalScale = mountain.transform.localScale;
            scaleFactor = 1f;
            Debug.Log("Hribovc: gora postavljena");
        }
        else
        {
            mountain.transform.position = position;
            Debug.Log("Hribovc: gora premaknjena");
        }

    }
}





