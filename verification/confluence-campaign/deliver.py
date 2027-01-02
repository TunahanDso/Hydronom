"""Builds the delivery folder. Big files are hard links to the lab archive, so nothing is stored twice.

  python deliver.py <deliver.json>

deliver.json: root, repo, lab, studio (package folder), commit, date, campaigns {name: folder}, showcase {name: run folder}, checks (folder with logs), p09 (delivery folder of P09), clean (true: rebuild tables and documents only).
"""
import hashlib, json, os, pathlib, shutil, sys

C = json.load(open(sys.argv[1], encoding="utf-8")); R = pathlib.Path(C["root"]); REPO = pathlib.Path(C["repo"]); LAB = pathlib.Path(C["lab"])
FOLDERS = "00_START_HERE 01_STUDIO 02_SCENARIOS 03_WORLD 04_SCREENSHOTS 05_VIDEOS 06_FILMS 07_TELEMETRY 08_GRAPHS 09_EXPERIMENTS 10_TECHNICAL_REPORT 11_MISSION_STORY 12_FAILURE_ANALYSIS 13_HARDWARE_READINESS 14_REPRODUCTION 15_PUBLICATION_ASSETS 16_TEST_RESULTS 17_MANIFEST 18_P09_HISTORICAL".split()


def put(a, b, link=False):
    a, b = pathlib.Path(a), pathlib.Path(b); b.parent.mkdir(parents=True, exist_ok=True)
    if b.exists(): b.unlink()
    if link: os.link(a, b)
    else: shutil.copy2(a, b)


def tree(a, b, link=False, only=None):
    n = 0
    for f in sorted(pathlib.Path(a).rglob("*")):
        if f.is_file() and not f.name.startswith(".") and (only is None or only(f)): put(f, pathlib.Path(b) / f.relative_to(a), link); n += 1
    return n


def write(name, text): p = R / name; p.parent.mkdir(parents=True, exist_ok=True); p.write_text(text.strip() + "\n", encoding="utf-8")


def sha(p):
    h = hashlib.sha256()
    with open(p, "rb") as f:
        for b in iter(lambda: f.read(1 << 20), b""): h.update(b)
    return h.hexdigest()


