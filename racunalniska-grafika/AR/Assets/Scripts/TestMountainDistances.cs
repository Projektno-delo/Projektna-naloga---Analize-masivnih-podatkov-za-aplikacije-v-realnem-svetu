using UnityEngine;

// TEST – ročno izbrane številke. Brez lokacijskih storitev ali preračunavanja koordinat.
public class TestMountainDistances : MountainDistanceSource
{
    [System.Serializable]
    public struct Sample
    {
        public string id;
        public double meters;
    }

    [SerializeField] Sample[] samples;
    public override bool IsTestData => true;

    protected override bool TryReadMeters(string id, out double meters)
    {
        meters = 0;
        bool found = false;
        if (samples == null) return false;
        foreach (var sample in samples)
        {
            if (sample.id != id) continue;
            if (found) return false;
            meters = sample.meters;
            found = true;
        }
        return found;
    }
}
