"""The chronicle of one recorded operation, written from its records only.

  python story.py <run folder> <out folder> [--media media.json] [--why-tr text] [--why-en text] [--all]

Writes story.json, HIKAYE.md and STORY.md. Each entry names the run, the commit, the time, the vehicle, the task, the message that carried it, the record it comes from and, if media.json knows one, a picture and a place in a film.
media.json: [{"file", "run", "from", "to", "at" (seconds into the film where "from" is shown, films only), "speed"}]
"""
import argparse, collections, gzip, json, pathlib, re, sys

NAME = {"cf-demirag": "Demirağ", "cf-mavera": "Mavera", "cf-derun": "Derun", "cf-arazi": "Arazi", "GROUND": "Umut İstasyonu"}
NAME_EN = {**NAME, "GROUND": "Hope Station"}
PLACE = {"umut-istasyonu": "Umut İstasyonu", "kayip-iskele": "Kayıp İskele", "yamac-koyu": "Yamaç Köyü", "taskin-ovasi": "Taşkın Ovası", "karacam-koyu": "Karaçam Köyü", "cinar-adasi": "Çınar Adası", "darbogaz": "Darboğaz", "kayalik-gecit": "Kayalık Geçit",
         "sessiz-kiyi": "Sessiz Kıyı", "birlesim": "Birleşim", "son-gecis": "Son Geçiş", "karacam-vadisi": "Karaçam Vadisi", "sisli-gecit": "Sisli Geçit", "kirik-kopru": "Kırık Köprü", "tas-kopru": "Taş Köprü", "cinar-koprusu": "Çınar Köprüsü", "guney-koprusu": "Güney Köprüsü"}
WORLD = {"BridgeDown": ("{t} yıkıldı", "{t} is down"), "Rain": ("Sağanak başladı", "Heavy rain set in"), "Landslide": ("Heyelan oldu", "A landslide came down"), "Wind": ("Rüzgâr sertleşti", "The wind rose"), "Fog": ("Sis çöktü", "Fog came in"),
         "Flood": ("Taşkın dalgası geldi", "A flood wave arrived"), "Waves": ("Dalga büyüdü", "The waves grew"), "RfOutage": ("Telsiz kesildi", "The radio went silent"), "AcousticNoise": ("Su altı hattı gürültüye boğuldu", "Noise covered the acoustic link"),
         "GnssLost": ("{t} uydusuz kaldı", "{t} lost its satellites"), "GnssDegraded": ("{t} için uydu konumu bozuldu", "Satellite positions of {t} became poor"), "SensorLost": ("{t} çevre algılayıcısını yitirdi", "{t} lost a sensor"), "DelayedSensor": ("{t} ölçümleri gecikmeye başladı", "Measurements of {t} came late"),
         "EnergyDrop": ("{t} bataryasının bir bölümünü yitirdi", "{t} lost part of its battery"), "ActuatorWeak": ("{t} iticilerinden birinin gücü düştü", "A drive of {t} became weak")}
END = {"Rain": ("Yağmur dindi", "The rain stopped"), "Fog": ("Sis kalktı", "The fog lifted"), "Wind": ("Rüzgâr dindi", "The wind fell"), "RfOutage": ("Telsiz geri geldi", "The radio came back"), "Flood": ("Taşkın dalgası geçti", "The flood wave passed"), "SensorLost": ("{t} algılayıcısına yeniden kavuştu", "{t} has its sensor again"),
       "GnssLost": ("{t} uyduları yeniden gördü", "{t} sees satellites again"), "ActuatorWeak": ("{t} iticisi düzeldi", "The drive of {t} recovered")}
WORK = {"sweep": ("{p} çevresini tarıyor", "searches the area of {p}"), "search": ("{c} için arama yapıyor", "searches for {c}"), "deliver": ("{c} için malzeme götürüyor", "brings supplies for {c}"), "relay": ("röle yerine gidiyor", "goes to a relay post"), "sound": ("suyun derinliğini ölçüyor", "sounds the water"),
        "charge": ("güverte şarjı istiyor", "asks for a charge on the deck"), "land": ("güverte iniş yeri istiyor", "asks for a landing on the deck")}


def hms(t):
    return f"{int(t // 60):02d}:{int(t % 60):02d}"


def read(path):
    gz = path.with_name(path.name + ".gz")
    return gzip.open(gz, "rt", encoding="utf-8-sig") if gz.exists() else open(path, encoding="utf-8-sig")


