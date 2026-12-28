# Porazdeljeno procesiranje: zagon in testiranje

Na gruči (C++ z OpenMPI in OpenMP) tečejo štiri opravila:

- augmentacija slik in iskanje parametrov SVM (obdelava slik v Pythonu),
- zajem planinskih poti s hribi.net (`trails_mpi`): regije se razdelijo med vozlišča, vsak proces sproti dobi naslednjo goro,
- paketna analiza senzorskih meritev iz `mobileSensorReadings` (`sensors_mpi`): meritve se berejo v paketih, vsak paket takoj dobi prost proces.

- **En računalnik:** master in trije delavci v Dockerju.
- **Dva računalnika:** po 4 procesi na vsakem, povezana z Ethernet kablom. PC 1 ima projekt in podatke, PC 2 samo računa.

Ukazi so za Ukazni poziv (cmd). Na PC 1 jih zaganjajte v korenski mapi projekta, na veji `MPI-SlikeModel`.

## 1. En računalnik

Potrebujete Docker Desktop (v BIOS mora biti vklopljena virtualizacija).

```
docker compose up -d --build master
```

Augmentacija testnih slik (rezultat je v `osnove-racunalniskega-vida\data\augmented_mpi`):

```
docker compose exec master mpirun --bind-to none --host master:1,worker1:1,worker2:1,worker3:1 /app/augment_mpi
```

Iskanje SVM potrebuje vsaj dva profila v `data\users`. Če jih nimate, jih naredite iz testnih slik:

```
docker compose exec master python3 /orv/face_name_preview.py export-users --images-dir /data/test_images --users-dir /data/users
docker compose exec master mpirun --bind-to none --host master:1,worker1:1,worker2:1,worker3:1 /app/grid_mpi
```

Ta dva ukaza `mpirun` zaženite, ko datoteke `.env` iz 2. poglavja ni.

### Zajem poti in analiza senzorjev

Oba programa rabita MongoDB iz korenskega `docker-compose.yml`:

```
docker compose up -d mongodb master
```

Zajem poti (poti se shranijo v kolekcijo `trails`, povzetek v `trailScrapeRuns`):

```
docker compose exec master mpirun --bind-to none --host master:1,worker1:1,worker2:1,worker3:1 /app/trails_mpi
```

Privzeto se zajame 10 gora na regijo in 10 poti na goro (okoli 1000 poti). Obseg spremenite v `.env` z vrsticama `TRAILS_MOUNTAINS_PER_REGION=...` in `TRAILS_PER_MOUNTAIN=...` ter nato `docker compose up -d master`. Vsak proces med zahtevami čaka (kot zaporedni zajem), da strežnika hribi.net ne obremenimo preveč.

Za analizo senzorjev mora biti v bazi dovolj meritev. Iz telefona jih je malo, zato lahko dodate sintetične (spodaj 3 milijone meritev s 40 naprav, 2 meritvi na sekundo kot mobilna aplikacija):

```
docker compose exec master python3 /app/sensor_tasks.py generate 3000000 40
docker compose exec master mpirun --bind-to none --host master:1,worker1:1,worker2:1,worker3:1 /app/sensors_mpi
```

Poročilo (po napravah: razdalja, hitrost, čas mirovanja, hoje in intenzivnega gibanja, postanki, sunki in možni padci) se shrani v kolekcijo `sensorAnalyses`. Sintetične meritve izbrišete z `docker compose exec master python3 /app/sensor_tasks.py clear`.

Nastavitve v `.env`: `SENSOR_BATCH_ROWS` (meritev v paketu, privzeto 50000) in `EXPORT_READERS` (koliko procesov hkrati bere iz baze, privzeto 4).

## 2. Dva računalnika

Oba z Windows 10 (22H2, preveri z `winver`) in Docker Desktopom. **Docker Desktop namestite, preden nastavite stalne naslove**, ker potrebuje internet.

### 2.1 Sliko prenesite na PC 2

PC 1:

```
docker compose build master
docker save -o "%USERPROFILE%\hribovc-mpi.tar" hribovc-mpi
```

Datoteki `hribovc-mpi.tar` in `porazdeljeno-procesiranje\compose.pc2.yaml` prenesite v isto mapo na PC 2 (na primer z USB ključem).

> V `.tar` je zasebni SSH ključ. Ne nalagajte ga na internet in ga ne dodajajte v git.

### 2.2 Povežite kabel in nastavite naslova

V cmd **kot skrbnik**. Ime vmesnika preverite z `netsh interface show interface`; spodaj je `Ethernet`.

