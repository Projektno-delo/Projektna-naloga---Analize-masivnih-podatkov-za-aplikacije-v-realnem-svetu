using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

// TEST – prikaže število ravnin, ki jim naprava trenutno sledi.
public class PlaneCounter : MonoBehaviour
{
    [SerializeField] ARPlaneManager planeManager;
    [SerializeField] Text countLabel;
    [SerializeField] MountainPlacement placement;
    public bool HasUpwardPlane { get; private set; }
    MaterialPropertyBlock faded;
    int previousCount = -1;

    void Update()
    {
        int count = 0;
        HasUpwardPlane = false;
        if (ARSession.state == ARSessionState.SessionTracking && planeManager.isActiveAndEnabled)
        {
            foreach (ARPlane plane in planeManager.trackables)
            {
                if (plane.trackingState == TrackingState.Tracking && plane.subsumedBy == null)
                {
                    count++;
                    if (plane.alignment == PlaneAlignment.HorizontalUp)
                        HasUpwardPlane = true;
                    if (placement.HasMountain) Fade(plane);
                }
            }
        }

        if (count == previousCount)
            return;

        previousCount = count;
        countLabel.text = "Vodoravne površine: " + count;
        Debug.Log("Hribovc planes: " + count);
    }

    // Po postavitvi gore zmanjšamo motnost ravnine. Zaznavanje ostane aktivno.
    void Fade(ARPlane plane)
    {
        if (!plane.TryGetComponent<MeshRenderer>(out var mesh) || mesh.HasPropertyBlock())
            return;
        if (faded == null)
        {
            faded = new MaterialPropertyBlock();
            faded.SetColor("_BaseColor", new Color(0.04f, 0.84f, 0.75f, 0.08f));
        }
        mesh.SetPropertyBlock(faded);
    }
}