def messages(run):
    """The messages of each type about each task, and the person reports, in order."""
    first, reports = collections.defaultdict(list), collections.defaultdict(list)
    for line in read(run / "messages.jsonl"):
        if '"what":"sent"' not in line or not any(f'"Type":"{k}"' in line for k in ("SupportCall", "SupportAward", "SupportAnswer", "PersonReport", "WayNotice")):
            continue
        m = json.loads(line); raw = m.get("raw", "")
        if m["Type"] == "PersonReport":
            reports[m["From"]].append((m["t"], m["MessageId"])); continue
        for c in re.findall(r'(?:CallId|NoticeId)\\*"\s*:\s*\\*"([^"\\]+)', raw):
            first[(m["Type"], c)].append((m["t"], m["MessageId"]))
    return first, reports


def chronicle(run, everything=False):
    run = pathlib.Path(run); s = json.load(open(run / "summary.json", encoding="utf-8")); first, reports = messages(run); out = []
    def msg(kind, task, t):
        """The last message of this kind about the task that was sent when the thing happened."""
        return next((i for at, i in reversed(first.get((kind, task), [])) if at <= t + 0.5), None)
    who = {"cf-demirag/aerial-camera": "cf-demirag", "cf-mavera/lidar": "cf-mavera", "cf-arazi/lidar": "cf-arazi"}

    def add(t, tr, en, source, vehicle=None, task=None, message=None, note="", weight=1):
        out.append(dict(atS=round(t, 2), clock=hms(t), tr=tr, en=en, vehicle=vehicle, task=task, message=message, source=source, note=note, weight=weight))
    add(0, "Operasyon başladı. Üç araç Umut İstasyonu'nda, Derun Kırık Köprü'nün yakınında", "The operation begins. Three vehicles at Hope Station, Derun near the broken bridge", "scenario.json", weight=3)
    kinds = {w["Id"]: w for w in s["WorldEvents"]}
    for line in open(run / "events.jsonl", encoding="utf-8-sig"):
        e = json.loads(line); k, t, sub, text = e["Kind"], e["T"], e["Subject"], e["Text"]; src = "events.jsonl"
        if k in ("event", "event-end") and sub in kinds:
            w = kinds[sub]; table = WORLD if k == "event" else END
            if w["Kind"] in table:
                x = who.get(w["Target"], w["Target"]); a, b = table[w["Kind"]]; add(t, a.format(t=NAME.get(x, PLACE.get(x, x))), b.format(t=NAME_EN.get(x, PLACE.get(x, x))), src, x if x in NAME else None, note=f"{sub}: {w['Kind']}", weight=2 if k == "event" else 1)
        elif k == "call":
            words = text.split(": ", 1)[1] if ": " in text else text; m = msg("SupportCall", "bul-" + sub, t + 30) or msg("SupportCall", "ulastir-" + sub, t + 30); add(t, f"İhbar: {words}", f"A call comes in ({sub}), {re.search(r'±([0-9.]+) m', text)[1]} m uncertain", src, "GROUND", sub, m, text, 3)
        elif k == "located":
            by = [v for v in NAME if v in text]; r = [i for v in by for i in reports[v] if i[0] <= t]; r = max(r)[1] if r else None
            add(t, f"{' ve '.join(NAME[v] for v in by)} kişinin yerini buldu ({sub})", f"{' and '.join(NAME[v] for v in by)} found where the person is ({sub})", src, by[0] if by else None, sub, r, text, 3)
        elif k == "case-followed": add(t, f"Akıntıyla sürüklenen kayık yeniden görüldü", "The drifting boat was seen again", src, None, sub, None, text, 1)
        elif k == "aground": add(t, "Sürüklenen kayık bir yere takıldı", "The drifting boat came to rest", src, None, sub, None, text, 2)
        elif k == "supplied":
            v = next((v for v in NAME if text.startswith(v)), None); d = re.search(r"at ([0-9.]+) m", text); add(t, f"{NAME.get(v)} malzemeyi ulaştırdı ({PLACE.get(sub, sub)})", f"{NAME.get(v)} handed the supplies over ({sub})", "summary.json, Deliveries", v, text.split(" for ")[-1], None, f"{d[1]} m uzaktan, 10 s durarak" if d else text, 4)
        elif k == "way" and "blocked" in text: 
            v = text.split("seen by ")[-1]; add(t, f"{NAME.get(v, v)} yolun kapalı olduğunu gördü", f"{NAME.get(v, v)} saw that the way is blocked", src, v, sub, msg("WayNotice", sub, t), text, 1)
        elif k in ("charge-begin", "charge-end"):
            deck = "istasyon" not in text; wh = re.search(r"([0-9.]+) Wh", text)[1]; a = ("Mavera'nın güvertesinde" if deck else "istasyonda", "on the deck of Mavera" if deck else "at the station")
            add(t, f"Demirağ {a[0]} {'şarja başladı' if k.endswith('begin') else 'şarjı bitirdi'} ({wh.replace('.', ',')} Wh)", f"Demirağ {'begins to charge' if k.endswith('begin') else 'ends its charge'} {a[1]} ({wh} Wh)", src, sub, None, None, text, 3 if deck else 1)
        elif k == "deck" and (text.startswith("Contact") or text.startswith("Clamped") or text.startswith("Released") or text.startswith("Left")):
            word = text.split(" ", 1)[0]; prev = [o for o in out if o["note"].startswith(word) and t - o["atS"] < 30]
            if not prev: a = {"Contact": ("Demirağ Mavera'nın güvertesine değdi", "Demirağ touched the deck of Mavera"), "Clamped": ("Güverte kilidi Demirağ'ı tuttu", "The deck clamp holds Demirağ"), "Released": ("Kilit açıldı", "The clamp opened"), "Left": ("Demirağ güverteden ayrıldı", "Demirağ left the deck")}[word]; add(t, *a, src, sub, None, None, text, 4)
        elif k == "recall": add(t, f"{NAME.get(sub, sub)} eve çağrıldı", f"{NAME.get(sub, sub)} was called home", src, sub, None, None, text, 2)
        elif k == "lost": add(t, f"{NAME.get(sub, sub)} aracından 5 dakikadır ses yok", f"{NAME.get(sub, sub)} has been silent for 5 minutes", src, sub, None, None, text, 3)
        elif k in ("Collision", "Grounding", "NearMiss"): a = {"Collision": ("çarptı", "hit something"), "Grounding": ("karaya oturdu ya da suya girdi", "ran aground or into the water"), "NearMiss": ("bir engelin çok yakınından geçti", "passed very close to something")}[k]; add(t, f"{NAME.get(sub, sub)} {a[0]}", f"{NAME.get(sub, sub)} {a[1]}", src, sub, None, None, text, 4 if k != "NearMiss" else 2)
        elif k == "phase" and sub == "Return": add(t, "Görev süresi doldu, araçlar eve dönüyor", "Time is up, the vehicles go home", src, weight=3)
        elif k == "case-closed" and not text.startswith("Served"): a, b = (("yardım ulaştırılamadı", "was not reached") if text.startswith("Unreached") else ("orada kimse bulunmadı", "nobody was there")); add(t, f"{sub}: {a}", f"{sub}: {b}", src, None, sub, None, text, 2)
    for x in s["Supports"]:
        c = x["Call"]; task = c["CallId"]; place = PLACE.get(task.split("-", 1)[-1], task.split("-", 1)[-1]); owner = None
        said = set()
        for q in x["Steps"]:
            if q["By"] in NAME and q["By"] != "GROUND" and (q["State"] == "Accepted" or (q["State"] in ("Assisting", "EnRoute") and owner != q["By"])):
                a, b = WORK.get(c["Kind"], (f"{c['Kind']} işini aldı", f"took {c['Kind']}")); taken = owner and owner != q["By"]; m = msg("SupportAward", task, q["AtS"]); txt = a.format(p=place, c=task.split("-", 1)[-1]), b.format(p=place, c=task.split("-", 1)[-1])
                if c["Kind"] == "return": continue
                add(q["AtS"], f"{NAME[q['By']]} {txt[0]}" + (f"; işi {NAME[owner]} bırakmıştı" if taken else ""), f"{NAME[q['By']]} {txt[1]}" + (f", taking over from {NAME[owner]}" if taken else ""), "summary.json, Supports", q["By"], task, m, f"durum {q['State']}, revizyon {c['Revision']}", 3 if taken or c["Kind"] in ("relay", "deliver") else 2); owner = q["By"]
            elif q["State"] == "Evaluating" and q["By"] in NAME and q["By"] != "GROUND" and c["Kind"] in ("deliver", "relay", "land", "charge") and q["Reason"] and (q["By"], re.sub(r"\d+", "", q["Reason"])) not in said and re.match(r"ENERGY|TOO_LATE|NO_WAY|SENSOR_LOST|BOGGED|LOCAL_ENERGY|NOT_HOME", q["Reason"]):
                said.add((q["By"], re.sub(r"\d+", "", q["Reason"]))); m = msg("SupportCall", task, q["AtS"]); add(q["AtS"], f"{NAME[q['By']]} {task} işini reddetti: {q['Reason']}", f"{NAME[q['By']]} refused {task}: {q['Reason']}", "summary.json, Supports", q["By"], task, m, "aracın kendi hesabı", 1)
    served = sum(1 for p in s["Deliveries"] if not p["Again"]); end = s["SimSeconds"]
    add(end, f"Operasyon bitti. {served} kişiye malzeme ulaştı", f"The operation ends. Supplies reached {served} people", "summary.json, evaluation.json", weight=4)
    out.sort(key=lambda e: e["atS"]); return s, [e for e in out if everything or e["weight"] > 1]


