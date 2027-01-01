"""Chooses the pictures of the delivery from records and writes the plan that Studio draws.

  python shots.py <shots.json> <plan.json> <manifest.json>

shots.json: {"out": folder, "runs": {"good": run, "deck": run, "storm": run, "torrent": run, "fault": run, "relay": run}, "lab": campaign folder}
Times are looked up in the record by what a vehicle was doing, so the same list works for any run. A picture whose moment never happened is left out and named.
"""
import gzip, json, math, pathlib, sys

F, M, U, A = "cf-demirag", "cf-mavera", "cf-derun", "cf-arazi"
CATS = {"world": ("Dünya ve harita", "World and map"), "demirag": ("Demirağ", "Demirağ"), "mavera": ("Mavera", "Mavera"), "derun": ("Derun", "Derun"), "arazi": ("Arazi", "Arazi"), "joint": ("Ortak operasyon", "Joint operation"), "deck": ("Mobil iniş ve enerji", "Landing and energy"), "talk": ("Haberleşme", "Communication"), "studio": ("Studio panelleri", "Studio panels"), "fault": ("Arıza ve toparlanma", "Faults and recovery"), "result": ("Sonuç ekranları", "Results")}


class Run:
    def __init__(self, folder):
        self.folder = pathlib.Path(folder); self.id = self.folder.name; cache = self.folder / ".shots.json"; f = self.folder / "frames.jsonl.gz"
        self.f = []; nxt = 0
        for line in (gzip.open(f, "rt", encoding="utf-8") if f.exists() else open(self.folder / "frames.jsonl", encoding="utf-8-sig")):
            i = line.find('"T":'); t = float(line[i + 4:line.find(",", i)])
            if t < nxt: continue
            nxt = t + 1; q = json.loads(line); self.f.append((t, {v["Id"]: (v["Position"]["X"], v["Position"]["Y"], v["Position"]["Z"], (v.get("Detail") or {}).get("Activity"), math.hypot(v["Velocity"]["X"], v["Velocity"]["Y"]), v.get("GroundZ") or 0) for v in q["Vehicles"]}, q["Basin"]))
        self.ev = [json.loads(l) for l in open(self.folder / "events.jsonl", encoding="utf-8-sig") if '"message"' not in l[:160]]; self.s = json.load(open(self.folder / "summary.json", encoding="utf-8")); self.scene = json.load(open(self.folder / "scene.json", encoding="utf-8-sig"))
        self.place = {p["Id"]: (p["X"], p["Y"]) for p in [*self.scene["Basin"]["Places"], *self.scene["Basin"]["Bridges"]]}; self.end = self.f[-1][0]

    def where(self, v, at): return [round(c, 1) for c in min(self.f, key=lambda q: abs(q[0] - at))[1][v][:3]]

    def gate(self):
        """Between the pier and the road: three of the four start here, Derun waits by the broken bridge."""
        (a, b, _), (c, d, _) = self.where(M, 0), self.where(A, 0); return [a + 0.68 * (c - a), b + 0.68 * (d - b), 2]

    def doing(self, v, *what, nth=0, into=0.5, least=3):
        """A moment inside the nth stretch in which the vehicle did this; "into" is the share of the stretch."""
        runs, start = [], None
        for t, x, _ in [*self.f, (self.end + 1, {}, None)]:
            on = x.get(v, (0,) * 4)[3] in what
            if on and start is None: start = t
            if not on and start is not None:
                if t - start >= least: runs.append((start, t - 1))
                start = None
        if len(runs) <= nth: return None
        a, b = runs[nth]; return a + (b - a) * into

    def best(self, v, key, what=None):
        """The moment with the largest value of key(x, y, z, speed, groundZ)."""
        c = [(key(x[v][0], x[v][1], x[v][2], x[v][4], x[v][5]), t) for t, x, _ in self.f if what is None or x[v][3] in what]; return max(c)[1] if c else None

    def near(self, v, place, within=45, nth=0, what=None):
        """The nearest moment to a place, or None when the vehicle never came that close."""
        px, py = self.place[place] if isinstance(place, str) else place; c = [(math.hypot(x[v][0] - px, x[v][1] - py), t) for t, x, _ in self.f if what is None or x[v][3] in what]; d, t = min(c, default=(1e9, 0)); return t if d <= within else None

    def event(self, kind, text="", nth=0, after=0):
        c = [e["T"] for e in self.ev if e["Kind"] == kind and text in e["Subject"] + " " + e["Text"]]; return c[nth] + after if len(c) > nth else None

    def world(self, kind, after=60):
        c = [w for w in self.s["WorldEvents"] if w["Kind"] == kind]; return c[0]["StartS"] + after if c else None

    def most(self, key):
        return max(self.f, key=lambda f: f[2].get(key) or 0)[0]

    def both(self, a, b, within=60, flying=False, after=120):
        """The moment after the start at which two vehicles are nearest to each other."""
        c = [(math.hypot(x[a][0] - x[b][0], x[a][1] - x[b][1]), t) for t, x, _ in self.f if t > after and (not flying or x[a][2] - x[a][5] > 8)]; d, t = min(c, default=(1e9, 0)); return t if d <= within else None


