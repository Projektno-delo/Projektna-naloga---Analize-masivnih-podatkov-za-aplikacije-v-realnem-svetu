# Računalniška grafika — Hribovc AR lokacijski modul

Ta mapa vsebuje lokacijski del AR modula za projekt **Hribovc** (delo **Žiga Pešti** po delovnem načrtu: *GPS lokacija in računanje razdalj*).

Obstoječe mape projekta (`razvoj-aplikacij-za-internet/`, `osnove-racunalniskega-vida/`, `namenska-programska-oprema/`, `porazdeljeno-procesiranje/`) ostajajo popolnoma nedotaknjene.

## Struktura mape

```text
racunalniska-grafika/
├── README.md
├── Data/
│   └── sample-mountains.json              # 5 vzorčnih gora iz načrta za lokalno testiranje
├── Scripts/
│   ├── Data/
│   │   ├── MountainData.cs                # [Serializable] model gore (id, name, region, elevationMeters, lat/lon, modelPrefabId)
│   │   ├── MountainDistanceEntry.cs       # Gora + izračunana zračna razdalja (m/km, formatiran izpis, azimut)
│   │   ├── IMountainDataProvider.cs       # Vmesnik za priklop zalednega nalagalnika (LoadFromData.cs)
│   │   └── SampleMountainDataProvider.cs  # Lokalni JSON ponudnik za testiranje brez backenda
│   └── Location/
│       ├── GPS.cs                         # Singleton GPS storitev (Android/iOS dovoljenja, statusi, dogodki, Editor simulacija)
│       ├── GPSDistanceCalculator.cs       # Haversine izračun (float + double), azimut, formatiranje in razvrščanje
│       ├── PrepareData.cs                 # Izračun razdalj do vseh gora, razvrščanje po bližini in izbira gore
│       └── UpdateGPSLocation.cs           # Posodabljanje AR informativnega sloja (brez omejitve lat > 0.0)
└── Tests/
    ├── LocationTests.csproj               # Samostojni C# unit testi za matematiko razdalj in razvrščanje
    └── LocationTests.cs
```

Vsi skripti uporabljajo imenski prostor `Hribovc.AR.Location`.

---

## Nadgradnje glede na izhodiščne skripte

| Skript | Kaj je implementirano |
|---|---|
| `GPS.cs` | Varen singleton (`Awake`, preprečevanje duplikatov, `Input.location.Stop()` ob `OnDestroy`), Android prošnja za `Permission.FineLocation`, stanja `GpsStatus` + jasna slovenska sporočila ob izklopljenem GPS/zavrnjenem dovoljenju/timeoutu, nastavljiv interval osveževanja, dogodka `OnLocationUpdated` / `OnStatusChanged` in simulirane koordinate v Unity Editorju (privzeto Maribor). |
| `GPSDistanceCalculator.cs` | Ohrani originalno metodo `CalculateDistance(float lat_1, float lat_2, float long_1, float long_2)` in doda `double` preobložitev za `GPS.cs`, statični `CalculateDistanceMeters` / `CalculateDistanceKilometers`, izračun azimuta (`CalculateBearingDegrees` + slovenske smeri `S/SV/V/...`), formatiranje `FormatDistance` (`m` / `km`), `FormatCoordinates` in `RankMountainsByDistance`. |
| `PrepareData.cs` | Nadomesti stare `trafficSigns.json`/`roadCondition.json` in podvojeno formulo (`6375f`) s seznamom gora prek `IMountainDataProvider` ali `SetMountains(...)`. Ob posodobitvi GPS razvrsti gore po bližini (`SortedMountains`, `GetNearestMountains(n)`), upravlja izbrano goro (`SelectMountain`, `SelectNearestMountain`, `SelectNextMountain`, `SelectPreviousMountain`) in sproži dogodka `OnMountainsRanked` in `OnSelectedMountainChanged`. |
| `UpdateGPSLocation.cs` | Odstrani omejitev `lat > 0.0` (uporablja `GPS.HasValidLocation`), posodablja UI prek dogodkov namesto na vsak frame ter prikazuje formatirane koordinate, GPS status in sprotno razdaljo (`m`/`km`) do prikazane gore. |

---

## Kako ekipa nadaljuje delo na tej osnovi

### 1. Gašper Lukman — integracija z bazo/strežnikom Hribovc (`LoadFromData.cs`)
`LoadFromData.cs` namenoma ni bil prepisan, da nimaš merge konfliktov. Ko ga prilagodiš za `UnityWebRequest` in lokalni predpomnilnik, samo implementiraj `IMountainDataProvider`:

```csharp
using System;
using System.Collections.Generic;
using UnityEngine;
using Hribovc.AR.Location;

public class LoadFromData : MonoBehaviour, IMountainDataProvider
{
    private readonly List<MountainData> mountains = new List<MountainData>();

    public IReadOnlyList<MountainData> Mountains => mountains;
    public bool IsLoaded { get; private set; }

    public event Action<IReadOnlyList<MountainData>> OnMountainsLoaded;
    public event Action<string> OnLoadError;

    public void LoadMountains()
    {
        // Pridobi JSON iz Hribovc backenda / predpomnilnika, napolni `mountains`,
        // nastavi IsLoaded = true in sproži OnMountainsLoaded?.Invoke(mountains);
    }
}
```

Nato v Unity Inspectorju na komponenti `PrepareData` v polje `Data Provider Component` povlečeš `LoadFromData` (namesto `SampleMountainDataProvider`).

### 2. Anja Grudnik — Unity AR projekt in UI
1. Mapo `racunalniska-grafika/Scripts/` skopiraj ali vključi v `Assets/Scripts/Location/` svojega Unity AR projekta.
2. V AR sceno dodaj GameObject (npr. `LocationManager`) s komponentami: `GPS`, `SampleMountainDataProvider` (kasneje Gašperjev `LoadFromData`) in `PrepareData`.
3. Za izbirnik gora in info kartice se naroči na dogodke `PrepareData`:
   ```csharp
   prepareData.OnMountainsRanked += entries => {
       // entries je že razvrščen po bližini: entry.Mountain.name, entry.Mountain.elevationMeters,
       // entry.FormattedDistance ("12,4 km"), entry.Mountain.modelPrefabId
   };
   prepareData.SelectMountain("triglav");
   ```
4. Če v UI uporabljaš **TextMeshPro** namesto `UnityEngine.UI.Text`, se preprosto naroči na `updateGPSLocation.OnOverlayUpdated += (coords, status, mountainInfo, distance) => { ... };`.
5. V Unity Editorju lahko testiraš brez telefona — `GPS.cs` ima vklopljen `simulateInEditor` (privzeto Maribor; koordinate lahko spreminjaš v Inspectorju ali z `GPS.Instance.SetSimulatedLocation(lat, lon)`).

### 3. Andraž Krajnc — 3D modeli gora (Blender → Unity Prefabs)
Vsak zapis `MountainData` ima polje `modelPrefabId` (v `Data/sample-mountains.json` so pripravljeni identifikatorji `triglav`, `pohorje`, `smarna-gora`, `grintovec`, `mangart`), prek katerega bo Anjin AR modul poiskal ustrezen 3D Prefab izbrane gore.

---

## Zagon C# testov (brez odpiranja Unity)

```bash
dotnet run --project racunalniska-grafika/Tests/LocationTests.csproj
```
*(Na macOS z nameščenim Unity 6 lahko uporabiš tudi vgrajeni `dotnet` v `/Applications/Unity/Hub/Editor/<verzija>/Unity.app/Contents/Resources/Scripting/DotNetSdk/dotnet`.)*