def main():
    sys.stdout.reconfigure(encoding="utf-8"); p = argparse.ArgumentParser(); p.add_argument("run"); p.add_argument("out"); p.add_argument("--media"); p.add_argument("--why-tr", default=""); p.add_argument("--why-en", default=""); p.add_argument("--title-tr", default=""); p.add_argument("--title-en", default=""); p.add_argument("--all", action="store_true"); a = p.parse_args()
    s, items = chronicle(a.run, a.all); media = json.load(open(a.media, encoding="utf-8")) if a.media else []; out = pathlib.Path(a.out); out.mkdir(parents=True, exist_ok=True)
    for e in items:
        for m in media:
            if m["run"] != s["RunId"]: continue
            if "at" in m and "film" not in e and m["from"] <= e["atS"] <= m["to"]: e["film"] = m["file"]; e["filmAt"] = hms(m["at"] + (e["atS"] - m["from"]) / (m.get("speed") or 1))
            if "at" not in m and "picture" not in e and abs(m["from"] - e["atS"]) < 20 and (not m.get("vehicle") or m["vehicle"] == e["vehicle"]): e["picture"] = m["file"]
    ev = json.load(open(pathlib.Path(a.run) / "evaluation.json", encoding="utf-8")) if (pathlib.Path(a.run) / "evaluation.json").exists() else {}
    head = dict(run=s["RunId"], commit=s["GitCommit"], scenario=s["ScenarioId"], seed=s["Seed"], group=s["ReliefMode"], seconds=s["SimSeconds"], result=ev.get("Result", s["TerminalStatus"]), served=ev.get("Served"), persons=ev.get("Persons"), titleTr=a.title_tr or s["RunId"], titleEn=a.title_en or s["RunId"], whyTr=a.why_tr, whyEn=a.why_en)
    json.dump(dict(head, items=items), open(out / "story.json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    for lang, name in (("tr", "HIKAYE.md"), ("en", "STORY.md")):
        L = lambda x, y: x if lang == "tr" else y
        t = [f"# {L('Görev günlüğü', 'Mission log')}: {head['run']}", "", L("Yalnız benzetim. Her satır kayıttan okunur; önceden yazılmış olay yoktur.", "Simulation only. Each line is read from the record; no event was written beforehand."), "",
             f"{L('Koşu', 'Run')} `{head['run']}` · {L('sürüm', 'commit')} `{head['commit']}` · {L('tohum', 'seed')} {head['seed']} · {L('sonuç', 'result')} {head['result']}, {head['served']}/{head['persons']}", ""]
        if head["whyTr" if lang == "tr" else "whyEn"]: t += [f"**{L('Neden bu koşu', 'Why this run')}:** {head['whyTr' if lang == 'tr' else 'whyEn']}", ""]
        t += ["| " + " | ".join(L(["Süre", "Ne oldu", "Araç", "Görev", "Mesaj", "Kaynak", "Görüntü", "Teknik"], ["Time", "What happened", "Vehicle", "Task", "Message", "Source", "Picture", "Technical"])) + " |", "|" + "---|" * 8]
        for e in items: t.append("| " + " | ".join([e["clock"], f"**{e[lang]}**" if e["weight"] > 2 else e[lang], (NAME if lang == "tr" else NAME_EN).get(e["vehicle"], "–"), e["task"] or "–", e["message"] or "–", e["source"], ", ".join(x for x in (e.get("picture"), e.get("film") and f"{e['film']} {e['filmAt']}") if x) or "–", e["note"].replace("|", "/") or "–"]) + " |")
        (out / name).write_text("\n".join(t) + "\n", encoding="utf-8")
    print(head["run"], len(items), "entries,", sum(1 for e in items if e["message"]), "with a message")


if __name__ == "__main__":
    main()