def shots(r):
    """(category, run, time, camera, vehicle, options, Turkish, English)"""
    g, k, s, t, e, y = (r[n] for n in ("good", "deck", "storm", "torrent", "fault", "relay")); L = []
    def add(cat, run, at, cam, v, tr, en, **o):
        if cam == "Top" and v and run is not None and at is not None: x, y, z = run.where(v, at); cam = "Free"; o = dict(LookAt=[x, y, z], Yaw=0, Pitch=80, **o)
        if run is not None: L.append((cat, run, at, cam, v, o, tr, en))
    P = dict(Panels=True); look = lambda run, p, z=0: [*run.place[p], z]
    # world 13
    add("world", g, 20, "Top", None, "Havzanın tamamı, görev başlarken", "The whole basin at the start", Distance=1500)
    add("world", g, 300, "Free", None, "Umut İstasyonu ve nehir", "Hope Station and the river", LookAt=look(g, "umut-istasyonu"), Distance=190, Yaw=35, Pitch=24)
    add("world", g, 300, "Free", None, "Yamaç Köyü", "The village on the slope", LookAt=look(g, "yamac-koyu"), Distance=230, Yaw=210, Pitch=22)
    add("world", g, 300, "Free", None, "Çınar Adası, nehrin ortasında", "Çınar Island in the river", LookAt=look(g, "cinar-adasi"), Distance=260, Yaw=120, Pitch=26)
    add("world", g, 300, "Free", None, "Birleşim: üç kolun buluştuğu yer", "Where the three arms meet", LookAt=look(g, "birlesim"), Distance=420, Yaw=10, Pitch=28)
    add("world", g, 300, "Free", None, "Kırık Köprü", "The broken bridge", LookAt=look(g, "kirik-kopru", 3), Distance=110, Yaw=60, Pitch=16)
    add("world", g, 300, "Free", None, "Çınar Köprüsü", "Çınar Bridge", LookAt=look(g, "cinar-koprusu", 3), Distance=95, Yaw=20, Pitch=14)
    add("world", g, 300, "Free", None, "Karaçam Vadisi'nin dağ yolu", "The mountain road of Karaçam", LookAt=look(g, "karacam-vadisi", 20), Distance=330, Yaw=300, Pitch=24)
    add("world", s, s and s.most("RainMmPerHour"), "Free", None, "Sağanak altında birleşim", "Heavy rain where the rivers meet", LookAt=s and look(s, "birlesim"), Distance=330, Yaw=150, Pitch=18)
    add("world", s, s and s.world("Fog", 200), "Free", None, "Sis, Umut İstasyonu", "Fog at Hope Station", LookAt=s and look(s, "umut-istasyonu", 2), Distance=90, Yaw=300, Pitch=14)
    add("world", t, t and t.most("RiseM"), "Free", None, "Taşkın Ovası su altında", "The plain under water", LookAt=t and look(t, "taskin-ovasi"), Distance=300, Yaw=200, Pitch=24)
    add("world", t, t and t.most("RiseM"), "Top", None, "Sel doruktayken havza", "The basin at the height of the flood", Distance=1500)
    add("world", t, t and t.world("Landslide", 30), "Free", None, "Heyelandan sonra yamaç", "The slope after the landslide", LookAt=t and look(t, "yamac-koyu", 4), Distance=260, Yaw=80, Pitch=24)
    # demirag 11
    for i, (at, cam, tr, en, o) in enumerate([(g.doing(F, "Takeoff", into=0.6), "Follow", "Pistten kalkış", "Lift-off from the pad", dict(Distance=12)), (g.doing(F, "Transit", nth=0, into=0.5), "Side", "Kanat üstünde seyir", "On the wing", dict(Distance=11)), (g.doing(F, "Search", nth=0), "Follow", "Köyün üstünde arama", "Searching above the village", dict(Distance=26)), (g.doing(F, "LookCloser", nth=0), "Orbit", "Bir şey gördü, yaklaşıp bakıyor", "It saw something and looks closer", dict(Distance=16, Yaw=40)),
            (g.doing(F, "Transit", nth=2), "Cinematic", "Nehrin üstünden geçiş", "Across the river", {}), (g.doing(F, "Search", nth=2), "Onboard", "Araçtan görünüş", "View from the aircraft", {}), (g.best(F, lambda x, y_, z, v, gz: z - gz), "Follow", "En yüksek nokta", "The highest point", dict(Distance=22)), (g.doing(F, "LookCloser", nth=3), "Top", "Kişinin tam üstünde", "Right above the person", dict(Distance=70)),
            (g.doing(F, "Land", "LandApproach", nth=0), "Side", "Piste iniş", "Landing on the pad", dict(Distance=10)), (s and s.doing(F, "Search", nth=1), "Follow", "Yağmurda arama", "Searching in the rain", dict(Distance=24)), (t and t.doing(F, "Transit", nth=3), "Orbit", "Taşkın nehrin üstünde", "Above the flooded river", dict(Distance=18, Yaw=200))]): add("demirag", (s if "Yağmur" in tr else t if "Taşkın" in tr else g), at, cam, F, tr, en, **o)
    # mavera 11
    for at, run, cam, tr, en, o in [(g.doing(M, "Patrol", into=0.15), g, "Follow", "Mavera iskeleden ayrılıyor", "Mavera leaves the jetty", dict(Distance=16)), (g.doing(M, "Deliver", nth=0, into=0.4), g, "Side", "Malzemeyle akıntıda", "With supplies in the current", dict(Distance=13)), (g.near(M, "darbogaz", 140), g, "Follow", "Darboğaz", "The narrows", dict(Distance=24)), (g.near(M, "cinar-adasi", 160), g, "Cinematic", "Adanın çevresinde", "Around the island", {}),
            (g.doing(M, "HandOver", nth=0, least=2), g, "Orbit", "Kıyıdaki kişiye malzeme veriyor", "Handing supplies to a person on the shore", dict(Distance=17, Yaw=110)), (g.doing(M, "Patrol", nth=1), g, "Onboard", "Dümenden görünüş", "View from the bow", {}), (g.doing(M, "Deliver", nth=1), g, "Orbit", "Kayığa doğru", "Towards the drifting boat", dict(Distance=19, Yaw=220)), (s and s.doing(M, "Deliver", nth=0), s, "Side", "Fırtınada seyir", "In the storm", dict(Distance=14)),
            (t and t.doing(M, "Deliver", nth=0, into=0.7), t, "Follow", "Taşkın suyunda", "On the flood", dict(Distance=18)), (g.best(M, lambda x, y_, z, v, gz: v), g, "Side", "En yüksek sürat", "At its fastest", dict(Distance=12)), (g.near(M, "kayalik-gecit", 200), g, "Top", "Kıyının dibinde, yukarıdan", "Close to the shore, from above", dict(Distance=45))]: add("mavera", run, at, cam, M, tr, en, **o)
    # derun 10
    deep = lambda q: q and q.best(U, lambda x, y_, z, v, gz: -z)
    for at, run, cam, tr, en, o in [(g.doing(U, "WayToPassage"), g, "Underwater", "Derun yıkık köprüye gidiyor", "Derun goes to the fallen bridge", dict(Distance=3)), (g.doing(U, "Submerge", into=0.5), g, "Side", "Dalış", "Diving", dict(Distance=2.6)), (g.doing(U, "Sound", nth=0), g, "Underwater", "Nehir tabanı", "The bed of the river", dict(Distance=2.6)), (g.doing(U, "Sound", nth=1), g, "Side", "Köprünün altını ölçüyor", "Sounding below the bridge", dict(Distance=2.4)),
            (deep(g), g, "Underwater", "En derin nokta", "The deepest point", dict(Distance=2.2)), (g.doing(U, "Sound", nth=2), g, "Underwater", "Aşağıdan bakış", "Seen from below", dict(Distance=2.4, Yaw=150)), (g.doing(U, "Report", nth=0, least=1), g, "Underwater", "Yüzeyde raporunu veriyor", "Reporting at the surface", dict(Distance=2.6)), (s and s.doing(U, "Sound", nth=0), s, "Underwater", "Bulanık suda", "In muddy water", dict(Distance=2)), (t and t.doing(U, "Sound", nth=0), t, "Side", "Taşkında sualtı", "Under the flood", dict(Distance=1.8)), (g.doing(U, "WayHome"), g, "Underwater", "Dönüş", "The way home", dict(Distance=2.6))]: add("derun", run, at, cam, U, tr, en, **o)
    # arazi 11
    for at, run, cam, tr, en, o in [(g.doing(A, "Patrol", into=0.1), g, "Follow", "Arazi yola çıkıyor", "Arazi sets out", dict(Distance=6)), (g.near(A, "cinar-koprusu", 30), g, "Side", "Çınar Köprüsü'nden geçiş", "Across Çınar Bridge", dict(Distance=9)), (g.doing(A, "Deliver", nth=0, into=0.5), g, "Follow", "Malzemeyle yolda", "On the road with supplies", dict(Distance=6)), (g.doing(A, "HandOver", nth=0, least=2), g, "Orbit", "Malzemeyi veriyor", "Handing the supplies over", dict(Distance=8, Yaw=140)),
            (g.best(A, lambda x, y_, z, v, gz: gz), g, "Cinematic", "Yolun en yüksek yeri", "The highest point of the road", {}), (g.doing(A, "Deliver", nth=1, into=0.35), g, "Side", "Nehir kıyısındaki yol", "The road along the river", dict(Distance=7)), (g.near(A, "guney-koprusu", 30), g, "Follow", "Güney Köprüsü", "The southern bridge", dict(Distance=8)), (g.near(A, "karacam-koyu", 130), g, "Follow", "Karaçam Köyü'ne varış", "Arriving at Karaçam", dict(Distance=9)),
            (s and s.doing(A, "Deliver", nth=0, into=0.5), s, "Follow", "Yağmurda çamurlu yol", "A muddy road in the rain", dict(Distance=6)), (t and t.doing(A, "Deliver", "WayHome", nth=0, into=0.8), t, "Side", "Yükselen suyun yanında", "Beside the rising water", dict(Distance=8)), (g.doing(A, "Deliver", nth=0, into=0.8), g, "Onboard", "Araçtan görünüş", "View from the vehicle", {})]: add("arazi", run, at, cam, A, tr, en, **o)
    # joint 13
    add("joint", g, 4, "Free", None, "Üç araç istasyondan yola çıkıyor, Derun yıkık köprünün yakınında", "Three set out from the station, Derun is near the broken bridge", LookAt=g.gate(), Distance=46, Yaw=40, Pitch=26); add("joint", g, 30, "Fleet", None, "İlk dakika", "The first minute")
    for n, (run, at, tr, en) in enumerate([(g, g.both(F, A, 70, True), "Demirağ, Arazi'nin üstünden geçiyor", "Demirağ passes above Arazi"), (g, g.both(F, M, 70, True), "Demirağ ve Mavera", "Demirağ and Mavera"), (g, g.both(M, U, 80), "Mavera ve Derun aynı suda", "Mavera and Derun in the same water")]): add("joint", run, at, "Follow", (A, M, M)[n], tr, en, Distance=26)
    for i, tr, en in ((0, "Yardım ulaştı: ilk kişi", "Help arrived: the first person"), (1, "Yardım ulaştı: ikinci kişi", "Help arrived: the second person"), (2, "Yardım ulaştı: üçüncü kişi", "Help arrived: the third person")):
        d = [x for x in g.s["Deliveries"] if not x["Again"]]; add("joint", g, d[i]["AtS"] - 3 if len(d) > i else None, "Follow", d[i]["VehicleId"] if len(d) > i else A, tr, en, Distance=15)
    add("joint", g, g.end * 0.35, "Free", None, "Görevin ortasında havza", "The basin in the middle of the mission", LookAt=look(g, "birlesim"), Distance=900, Yaw=200, Pitch=38); add("joint", g, g.event("phase", "Return", after=40), "Fleet", None, "Dönüş başladı", "The way home"); add("joint", s, s and s.end * 0.4, "Fleet", None, "Fırtınada filo", "The fleet in the storm"); add("joint", t, t and t.end * 0.5, "Fleet", None, "Selde filo", "The fleet in the flood"); add("joint", g, g.end * 0.3, "Fleet", None, "Dört görünüm yan yana", "Four views side by side", Split=True, **P)
    # deck 11
    if k:
        c = k.event("deck", "Clamped"); q = k.event("deck", "Contact")
        for at, cam, v, tr, en, o in [(k.doing(F, "Rendezvous"), "Follow", F, "Buluşmaya uçuş", "Flying to the meeting", dict(Distance=24)), (k.doing(F, "DeckTracking"), "Follow", F, "Güvertedeki işareti izliyor", "Following the mark on the deck", dict(Distance=16)), (k.doing(F, "Descending", into=0.3), "Side", M, "Alçalma", "Coming down", dict(Distance=14)), (k.doing(F, "Descending", into=0.85), "Orbit", M, "Son metreler", "The last metres", dict(Distance=11, Yaw=140)), (q and q + 0.5, "Side", M, "Temas", "Contact", dict(Distance=9)), (c and c + 2, "Orbit", M, "Kilit tuttu", "The clamp holds", dict(Distance=9, Yaw=230)),
                (k.doing(F, "Charging", "OnDeck", into=0.5), "Cinematic", M, "Güvertede şarj", "Charging on the deck", {}), (k.doing(M, "Charging", into=0.5), "Top", M, "Yukarıdan: uçak güvertede", "From above: the aircraft on the deck", dict(Distance=22)), (k.doing(F, "TakingOff", least=1, into=0.7), "Side", M, "Yeniden kalkış", "Lifting off again", dict(Distance=14))]: add("deck", k, at, cam, v, tr, en, **o)
        add("deck", k, c and c + 20, "Follow", M, "Güverte sayfası", "The deck page", Page="Docking", Distance=12, **P); add("deck", k, c and c + 40, "Follow", F, "Enerji sayfası, aktarım sürerken", "The energy page during the transfer", Page="Energy", Distance=14, **P)
    # talk 9
    call, ok = g.event("call", after=6), g.event("located", after=5)
    add("talk", g, call, "Fleet", None, "İhbar ve ilk teklifler", "A call and the first offers", Page="Talk", **P); add("talk", g, ok, "Follow", A, "Arazi işi kabul ediyor", "Arazi accepts the task", Page="Talk", Choice=A, Distance=10, **P); add("talk", g, g.end * 0.3, "Fleet", None, "Ağ: kim kimi duyuyor", "Network: who hears whom", Page="Network", **P); add("talk", s, s and s.world("RfOutage", 30), "Fleet", None, "Telsiz kesikken ağ", "The network while the radio is silent", Page="Network", **P); add("talk", t, t and t.end * 0.5, "Fleet", None, "Selde ağ", "The network in the flood", Page="Network", **P); add("talk", g, g.end * 0.55, "Follow", F, "Demirağ'ın konuşmaları", "What Demirağ says", Page="Talk", Choice=F, Distance=20, **P)
    if y: add("talk", y, y.doing(F, "Relay", into=0.3), "Follow", F, "Demirağ röle yerinde", "Demirağ on its relay post", Distance=26); add("talk", y, y.doing(F, "Relay", into=0.5), "Fleet", None, "Mesajlar röleden geçiyor", "Messages pass through the relay", Page="Network", **P); add("talk", y, y.doing(F, "Relay", into=0.1), "Fleet", None, "Röle isteği ve kabulü", "The relay is asked for and accepted", Page="Talk", Choice="GROUND", **P)
    # studio 9
    for page, tr, en, at, v in (("Live", "Canlı operasyon", "Live operation", 0.25, F), ("Map", "Harita", "Map", 0.45, None), ("Energy", "Enerji ve lojistik", "Energy and logistics", 0.5, M), ("Health", "Sensör sağlığı", "Sensor health", 0.4, A), ("Decision", "Karar inceleme", "Decision inspector", 0.33, F), ("Timeline", "Zaman çizelgesi", "Timeline", 0.9, None), ("World", "Dünya inceleme", "World inspector", 0.35, None), ("Lab", "Deney laboratuvarı", "Experiment lab", 0.5, None)):
        o = dict(Page=page, **P); 
        if v: o["Choice"] = v
        if page == "Lab": o["Choice"] = r["lab"]
        if page == "Live": o.pop("Choice", None)
        add("studio", g, g.end * at, "Follow" if v else "Fleet", v, tr, en, **o)
    add("studio", g, g.end * 0.2, "Follow", M, "İngilizce arayüz", "The screen in English", Language="en", **P)
    # fault 7
    if e or s:
        q = e or s
        for kind, tr, en, v, o in (("SensorLost", "Algılayıcı sustu, araç bekliyor", "The sensor is silent, the vehicle waits", None, dict(Page="Health", **P)), ("ActuatorWeak", "Zayıflayan itici", "A drive becomes weak", M, dict(Distance=14)), ("EnergyDrop", "Batarya kaybından sonra dönüş", "Going home after a battery loss", F, dict(Distance=18)), ("GnssLost", "Uydusuz seyir", "Without satellites", None, dict(Page="Health", **P)), ("RfOutage", "Telsiz kesildi, görev sürüyor", "No radio, the mission goes on", None, dict(Page="Talk", **P))):
            x = next((w for w in q.s["WorldEvents"] if w["Kind"] == kind), None); v = v or (x and x["Target"] or "").split("/")[0] or None; v = v if v in (F, M, U, A) else None
            if v and "Page" in o: o = dict(o, Choice=v)
            add("fault", q, x and x["StartS"] + 25, "Follow" if v else "Fleet", v, tr, en, **o)
        add("fault", t or q, (t or q).event("way", "blocked", after=3), "Follow", A, "Yol kapalı: Arazi durup bildiriyor", "The way is blocked: Arazi stops and reports", Distance=10); add("fault", q, q.end * 0.6, "Fleet", None, "Arızalı görevin zaman çizelgesi", "Timeline of a mission with faults", Page="Timeline", **P)
    # result 4
    for run, tr, en in ((g, "Hakemin sonucu: en başarılı koşu", "The referee's result: the best run"), (s, "Hakemin sonucu: fırtına", "The referee's result: storm"), (t, "Hakemin sonucu: sel", "The referee's result: torrent"), (e, "Hakemin sonucu: karma arıza", "The referee's result: mixed faults")): add("result", run, run and run.end, "Fleet", None, tr, en, Result=True, **P)
    return L


