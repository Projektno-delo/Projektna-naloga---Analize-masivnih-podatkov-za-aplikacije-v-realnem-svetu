# Porazdeljeno procesiranje: zagon in testiranje

Augmentacija slik in iskanje parametrov SVM tečeta na gruči (C++ z OpenMPI in OpenMP, obdelava slik v Pythonu).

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