def main():
    sys.stdout.reconfigure(encoding="utf-8"); made = {}
    for f in FOLDERS: (R / f).mkdir(parents=True, exist_ok=True)
    for f in (REPO / "scripts/confluence").iterdir(): put(f, R / "00_START_HERE" / f.name)
    if C.get("studio"): made["01_STUDIO"] = tree(C["studio"], R / "01_STUDIO", link=True)
    for name, run in C["showcase"].items():
        run = pathlib.Path(run); made["run " + name] = tree(run, R / "07_TELEMETRY" / run.name, link=True); put(run / "scenario.json", R / "02_SCENARIOS" / f"{run.name}.scenario.json"); put(run / "scene.json", R / "03_WORLD" / f"{run.name}.scene.json")
    for name, folder in C["campaigns"].items():
        folder = pathlib.Path(folder); made["campaign " + name] = tree(folder, R / "09_EXPERIMENTS" / name, only=lambda f: f.parent == folder and f.suffix in (".csv", ".json", ".md"))
    for f in ("MISSION_OUTCOME_ANALYSIS.md", "P12_FAILURE_REGISTER.md"): put(REPO / "docs/confluence" / f, R / "12_FAILURE_ANALYSIS" / f)
    put(REPO / "docs/confluence/HARDWARE_READINESS.md", R / "13_HARDWARE_READINESS/HARDWARE_READINESS.md")
    for f in sorted((REPO / "docs/confluence").iterdir()):
        if f.suffix in (".md", ".json"): put(f, R / "10_TECHNICAL_REPORT/documents" / f.name)
    tree(REPO / "verification/confluence-campaign", R / "14_REPRODUCTION/tools", only=lambda f: f.suffix == ".py" and "__pycache__" not in f.parts); put(LAB / "tools/lab.sh", R / "14_REPRODUCTION/lab.sh")
    if C.get("checks"): made["checks"] = tree(C["checks"], R / "16_TEST_RESULTS")
    if C.get("p09"):
        for f in sorted((pathlib.Path(C["p09"]) / "09_Reports").iterdir()): put(f, R / "18_P09_HISTORICAL" / f.name)
        write("18_P09_HISTORICAL/BENI_OKU.md", f"# P09 (önceki paket)\n\nRaporlar buradadır. Kayıtlar, filmler ve Studio kopyası ayrı teslim klasöründedir: `..\\..\\{pathlib.Path(C['p09']).name}`. İki sürümün sonuçları birbirine karıştırılmaz.\n\nReports of the earlier package. Records and films stay in their own folder, named above.")
    write("02_SCENARIOS/BENI_OKU.md", "# Senaryolar\n\nHer dosya bir koşunun tam senaryosudur: havza, kişiler, olaylar, araçlar. Aynı senaryo tohumdan yeniden üretilir; `00_START_HERE\\Run-Confluence.ps1 -Weather storm -Seed 28` bir koşuyu baştan uçurur.\n\nEach file is the full scenario of one run. The seed makes it again.")
    write("03_WORLD/BENI_OKU.md", "# Dünya\n\nHavza 1,6 km'dir ve tohumdan üretilir. Gerçek bir yer değildir; akıntı ve arazi değerleri hiçbir yerde ölçülmemiştir. Her dosya bir koşunun sahnesidir: arazi, nehir ağı, yerler, köprüler, yollar. Studio bu dosyayı okuyarak çizer.\n\nThe basin is made from a seed. It is not a real place and nothing in it was measured.")
    write("07_TELEMETRY/BENI_OKU.md", "# Kayıtlar\n\nBuradaki koşular Studio'da açılır: `00_START_HERE\\Start-Confluence.ps1 -Replay <klasör>`.\n\n| Dosya | İçinde |\n|---|---|\n| `frames.jsonl.gz` | 0,5 s arayla bütün dünya ve araçlar. Gerçek zamanlı koşuda sıkıştırılmamış ve her 0,05 s'de bir |\n| `events.jsonl` | Olaylar, kararlar |\n| `messages.jsonl.gz` | Her mesajın gönderilişi ve alınışı |\n| `summary.json`, `evaluation.json` | Özet ve bağımsız hakem |\n| `node-*.json` | Her aracın kendi sonucu |\n\n" + f"Bütün kampanyaların ham kayıtları laboratuvar arşivindedir: `..\\..\\{LAB.name}`. Tabloları `09_EXPERIMENTS` içindedir.\n\n" + "\n".join(f"- **{k}**: `{pathlib.Path(v).name}`" for k, v in C["showcase"].items()))
    write("14_REPRODUCTION/BENI_OKU.md", f"""# Yeniden üretme / Reproduction

Sürüm `{C['commit']}`, dal `development/operation-confluence-p12`.

```
git checkout {C['commit']}
dotnet build Hydronom.sln -c Release
cargo build --release --manifest-path hydrust/Cargo.toml
```

| Kampanya | Komut |
|---|---|
| Ana | `Hydronom.FleetSim campaign confluence --seeds 27,28,29,30,31,32,33,34,35,36,37,38,39 --variants normal,storm,torrent --groups A,B,C,D --out main` |
| Karma arıza | `Hydronom.FleetSim campaign mixed-faults --seeds 27,28,29,30,31 --out faults` |
| Sensör | `Hydronom.FleetSim campaign basin-sensors --seeds 1,2,3,4 --out sensors` |
| Enerji | `Hydronom.FleetSim campaign basin-energy --seeds 1,2,3,4 --out energy` |
| Güverte | `Hydronom.FleetSim campaign decks --seeds 1,2,3,4 --out decks` |
| Röle | `Hydronom.FleetSim campaign relays --seeds 1,2,3,4 --out relays` |
| Arızasız eşler | `Hydronom.FleetSim campaign confluence --seeds 1,2,3,4 --variants normal --groups D --out baseline` |
| Deniz görevleri | `Hydronom.FleetSim campaign missions --seeds 1,2 --twins Disabled --out sea-missions` |
| Deniz, itici arızası | `Hydronom.FleetSim campaign drive-faults --seeds 3 --out sea-drives` |
| Deniz, iniş | `Hydronom.FleetSim campaign landings --seeds 1 --out sea-landings` |
| Nedenler | `Hydronom.FleetSim causes main` |

`--parallel 6` ile altı görev yan yana uçar. Yarım kalan kampanya aynı komutla sürer; biten koşu yeniden uçurulmaz. İstatistik: `tools/analyze.py`, grafikler: `tools/figures.py`, hikâye: `tools/story.py`, rapor: `tools/report.py`, hız karşılaştırması: `tools/speeds.py`.""")
    write("00_START_HERE/BENI_OKU.md", f"""# Birleşen Nehirler / Operation Confluence

Dört otonom araç, bir sel vadisinde altı kişiye yardım ulaştırmaya çalışıyor. Her şey benzetimdir; hiçbir araç sahaya hazır değildir.

1. **Studio'yu açın:** `BASLAT.cmd` dosyasına çift tıklayın. Kurulum gerekmez.
2. **Bir kaydı izleyin:** `Start-Confluence.ps1 -Replay ..\\07_TELEMETRY\\{pathlib.Path(next(iter(C['showcase'].values()))).name}`
3. **Yeni bir görev uçurun:** `Run-Confluence.ps1 -Weather storm -Seed 28`
4. **Raporu okuyun:** `..\\10_TECHNICAL_REPORT\\RAPOR.html`
5. **Filmler:** `..\\06_FILMS`

| Klasör | İçinde |
|---|---|
| `01_STUDIO` | Kurulumsuz Studio ve benzetim |
| `02_SCENARIOS`, `03_WORLD` | Senaryolar ve havza |
| `04_SCREENSHOTS`, `05_VIDEOS`, `06_FILMS` | Görüntüler; hepsi kayıtlardan çizildi |
| `07_TELEMETRY` | Studio'da açılan seçilmiş koşular |
| `08_GRAPHS`, `09_EXPERIMENTS` | Grafikler ve bütün kampanyaların tabloları |
| `10_TECHNICAL_REPORT` | HTML ve PDF rapor, belgeler |
| `11_MISSION_STORY` | Dört görevin dakika dakika hikâyesi |
| `12_FAILURE_ANALYSIS`, `13_HARDWARE_READINESS` | Başarısızlıklar ve donanıma uzaklık |
| `14_REPRODUCTION`, `16_TEST_RESULTS`, `17_MANIFEST` | Yeniden üretme, testler, dosya özetleri (`Verify-Confluence.ps1`) |
| `15_PUBLICATION_ASSETS` | Paylaşıma hazır küçük paket ve kullanılabilecek iddialar |
| `18_P09_HISTORICAL` | Önceki paketin raporları |

Benzetim, otonomi ve HydRust sürümü `{C['commit']}`. Studio'nun görünümü `{C['display']}`: aynı sürüm, yalnız ekran düzeltmeleri fazla. {C['date']}

Double-click `BASLAT.cmd` to open Studio. Everything is a simulation; no vehicle is ready for the field.""")
    files = sorted(p for p in R.rglob("*") if p.is_file() and p.parent != R / "17_MANIFEST"); rows = []
    for p in files: rows.append((sha(p), p.stat().st_size, p.relative_to(R).as_posix()))
    (R / "17_MANIFEST/SHA256SUMS").write_text("".join(f"{h}  {n}\n" for h, _, n in rows), encoding="utf-8", newline="\n")
    size = {f: [sum(1 for r in rows if r[2].startswith(f + "/")), sum(r[1] for r in rows if r[2].startswith(f + "/"))] for f in FOLDERS}; json.dump({"commit": C["commit"], "date": C["date"], "files": len(rows), "bytes": sum(r[1] for r in rows), "folders": {k: {"files": a, "bytes": b} for k, (a, b) in size.items()}, "showcase": {k: pathlib.Path(v).name for k, v in C["showcase"].items()}}, open(R / "17_MANIFEST/MANIFEST.json", "w", encoding="utf-8"), indent=1, ensure_ascii=False)
    print(made); [print(f"{k:24s} {a:6d} files {b / 1e6:9.1f} MB") for k, (a, b) in size.items()]


if __name__ == "__main__":
    main()
