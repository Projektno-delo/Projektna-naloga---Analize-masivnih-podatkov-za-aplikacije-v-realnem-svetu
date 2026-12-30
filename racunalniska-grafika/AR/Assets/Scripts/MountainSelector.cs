using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public class MountainSelector : MonoBehaviour
{
    [System.Serializable]
    public class Model
    {
        public string modelPrefabId;
        public GameObject prefab;
    }

    [SerializeField] MountainSource source;
    [SerializeField] Model[] models;
    [SerializeField] RectTransform[] tabs;
    [SerializeField] RectTransform previous, next;

    public MountainSource Source => source;
    public string SelectedId { get; private set; }
    public GameObject SelectedPrefab { get; private set; }
    public event System.Action SelectionChanged;
    public bool MissingModel => !SelectedPrefab || Time.unscaledTime < warningUntil;

    int first;
    float warningUntil;
    IReadOnlyList<MountainData> Rows => source.Mountains;
    int PageSize => Rows.Count > tabs.Length ? 2 : tabs.Length;

    void OnEnable()
    {
        if (source) source.DataChanged += Reload;
        if (didStart) Reload();
    }

    void OnDisable()
    {
        if (source) source.DataChanged -= Reload;
    }

    void Start() => Reload();

    GameObject FindModel(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        GameObject found = null;
        foreach (var model in models)
        {
            if (model.modelPrefabId != key) continue;
            if (found || !model.prefab) return null;
            found = model.prefab;
        }
        return found;
    }

    // Ob osvežitvi ohranimo izbiro po ID-ju, tudi če se vrstni red spremeni.
    void Reload()
    {
        int choice = -1;
        if (source)
        {
            for (int i = 0; i < Rows.Count; i++)
            {
                if (!FindModel(Rows[i].modelPrefabId)) continue;
                if (choice < 0) choice = i;
                if (Rows[i].id == SelectedId) { choice = i; break; }
            }
        }
        var old = SelectedPrefab;
        string oldId = SelectedId;
        SelectedId = choice < 0 ? null : Rows[choice].id;
        SelectedPrefab = choice < 0 ? null : FindModel(Rows[choice].modelPrefabId);
        first = choice < 0 ? 0 : choice / PageSize * PageSize;
        warningUntil = 0;
        RefreshTabs();
        if (oldId != SelectedId || old != SelectedPrefab) SelectionChanged?.Invoke();
    }

    public bool SelectById(string id)
    {
        if (!source || id == SelectedId) return false;
        for (int i = 0; i < Rows.Count; i++)
        {
            if (Rows[i].id != id) continue;
            var prefab = FindModel(Rows[i].modelPrefabId);
            if (!prefab)
            {
                warningUntil = Time.unscaledTime + 3f;
                return false;
            }
            warningUntil = 0;
            SelectedId = id;
            SelectedPrefab = prefab;
            first = i / PageSize * PageSize;
            RefreshTabs();
            SelectionChanged?.Invoke();
            Debug.Log("Hribovc: izbran model " + id);
            return true;
        }
        return false;
    }

    public bool TrySelect(Vector2 start, Vector2 end)
    {
        bool Hit(RectTransform r) => r.gameObject.activeInHierarchy &&
            RectTransformUtility.RectangleContainsScreenPoint(r, start) &&
            RectTransformUtility.RectangleContainsScreenPoint(r, end);

        if (!source) return false;
        int direction = Hit(previous) ? -1 : Hit(next) ? 1 : 0;
        if (direction != 0)
        {
            first += direction * PageSize;
            RefreshTabs();
            return true;
        }
        for (int i = 0; i < PageSize && first + i < Rows.Count; i++)
            if (Hit(tabs[i])) return SelectById(Rows[first + i].id);
        return false;
    }

    void RefreshTabs()
    {
        int count = source ? Rows.Count : 0;
        bool paged = count > tabs.Length;
        int visible = source ? Mathf.Min(PageSize, count - first) : 0;
        previous.gameObject.SetActive(paged && first > 0);
        next.gameObject.SetActive(paged && first + visible < count);
        for (int i = 0; i < tabs.Length; i++)
        {
            var tab = tabs[i];
            tab.gameObject.SetActive(i < visible);
            if (i >= visible) continue;
            float left = (float)i / visible;
            float right = (float)(i + 1) / visible;
            tab.anchorMin = new Vector2(left, 0);
            tab.anchorMax = new Vector2(right, 1);
            // Pri listanju rezerviramo 36 enot na vsakem robu.
            tab.offsetMin = new Vector2(paged ? 36 - 72 * left : 0, 0);
            tab.offsetMax = new Vector2(paged ? 36 - 72 * right : 0, 0);
            var row = Rows[first + i];
            bool active = row.id == SelectedId;
            var label = tab.GetComponentInChildren<Text>(true);
            label.text = row.name.Length > 28 ? row.name.Substring(0, 27) + "…" : row.name;
            label.color = active ? new Color32(255,107,53,255) :
                FindModel(row.modelPrefabId) ? Color.white : Color.gray;
            var line = tab.Find("Underline").GetComponent<Image>();
            line.enabled = active;
            line.rectTransform.sizeDelta = new Vector2(Mathf.Clamp(label.preferredWidth + 8, 32, 72), 2);
        }
    }
}