def main():
    sys.stdout.reconfigure(encoding="utf-8"); c = json.load(open(sys.argv[1], encoding="utf-8")); runs = {k: Run(v) if v else None for k, v in c["runs"].items()}; runs["lab"] = c["lab"]; n, plan, man, gone = {}, {}, [], []
    for cat, run, at, cam, v, o, tr, en in shots(runs):
        if at is None: gone.append(f"{cat}: {tr}"); continue
        n[cat] = n.get(cat, 0) + 1; file = f"{list(CATS).index(cat) + 1:02d}_{cat}/{cat}_{n[cat]:02d}.png"; at = round(max(0.5, min(at, run.end)), 1)
        shot = {"Record": str(run.folder).replace("\\", "/"), "File": file, "From": at, "Camera": cam, "Panels": False, **{k: x for k, x in o.items() if x is not None}}
        if v: shot["Vehicle"] = v
        if not shot["Panels"]: shot["Title"] = tr; shot["Subtitle"] = f"{run.id}, {int(at // 60):02d}:{int(at % 60):02d}, benzetim"
        plan.setdefault(run.id, []).append(shot); man.append(dict(file=file, category=cat, categoryTr=CATS[cat][0], categoryEn=CATS[cat][1], tr=tr, en=en, run=run.id, commit=run.s["GitCommit"], seed=run.s["Seed"], scenario=run.s["ScenarioId"], atS=at, vehicle=v, camera=cam, page=o.get("Page"), source="Studio, kayıttan çizildi / drawn by Studio from the record"))
    json.dump({"Output": c["out"], "Language": "tr", "Jobs": [{"Width": 1920, "Height": 1080, "Shots": s} for s in plan.values()]}, open(sys.argv[2], "w", encoding="utf-8"), indent=1, ensure_ascii=False); json.dump(man, open(sys.argv[3], "w", encoding="utf-8"), indent=1, ensure_ascii=False)
    print(len(man), "pictures", n); print("never happened:", "; ".join(gone) or "none")


if __name__ == "__main__":
    main()
