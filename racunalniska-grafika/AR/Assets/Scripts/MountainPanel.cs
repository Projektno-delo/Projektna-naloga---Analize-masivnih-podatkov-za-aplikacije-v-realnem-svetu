using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

public class MountainPanel : MonoBehaviour
{
    [Header("Podatki in stanje")]
    [SerializeField] MountainSelector selector;
    MountainSource source => selector.Source;
    [SerializeField] MountainDistanceSource distances;
    [SerializeField] Text distance, testLabel, testBadge;
    [SerializeField] MountainPlacement placement;
    [SerializeField] PlaneCounter planes;
    [SerializeField] SummitLabel summitLabel;

    [Header("Zgornji del")]
    [SerializeField] RectTransform header, prompt;
    [SerializeField] Image dot, rule;
    [SerializeField] GameObject motionCue;
    [SerializeField] Text state, instruction, message;

    [Header("Spodnja plošča")]
    [SerializeField] RectTransform panel, summary, details;
    [SerializeField] Text mountainName, height, description;
    [SerializeField] RectTransform arrow;

    bool expanded, placed, trackedBefore;
    float searchStart, nextUpdate;
    Vector2 previousSize;

    void OnEnable()
    {
        selector.SelectionChanged += RefreshData;
        if (source != null) source.DataChanged += RefreshData;
        if (distances) distances.DistancesChanged += RefreshDistance;
        searchStart = Time.unscaledTime;
        if (didStart) RefreshData();
    }

    void OnDisable()
    {
        selector.SelectionChanged -= RefreshData;
        if (source != null) source.DataChanged -= RefreshData;
        if (distances) distances.DistancesChanged -= RefreshDistance;
    }

    void Start() => RefreshData();

    void RefreshData()
    {
        RefreshDistance();
        if (source != null && source.TryGetById(selector.SelectedId, out var data))
        {
            summitLabel.SetData(data);
            mountainName.text = data.name;
            height.text = data.elevationMeters + " m";
            description.text = data.description;
            if (source.IsTestData) Debug.Log("Hribovc TEST " + JsonUtility.ToJson(data));
        }
        else
        {
            summitLabel.SetData(null);
            mountainName.text = "Podatki niso na voljo";
            height.text = "";
            description.text = "Za izbrani model ni veljavnega zapisa.";
        }
    }

    void RefreshDistance()
    {
        bool test = (source && source.IsTestData) || (distances && distances.IsTestData);
        testLabel.enabled = testBadge.enabled = test;
        distance.text = "Oddaljenost ni na voljo";
        if (!distances || !distances.TryGetMeters(selector.SelectedId, out double meters))
            return;

        string value = meters < 1000 ? meters.ToString("0") + " m" :
            (meters / 1000).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                .Replace('.', ',') + " km";
        distance.text = "Oddaljenost · " + value;
    }

    static bool Inside(RectTransform area, Vector2 point)
    {
        return area.gameObject.activeInHierarchy &&
            RectTransformUtility.RectangleContainsScreenPoint(area, point);
    }

    public bool Blocks(Vector2 point) =>
        Inside(header, point) || Inside(panel, point) || Inside(prompt, point);

    public bool ToggleAt(Vector2 start, Vector2 end)
    {
        if (!placed || !Inside(summary, start) || !Inside(summary, end)) return false;
        expanded = !expanded;
        Layout();
        Debug.Log("Hribovc: opis " + (expanded ? "odprt" : "zaprt"));
        return true;
    }

    void Layout()
    {
        summary.gameObject.SetActive(placed);
        rule.enabled = placed;
        details.gameObject.SetActive(placed && expanded);
        arrow.localRotation = Quaternion.Euler(0, 0, expanded ? 180 : 0);
        float h = 138 + (placed ? 56 : 0) + (placed && expanded ? 120 : 0);
        var safe = (RectTransform)panel.parent;
        previousSize = safe.rect.size;
        bool wide = previousSize.x > previousSize.y;
        // V ležečem načinu ostane leva stran zaslona prosta za model.
        float inset = wide ? Mathf.Max(0, previousSize.x - 314) : 0;
        panel.offsetMin = new Vector2(inset, 0);
        panel.offsetMax = new Vector2(0, h);
        prompt.offsetMin = new Vector2(20, wide ? 16 : h + 12);
        prompt.offsetMax = new Vector2(wide ? -334 : -20, (wide ? 16 : h + 12) + 98);
        header.offsetMax = new Vector2(wide ? -314 : 0, 0);
    }

