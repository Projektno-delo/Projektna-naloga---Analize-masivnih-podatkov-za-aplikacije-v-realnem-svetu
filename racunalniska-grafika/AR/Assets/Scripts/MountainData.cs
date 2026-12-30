[System.Serializable]
public class MountainData
{
    public string id;
    public string name;
    public string region;
    public string modelPrefabId;
    public int elevationMeters;
    public string description;
    public double latitude;
    public double longitude;

    public bool IsValid()
    {
        return !string.IsNullOrWhiteSpace(id) && id == id.Trim()
            && !string.IsNullOrWhiteSpace(name)
            && !string.IsNullOrWhiteSpace(description)
            && elevationMeters > 0 && elevationMeters <= 9000
            && latitude >= -90 && latitude <= 90
            && longitude >= -180 && longitude <= 180;
    }
}