PC 1:

```
netsh interface ip set address name="Ethernet" static 192.168.50.1 255.255.255.0
```

PC 2:

```
netsh interface ip set address name="Ethernet" static 192.168.50.2 255.255.255.0
netsh advfirewall firewall add rule name="Hribovc worker" dir=in action=allow protocol=TCP localport=2222 remoteip=192.168.50.1
```

### 2.3 Zaženite

PC 2, v mapi s prenesenima datotekama:

```
docker load -i hribovc-mpi.tar
docker compose -f compose.pc2.yaml up -d
docker compose -f compose.pc2.yaml logs -f
```

Zadnji ukaz sproti kaže, kaj računa PC 2 (izhod s `Ctrl+C`, delavec teče naprej).

PC 1:

```
(echo REMOTE_PC=192.168.50.2)>.env
docker compose up -d master
docker compose logs master
```

Izpisati se mora `Tunel do drugega racunalnika (192.168.50.2) je vzpostavljen.`

**Za zajem poti mora imeti PC 2 svoj internet** (npr. Wi-Fi poleg kabla): procesi na PC 2 sami berejo strani hribi.net. Če ga nima, njegove gore prevzamejo procesi na PC 1 (`[GRUCA] rank ... naloge ni obdelal (hribi.net ni dosegljiv), prevzame jo drug proces.`), po dveh napakah pa PC 2 ne dobi več gora. Analiza senzorjev interneta ne rabi.

Število procesov na računalnik spremenite z vrstico `SLOTS=...` v `.env` (privzeto 4).

## 3. Meritve: en proti dvema računalnikoma

Na PC 1, ko je tunel vzpostavljen:

```
docker compose exec master python3 /app/compare.py
```

Skripta meri augmentacijo (testne slike in štirikrat toliko) in iskanje SVM (če sta vsaj dva profila), vsako trikrat na enem in na dveh računalnikih. Traja nekaj minut; vmes ne zaganjajte opravil iz aplikacije. Več ponovitev in druge velikosti:

```
docker compose exec master python3 /app/compare.py --ponovitve 5 --velikosti 1 4 8
```

Zajem poti in analizo senzorjev izmerite z:

```
docker compose exec master python3 /app/compare.py --opravila poti senzorji
```

Pri zajemu poti se meri tudi zaporedni zajem brez gruče (`trail-scraper.js`, vrstica `zaporedno`); privzeto 3 gore na regijo (`--gore-na-regijo`). Analiza senzorjev uporabi meritve, ki so v bazi. Med meritvami se poti in poročila ne shranjujejo. Brez drugega računalnika dodajte `--en-racunalnik` (meri samo PC 1).