    void LateUpdate()
    {
        if (placement.HasMountain != placed || previousSize != ((RectTransform)panel.parent).rect.size)
        {
            placed = placement.HasMountain;
            Layout();
            nextUpdate = 0;
        }

        summitLabel.Follow(placement.Recovering ? null : placement.Summit, ARSession.state, header, panel);

        if (Time.unscaledTime < nextUpdate) return;
        nextUpdate = Time.unscaledTime + 0.2f;
        ShowGuide(ARSession.state, planes.HasUpwardPlane, Time.unscaledTime);
    }

    void ShowGuide(ARSessionState session, bool surface, float now)
    {
        bool tracking = session == ARSessionState.SessionTracking;
        bool unavailable = session == ARSessionState.Unsupported;
        bool lost = !tracking && (trackedBefore || unavailable);
        trackedBefore |= tracking;
        bool ready = tracking && surface;
        if (ready || placed) searchStart = now;

        if (tracking && selector.MissingModel)
        {
            bool empty = !source || source.Mountains.Count == 0;
            state.text = empty ? "ČAKAM NA PODATKE" : "MODEL NI NA VOLJO";
            dot.color = new Color32(255,107,53,255);
            motionCue.SetActive(false);
            prompt.gameObject.SetActive(true);
            instruction.text = empty ? "PODATKI O GORAH" : "MANJKA MODEL";
            message.text = empty ? "Seznam gora še ni na voljo." :
                selector.SelectedPrefab ? "Izberi goro z belim imenom." : "Za te gore še ni modelov.";
            return;
        }

        if (tracking && (placement.Recovering || placement.PlacementFailed))
        {
            bool retry = placement.Reposition || placement.PlacementFailed;
            state.text = retry ? "PONOVI POSTAVITEV" : "OBNAVLJAM POLOŽAJ";
            dot.color = new Color32(255,107,53,255);
            motionCue.SetActive(false);
            prompt.gameObject.SetActive(true);
            instruction.text = retry ? "POSTAVI ZNOVA" : "POKAŽI ISTO POVRŠINO";
            message.text = !retry ? "Počasi usmeri kamero nazaj proti mestu postavitve." :
                surface ? "Za ponovno postavitev se dotakni označene površine." :
                "Poišči mizo ali tla in se dotakni označene površine.";
            return;
        }

        state.text = unavailable ? "AR NI NA VOLJO" : lost ? "SLEDENJE PREKINJENO" :
            placed ? "SLEDENJE AKTIVNO" : ready ? "POVRŠINA ZAZNANA" : "IŠČEM POVRŠINO";
        dot.color = lost ? new Color32(255,68,68,255) :
            ready || (placed && tracking) ? new Color32(68,255,68,255) : new Color32(255,107,53,255);
        motionCue.SetActive(!placed && !ready && !lost && previousSize.y >= 500);
        prompt.gameObject.SetActive(!placed || !tracking);
        if (!prompt.gameObject.activeSelf) return;

        if (unavailable || lost)
        {
            instruction.text = unavailable ? "AR NI NA VOLJO" : "OBNOVI SLEDENJE";
            message.text = unavailable ? "Preveri podporo za ARCore na telefonu." :
                "Usmeri kamero nazaj proti površini in telefon premikaj počasi.";
        }
        else if (ready)
        {
            instruction.text = "POSTAVI GORO";
            message.text = "Dotakni se označene površine za postavitev gore.";
        }
        else
        {
            instruction.text = "POČASEN PREMIK";
            message.text = now - searchStart >= 8f ?
                "Poskusi z bolje osvetljeno površino z vidnim vzorcem." :
                "Usmeri kamero proti mizi ali tlom. Telefon počasi premikaj levo in desno.";
        }
    }
}





