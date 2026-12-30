using UnityEngine;
// Za izbrani ID preveri veljavnost razdalje v metrih.

public abstract class MountainDistanceSource : MonoBehaviour
{
    public virtual bool IsTestData => false;
    public event System.Action DistancesChanged;
    protected void NotifyDistancesChanged() => DistancesChanged?.Invoke();

    public bool TryGetMeters(string id, out double meters)
    {
        meters = 0;
        if (!isActiveAndEnabled || string.IsNullOrWhiteSpace(id) ||
            !TryReadMeters(id, out double value) || double.IsNaN(value) ||
            double.IsInfinity(value) || value < 0) return false;
        meters = value;
        return true;
    }

    protected abstract bool TryReadMeters(string id, out double meters);
    protected virtual void OnEnable() => NotifyDistancesChanged();
    protected virtual void OnDisable() => NotifyDistancesChanged();
}
