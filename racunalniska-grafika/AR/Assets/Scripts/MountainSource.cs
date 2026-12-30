using System.Collections.Generic;
using UnityEngine;

// Vir objavi celoten seznam gora. Uporabniški vmesnik se odzove na dogodek DataChanged.
public abstract class MountainSource : MonoBehaviour
{
    readonly List<MountainData> mountains = new List<MountainData>();
    public IReadOnlyList<MountainData> Mountains => mountains;
    public virtual bool IsTestData => false;
    public event System.Action DataChanged;

    protected void Publish(IEnumerable<MountainData> rows)
    {
        var seen = new HashSet<string>();
        var duplicates = new HashSet<string>();
        var valid = new List<MountainData>();
        if (rows != null)
        {
            foreach (var row in rows)
            {
                if (row == null) continue;
                if (!seen.Add(row.id)) duplicates.Add(row.id);
                if (row.IsValid()) valid.Add(row);
            }
        }
        mountains.Clear();
        foreach (var row in valid)
            if (!duplicates.Contains(row.id)) mountains.Add(row);
        DataChanged?.Invoke();
    }

    public bool TryGetById(string id, out MountainData data)
    {
        data = mountains.Find(row => row.id == id);
        return data != null;
    }
}
