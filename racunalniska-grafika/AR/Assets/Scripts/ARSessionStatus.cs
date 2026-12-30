using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;

// TEST – diagnostika četrte faze. Ne snema in ne shranjuje slik.
public class ARSessionStatus : MonoBehaviour
{
    [SerializeField] ARCameraManager cameraManager;
    [SerializeField] ARCameraBackground cameraBackground;
    [SerializeField] RectTransform safeArea;
    [SerializeField] Text sessionLabel;
    [SerializeField] Text cameraLabel;

    int frames;
    float lastFrame = -10f;
    float nextUpdate;

    void OnEnable()
    {
        ARSession.stateChanged += OnStateChanged;
        cameraManager.frameReceived += OnFrame;
        Refresh();
    }

    void OnDisable()
    {
        ARSession.stateChanged -= OnStateChanged;
        cameraManager.frameReceived -= OnFrame;
    }

    void OnStateChanged(ARSessionStateChangedEventArgs change)
    {
        Debug.Log("Hribovc AR: " + change.state);
        Refresh();
    }

    void OnFrame(ARCameraFrameEventArgs frame)
    {
        frames++;
        lastFrame = Time.unscaledTime;
    }

    void Update()
    {
        if (Time.unscaledTime >= nextUpdate)
            Refresh();
    }

    void Refresh()
    {
        nextUpdate = Time.unscaledTime + 0.5f;
        // Odmik od izreza za kamero in sistemskih gumbov tudi po zasuku.
        Rect area = Screen.safeArea;
        if (Screen.width > 0 && Screen.height > 0)
        {
            safeArea.anchorMin = new Vector2(area.xMin / Screen.width, area.yMin / Screen.height);
            safeArea.anchorMax = new Vector2(area.xMax / Screen.width, area.yMax / Screen.height);
        }

        ARSessionState state = ARSession.state;
        bool tracking = state == ARSessionState.SessionTracking;
        sessionLabel.text = state switch
        {
            ARSessionState.CheckingAvailability => "Preverjam podporo AR",
            ARSessionState.Unsupported => "AR ni na voljo",
            ARSessionState.NeedsInstall => "Potrebne so storitve AR",
            ARSessionState.Installing => "Nameščanje storitev AR",
            ARSessionState.Ready => "AR je pripravljen",
            ARSessionState.SessionInitializing => "Začetek sledenja · " + ARSession.notTrackingReason,
            ARSessionState.SessionTracking => "Sledenje aktivno",
            _ => "Čakam na zagon AR"
        };
        sessionLabel.color = tracking ? new Color32(112, 239, 191, 255) : new Color32(255, 213, 127, 255);

        string permission = cameraManager.permissionGranted ? "da" : "ne ali čaka";
        string background = cameraBackground.backgroundRenderingEnabled ? "da" : "ne";
        bool recent = Time.unscaledTime - lastFrame < 2f;
        cameraLabel.text = $"Dovoljenje: {permission}   ·   Ozadje: {background}\n" +
            $"Prejete slike: {frames}" + (recent ? "" : "   ·   čakam na sliko");
    }
}