Povzetek se izpiše na zaslon, vse meritve pa se shranijo v `porazdeljeno-procesiranje\rezultati\` (CSV za Excel s slovenskimi nastavitvami). `pohitritev` nad 1 pomeni, da sta dva računalnika hitrejša.

### Že izmerjeni rezultati

**Če nimate drugega računalnika, meritev ni treba ponavljati.** Vse posamezne meritve so shranjene v [`rezultati/meritve-20261227-152200.csv`](rezultati/meritve-20261227-152200.csv).

Izmerjeno 27. 12. 2026 na dveh računalnikih z Windows 10, povezanih z Ethernet kablom, po 4 procesi na računalnik, povprečje treh meritev:

| opravilo | velikost | 1 PC [s] | 2 PC [s] | pohitritev | kabel [MB] |
| --- | --- | ---: | ---: | ---: | ---: |
| augmentacija | 56 slik | 12,6 | 11,2 | 1,12× | 226,6 |
| augmentacija | 224 slik | 49,2 | 38,4 | 1,28× | 906,3 |
| iskanje SVM | 8 profilov | 5,0 | 4,5 | 1,11× | 3,7 |

V repozitoriju je 42 testnih slik (meritve so bile narejene s 56), zato bodo ob ponovitvi številke drugačne.

Zajem poti in analiza senzorjev, izmerjeno 28. 12. 2026 na enem računalniku (16 jeder, gruča v Dockerju, 4 procesi):

| opravilo | velikost | zaporedno [s] | gruča, 1 PC [s] | pohitritev |
| --- | --- | ---: | ---: | ---: |
| zajem poti | 20 gora, 60 poti | 87,4 | 25,1 | 3,5× |
| analiza senzorjev | 3 000 000 meritev | 16,3 (samo branje, 1 bralec) | 5,6 | 2,9× |

Zajem poti pohitri, ker procesi hkrati čakajo na odgovore strežnika (ne zaradi računanja). Pri analizi senzorjev je skoraj ves čas branje iz MongoDB (5,3 od 5,6 s), sam izračun traja manj kot sekundo; pohitritev prinese branje z več procesi hkrati (`EXPORT_READERS`: 1 → 16,3 s, 2 → 8,8 s, 4 → 5,4 s, 8 → 3,9 s). Ker so meritve na PC 1, jih mora PC 2 dobiti po kablu, zato drugi računalnik pri tej velikosti analize ne pohitri.

## 4. Preizkus v aplikaciji

Poleg Dockerja potrebujete Node.js in Python 3.11. Enkratna priprava na PC 1:

```
cd razvoj-aplikacij-za-internet\backend
npm install
cd ..\..
py -3.11 -m venv osnove-racunalniskega-vida\.venv
osnove-racunalniskega-vida\.venv\Scripts\python -m pip install -r osnove-racunalniskega-vida\requirements.txt
```

Zagon, vsak ukaz v svojem oknu:

```
powershell -ExecutionPolicy Bypass -File start-system.ps1
powershell -ExecutionPolicy Bypass -File start-backend.ps1
```

Spletno stran odprite na <http://localhost:5173> (kamera dela samo na `localhost` ali prek HTTPS).

| Kaj naredite | Kaj se mora zgoditi |
| --- | --- |
| Registracija, nato **Vzpostavi 2FA** | Kamera posname 10 fotografij, sledi izpis augmentacije in učenja. |
| Prijava, profil **Jaz (moj račun)** | Obraz potrdi prijavo. |
| Stran **Senzorji**, **Zaženi program** | Izpiše se rezultat iskanja SVM (potrebna sta vsaj dva profila). |
| Stran **Senzorji**, **Zaženi analizo** (Paketna analiza senzorjev) | Izpis gruče, nato preglednica naprav z razdaljo, hitrostjo in možnimi padci. |
| Stran **Senzorji**, **Zaženi zajem poti** | Izpis gruče s številom gora in poti po procesih; poti so nato na strani **Izberi pot**. |
| Opravilo z dvema računalnikoma | `[GRUCA] Racunam na dveh racunalnikih.` in na koncu vrstice `[POVZETEK]` za `master` in `pc2`. |
| Na PC 2 `docker compose -f compose.pc2.yaml down`, nato opravilo | `Drugi racunalnik ni dosegljiv, racunam samo na tem.` |
| Med daljšim opravilom izvlecite kabel | `Povezava z drugim racunalnikom se je prekinila, ponavljam samo na tem.` |

Registracija z **Vzpostavi 2FA** je tudi v mobilni aplikaciji (zagon opisuje `README.md` v korenski mapi).

## 5. Pogoste težave

| Težava | Rešitev |
| --- | --- |
| Docker: `Virtualization is disabled in firmware` | `shutdown /r /fw /t 0`, v BIOS vklopite Intel VT-x ali AMD SVM Mode. |
| Po stalnem naslovu ni interneta | Povrnite samodejne nastavitve (ukazi v 6. poglavju). |
| Tunel se ne vzpostavi | Na PC 1 `powershell -Command "Test-NetConnection 192.168.50.2 -Port 2222"` mora izpisati `TcpTestSucceeded : True`. Sicer preverite kabel, naslova, pravilo požarnega zidu in ali delavec na PC 2 teče. |
| `start-system.ps1` javi, da so vrata 27017 zasedena | Teče lokalni MongoDB: `net stop MongoDB` (cmd kot skrbnik). |
| `exited on signal 9 (Killed)` | Zmanjkalo je pomnilnika. Zaprite druge programe ali zmanjšajte `--velikosti`, in sporočite Andražu. |
| Zajem poti: `seznama gora s hribi.net ni mogoce prebrati` | PC 1 (vsebnik master) nima interneta ali hribi.net ne odgovarja. |
| Analiza senzorjev: `v kolekciji mobileSensorReadings ni meritev` | Dodajte meritve (telefon ali `sensor_tasks.py generate`). Preverite, da teče `mongodb`. |
| Spremenila se je koda | Ponovite 2.1 in na PC 2 `docker load` ter `docker compose -f compose.pc2.yaml up -d`. |

## 6. Po koncu

PC 2:

```
docker compose -f compose.pc2.yaml down
```

PC 1:

```
del .env
docker compose up -d master
```

Oba, cmd kot skrbnik:

```
netsh interface ip set address name="Ethernet" dhcp
netsh interface ip set dns name="Ethernet" dhcp
ipconfig /renew
```
