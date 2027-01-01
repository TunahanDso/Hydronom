"""Plans for the clips and the three films.

  python films.py <films.json> <work folder>

films.json: the runs of shots.json, plus "trials" (deck trials), "logo", "figures", "facts" (measured numbers that the cards quote), "clips" and "films" (output folders).
Writes clips.json and films.json for Studio, the cards, and TR and EN subtitles beside each film. A part whose moment never happened is left out.
"""
import json, pathlib, sys
sys.path.insert(0, str(pathlib.Path(__file__).parent))
import media
from shots import A, F, M, U, Run


class Cut:
    """One film: parts from records and cards, in order."""
    def __init__(self, name, tr, en, folder): self.name, self.tr, self.en, self.folder, self.parts, self.gone = name, tr, en, folder, [], []

    def add(self, run, at, seconds, cam, v=None, tr="", en="", speed=1, lead=0.35, sub=None, **o):
        """"at" is the moment that matters; it lies at the share "lead" of the part."""
        if run is None or at is None: self.gone.append(tr or cam); return self
        span = seconds * speed; a = max(0.0, min(at - span * lead, run.end - span)); a = max(a, 0.0); b = min(a + span, run.end)
        if b - a < 1: self.gone.append(tr or cam); return self
        if cam == "Top" and v: cam, v, o = "Free", None, {**o, "LookAt": run.where(v, (a + b) / 2), "Yaw": 0, "Pitch": 80}
        p = {"Record": str(run.folder).replace("\\", "/"), "From": round(a, 2), "To": round(b, 2), "Speed": speed, "Camera": cam, "Panels": False, **o}
        if v: p["Vehicle"] = v
        if tr: p["Title"] = tr
        p["Subtitle"] = sub or f"{run.id} · {int(a // 60):02d}:{int(a % 60):02d} · benzetim"; p["tr"], p["en"] = tr, en; self.parts.append(p); return self

    def card(self, file, seconds, tr="", en=""): self.parts.append({"Card": str(file).replace("\\", "/"), "From": 0, "To": seconds, "tr": tr, "en": en}); return self

    def job(self): return {"Film": self.name + ".mp4", "Width": 1920, "Height": 1080, "Fps": 30, "Shots": [{k: v for k, v in p.items() if k not in ("tr", "en")} for p in self.parts]}


def handover(run):
    """The first task that one vehicle gave up and another took."""
    for x in sorted(run.s["Supports"], key=lambda x: x["OpenedS"]):
        last = None
        if x["Call"]["Kind"] in ("return", "sound"): continue
        for q in x["Steps"]:
            if q["State"] == "Accepted":
                if last and last != q["By"]: return q["AtS"], last, q["By"], x["Call"]["CallId"]
                last = q["By"]
    return None


def clips(r, folder, cards, logo, facts):
    g, k, s, t, e, y = (r[n] for n in ("good", "deck", "storm", "torrent", "fault", "relay")); tr_ = r["trials"]; out = []; P = dict(Panels=True)
    def cut(n, name, tr, en): c = Cut(f"{n:02d}_{name}", tr, en, folder); out.append(c); return c
    look = lambda run, p, z=0: [*run.place[p], z]
    free = lambda c, run, at, sec, p, d, yaw, pitch, tr="", en="", z=0, turn=3, speed=1: c.add(run, at, sec, "Free", None, tr, en, speed, LookAt=look(run, p, z), Distance=d, Yaw=yaw, Pitch=pitch, Turn=turn) if run else c
    c = cut(1, "dunya", "Büyük dünya tanıtımı", "The world"); free(c, g, 300, 7, "birlesim", 850, 200, 34, "1,6 kilometrelik havza", "A basin of 1.6 kilometres"); free(c, g, 300, 6, "yamac-koyu", 230, 200, 20, "Yamaç Köyü", "The village on the slope"); free(c, g, 300, 6, "cinar-adasi", 260, 110, 24, "Çınar Adası", "Çınar Island"); free(c, g, 300, 6, "karacam-vadisi", 330, 290, 22, "Karaçam Vadisi", "Karaçam valley", 20); free(c, t, t and t.most("RiseM"), 7, "taskin-ovasi", 300, 190, 22, "Taşkın Ovası, sel doruğunda", "The plain at the height of the flood")
    c = cut(2, "nehir", "Nehir sisteminin havadan görünümü", "The rivers from the air"); [free(c, g, 300, 6, p, d, a, 30, n, m, turn=4) for p, d, a, n, m in (("birlesim", 420, 0, "Üç kol burada birleşiyor", "Three arms meet here"), ("darbogaz", 260, 60, "Darboğaz", "The narrows"), ("son-gecis", 300, 160, "Son Geçiş", "The last passage"))]; c.add(g, g.doing(F, "Transit", nth=2), 9, "Follow", F, "Demirağ nehrin üstünde", "Demirağ above the river", Distance=30, Turn=2)
    c = cut(3, "baslangic", "Operasyonun başlangıcı", "The start of the operation"); c.add(g, 6, 14, "Free", None, "Üç araç istasyondan yola çıkıyor; Derun yıkık köprünün yakınında başlıyor", "Three set out from the station; Derun begins near the broken bridge", LookAt=g.gate(), Distance=46, Yaw=40, Pitch=26, Turn=1); c.add(g, 30, 10, "Fleet", None, "İlk dakika", "The first minute", 2)
    c = cut(4, "demirag_kesif", "Demirağ keşif uçuşu", "Demirağ searches"); c.add(g, g.doing(F, "Takeoff", into=0.2), 8, "Follow", F, "Dikey kalkış", "Vertical lift-off", Distance=13); c.add(g, g.doing(F, "Transit", nth=0), 7, "Side", F, "Kanat üstünde seyir", "On the wing", Distance=12); c.add(g, g.doing(F, "Search", nth=0), 8, "Follow", F, "Arama deseni", "The search pattern", 2, Distance=26); c.add(g, g.doing(F, "LookCloser", nth=0), 9, "Orbit", F, "Bir şey gördü, yaklaşıyor", "It saw something and looks closer", Distance=17, Turn=8)
    c = cut(5, "mavera_nehir", "Mavera'nın nehir navigasyonu", "Mavera on the river"); c.add(g, g.near(M, "darbogaz", 140), 9, "Follow", M, "Darboğaza giriş", "Into the narrows", 2, Distance=20); c.add(g, g.doing(M, "Deliver", nth=0, into=0.5), 8, "Side", M, "Akıntıya karşı", "Against the current", Distance=13); c.add(g, g.near(M, "cinar-adasi", 170), 8, "Orbit", M, "Adanın çevresinde", "Around the island", 2, Distance=24, Turn=5); c.add(t, t and t.doing(M, "Deliver", nth=0, into=0.7), 7, "Follow", M, "Taşkında", "On the flood", 2, Distance=18)
    c = cut(6, "derun_sualti", "Derun'un sualtı incelemesi", "Derun under water"); c.add(g, g.doing(U, "Submerge", into=0.3), 8, "Side", U, "Dalış", "Diving", Distance=2.6); c.add(g, g.doing(U, "Sound", nth=0), 9, "Underwater", U, "Yıkık köprünün altında derinlik ölçüyor", "Sounding below the fallen bridge", Distance=2.6); c.add(g, g.doing(U, "Sound", nth=1), 8, "Side", U, "", "", Distance=2.4); c.add(g, g.event("way", "seen by cf-derun"), 8, "Follow", U, "Sonuç: geçit açık", "Result: the passage is clear", 1, Page="Talk", Choice=U, Distance=6, **P)
    c = cut(7, "arazi_dag", "Arazi'nin dağlık arazide ilerlemesi", "Arazi in the hills"); c.add(g, g.near(A, "cinar-koprusu", 30), 8, "Side", A, "Çınar Köprüsü", "Çınar Bridge", 2, Distance=10); c.add(g, g.best(A, lambda x, y_, z, v, gz: gz), 8, "Follow", A, "Yolun en yüksek yeri", "The highest point of the road", 2, Distance=8); c.add(g, g.doing(A, "Deliver", nth=1, into=0.4), 8, "Orbit", A, "Uzun yol", "The long way", 2, Distance=10, Turn=5); c.add(s, s and s.doing(A, "Deliver", nth=0), 7, "Follow", A, "Yağmurda", "In the rain", 2, Distance=7)
    c = cut(8, "ortak_kesif", "Ortak keşif ve hedef doğrulaması", "Finding and confirming together"); x = g.event("located"); c.add(g, x, 12, "Follow", F, "Demirağ kişiyi doğruluyor", "Demirağ confirms the person", 2, 0.7, Distance=18); c.add(g, x and x + 4, 10, "Fleet", None, "Yeri paylaşıyor, Arazi işi alıyor", "It shares the place and Arazi takes the task", 1, 0.5, Page="Talk", **P); d = [q for q in g.s["Deliveries"] if not q["Again"]]; c.add(g, d and d[0]["AtS"] - 2, 9, "Orbit", d[0]["VehicleId"] if d else A, "Malzeme yerinde", "The supplies arrive", 1, 0.8, Distance=12, Turn=6)
    c = cut(9, "mesajlar", "Araçların gerçek mesajlaşmaları", "What the vehicles say"); [c.add(g, q["T"] + 4, 9, "Fleet", None, "İhbar, teklif, atama, kabul", "Call, offer, award, answer", 1, 0.5, Page="Talk", **P) for q in [q for q in g.ev if q["Kind"] == "call"][:3]]
    c = cut(10, "role", "Haberleşme rölesi", "The relay")
    if y: c.add(y, y.doing(F, "Relay", into=0.0), 11, "Fleet", None, "Arazi'nin doğrudan bağı koptu, istasyon röle istedi", "Arazi lost its direct link, the station asks for a relay", 2, 0.5, Page="Network", **P); c.add(y, y.doing(F, "Relay", into=0.3), 9, "Orbit", F, "Demirağ röle yerinde", "Demirağ on its post", 1, Distance=24, Turn=6); c.add(y, y.doing(F, "Relay", into=0.6), 9, "Fleet", None, "Mesajlar röleden geçiyor", "Messages pass through the relay", 2, 0.5, Page="Talk", **P)
    c = cut(11, "gorev_devri", "Görev devri", "A task changes hands"); h = next(((q, handover(q)) for q in (g, s, t, e, k) if q and handover(q)), None)
    if h: q, (at, a, z, task) = h; N = {F: "Demirağ", M: "Mavera", U: "Derun", A: "Arazi"}; c.add(q, at - 8, 9, "Follow", a, f"{N[a]} işi bırakıyor", f"{N[a]} gives the task up", 2, 0.6, Distance=18); c.add(q, at + 2, 12, "Fleet", None, f"{N[z]} devralıyor: {task}", f"{N[z]} takes over: {task}", 1, 0.4, Page="Talk", Choice=task, **P); c.add(q, at + 30, 8, "Follow", z, "", "", 2, 0.3, Distance=18)
    if k:
        q, cl, off = k.event("deck", "Contact"), k.event("deck", "Clamped"), k.event("deck", "Left", nth=max(0, sum(1 for v in k.ev if v["Kind"] == "deck" and v["Text"].startswith("Left")) - 1))
        c = cut(12, "bulusma", "Mobil buluşma", "The meeting"); c.add(k, k.doing(F, "Rendezvous", into=0.2), 9, "Follow", F, "Demirağ Mavera'ya uçuyor", "Demirağ flies to Mavera", 2, Distance=24); c.add(k, k.doing(F, "Rendezvous", into=0.8), 9, "Fleet", None, "İkisi buluşma yerini konuşuyor", "They agree on the place", 2, Page="Docking", **P); c.add(k, k.doing(M, "Carry", "Waits", "DeckClear"), 8, "Orbit", M, "Mavera güvertesini hazır tutuyor", "Mavera keeps its deck ready", 2, Distance=20, Turn=5)
        c = cut(13, "yaklasma", "Demirağ'ın Mavera'ya yaklaşması", "The approach"); c.add(k, k.doing(F, "DeckTracking", into=0.3), 9, "Follow", F, "Güvertedeki işareti izliyor", "Following the mark", 1, Distance=17); c.add(k, q, 16, "Side", M, "Alçalma ve temas", "Down to the deck", 1, 0.85, Distance=12); c.add(k, q, 8, "Top", M, "", "", 1, 0.7, Distance=24)
        c = cut(15, "enerji", "Enerji transferi", "Energy transfer"); c.add(k, cl and cl + 2, 9, "Orbit", M, "Kilit tuttu, aktarım başlıyor", "The clamp holds, the transfer begins", 1, 0.4, Distance=10, Turn=7); c.add(k, k.doing(F, "Charging", "OnDeck", into=0.5), 12, "Follow", M, "Mavera veriyor, Demirağ alıyor", "Mavera gives, Demirağ takes", 4, 0.5, Page="Energy", Distance=14, **P)
        c = cut(16, "yeniden_kalkis", "Yeniden kalkış", "Lifting off again"); c.add(k, off, 6, "Side", M, "Kilit açıldı, kalkış", "The clamp opens, lift-off", 1, 0.65, Distance=14); c.add(k, off, 6, "Orbit", M, "Aynı an, güverte üstünden", "The same moment from above the deck", 1, 0.5, Distance=13, Turn=4); c.add(k, off and off + 2.5, 9, "Follow", F, "Göreve dönüş", "Back to work", 1, 0, Distance=20)
    c = cut(14, "inis_denemeleri", "İniş denemeleri", "Landing trials")
    for run, a, b in tr_: q = run.event("deck", "Contact") or run.doing(F, "Descending", "DeckTracking", into=0.9) or run.end * 0.5; c.add(run, q, 9, "Side", M, a, b, 1, 0.75, Distance=13)
    c = cut(17, "kesinti", "Haberleşme kesintisi ve toparlanma", "Silence and recovery"); q = next((v for v in (s, t, e, g) if v and v.world("RfOutage", 0) is not None), None)
    if q: a = q.world("RfOutage", 0); z = next(w for w in q.s["WorldEvents"] if w["Kind"] == "RfOutage")["EndS"] or q.end; c.add(q, a, 10, "Fleet", None, "Telsiz kesiliyor", "The radio goes silent", 1, 0.3, Page="Network", **P); c.add(q, (a + z) / 2, 9, "Fleet", None, "Araçlar kendi kararıyla sürdürüyor", "The vehicles go on by themselves", 4, 0.5); c.add(q, z, 10, "Fleet", None, "Bağ geri geldi, raporlar akıyor", "The link is back, reports come in", 1, 0.3, Page="Talk", **P)
    c = cut(18, "basarisiz", "Başarısız operasyon analizi", "What went wrong"); w = r["fail"]; x = facts["fail"]
    c.card(media.title(cards / "18a.png", x["headTr"], x["subTr"], logo, w.id), 5, x["headTr"], x["headEn"]); [c.add(w, p["at"], p.get("seconds", 10), p.get("camera", "Follow"), p.get("vehicle"), p["tr"], p["en"], p.get("speed", 2), p.get("lead", 0.6), **p.get("options", dict(Distance=18))) for p in x["parts"]]; c.card(media.words(cards / "18b.png", x["lessonsTr"], "Neden?", logo, w.id), 8, " ".join(x["lessonsTr"]), " ".join(x["lessonsEn"]))
    c = cut(19, "studio", "Studio operatör deneyimi", "The operator's view"); [c.add(g, g.end * a, 6, "Follow" if v else "Fleet", v, tr, en, 2, Page=p, **(dict(Choice=ch) if ch else {}), **P) for p, a, v, ch, tr, en in (("Live", 0.2, F, None, "Canlı görüntü", "Live view"), ("Map", 0.3, None, None, "Harita", "Map"), ("Talk", 0.35, None, None, "Mesajlaşma", "Messages"), ("Network", 0.4, None, None, "Ağ", "Network"), ("Energy", 0.5, M, M, "Enerji", "Energy"), ("Health", 0.55, A, A, "Sensör sağlığı", "Sensor health"), ("Decision", 0.33, F, F, "Karar inceleme", "Decisions"), ("Timeline", 0.8, None, None, "Zaman çizelgesi", "Timeline"), ("World", 0.6, None, None, "Dünya", "World"))]
    c = cut(20, "hizli_gorev", "Hızlandırılmış tam görev", "The whole mission, accelerated"); c.add(g, g.end / 2, g.end / 40, "Fleet", None, "Tam görev, 40 kat hızlı", "The whole mission, forty times as fast", 40, 0.5, **P)
    return out


def films(r, folder, cards, logo, facts):
    g, k, s, t, e, y = (r[n] for n in ("good", "deck", "storm", "torrent", "fault", "relay")); P = dict(Panels=True); look = lambda run, p, z=0: [*run.place[p], z]; fig = pathlib.Path(facts["figures"]); n_ = facts["numbers"]; d = [q for q in g.s["Deliveries"] if not q["Again"]]
    a = Cut("A_tanitim", "Tanıtım filmi", "Trailer", folder)
    a.card(media.title(cards / "a1.png", "Birleşen Nehirler", "Dört araç, bir sel vadisi, altı kişi", logo, "Hydronom · YTÜ CORE"), 4.5, "Birleşen Nehirler. Dört araç, bir sel vadisi, altı kişi.", "Operation Confluence. Four vehicles, a flooded valley, six people.")
    a.add(t, t and t.most("RiseM"), 7, "Free", None, "Nehir taştı, yollar kapandı", "The river has risen, roads are closed", LookAt=t and look(t, "birlesim"), Distance=420, Yaw=10, Pitch=24, Turn=4); a.add(g, 9, 7, "Free", None, "Dört araç göreve başlıyor", "Four vehicles begin", LookAt=g.gate(), Distance=46, Yaw=40, Pitch=26, Turn=1)
    a.add(g, g.doing(F, "Transit", nth=2), 6, "Side", F, "Demirağ gökten arıyor", "Demirağ searches from the air", Distance=12); a.add(s, s and s.doing(M, "Deliver", nth=0), 6, "Follow", M, "Mavera nehirden gidiyor", "Mavera takes the river", Distance=17); a.add(g, g.doing(U, "Sound", nth=0), 5.5, "Underwater", U, "Derun suyun altını ölçüyor", "Derun sounds the water", Distance=2.6); a.add(g, g.near(A, "cinar-koprusu", 30), 6, "Side", A, "Arazi yolu buluyor", "Arazi finds the road", 2, Distance=9)
    a.add(g, g.event("located"), 7, "Orbit", F, "Kişi bulundu", "A person is found", 1, 0.6, Distance=17, Turn=9); a.add(g, g.event("located", after=4), 6, "Fleet", None, "Kendi aralarında konuşup iş bölüşüyorlar", "They talk and share the work", 1, 0.5, Page="Talk", **P)
    if k: a.add(k, k.event("deck", "Contact"), 10, "Side", M, "Hareketli güverteye iniş", "Landing on a moving deck", 1, 0.8, Distance=12)
    a.add(g, d and d[0]["AtS"] - 1, 8, "Orbit", d[0]["VehicleId"] if d else A, "Yardım ulaştı", "Help arrives", 1, 0.8, Distance=12, Turn=7)
    for i, q in enumerate(n_["trailer"]): a.card(media.number(cards / f"a2{i}.png", q["value"], q["tr"], logo, q["source"]), 4.5, f"{q['value']} {q['tr']}", f"{q['value']} {q['en']}")
    a.card(media.title(cards / "a3.png", "İnsan için teknoloji", "Yalnız benzetim. Hiçbir araç sahaya hazır değildir.", logo, "Hydronom · YTÜ CORE"), 5, "İnsan için teknoloji. Yalnız benzetim; hiçbir araç sahaya hazır değildir.", "Technology for people. Simulation only; no vehicle is ready for the field.")
    b = Cut("B_belgesel", "Teknik operasyon belgeseli", "Technical documentary", folder); N = [0]
    def chapter(head, sub, he, se, sec=5): N[0] += 1; b.card(media.title(cards / f"b{N[0]:02d}.png", head, sub, logo), sec, f"{head}. {sub}", f"{he}. {se}")
    def chart(name, head, he, sec=9):
        f = sorted(fig.glob(f"*_{name}.png"))
        if f: b.card(media.figure(cards / f"b_{name}.png", f[0], head, "Kaynak ve örneklem sayısı grafiğin altında"), sec, head, he)
        else: b.gone.append(name)
    chapter("Birleşen Nehirler", "Bir görevin kaydı", "Operation Confluence", "The record of one mission"); b.add(g, 300, 12, "Free", None, "Nehirler taşmak üzere, altı kişi yardım bekliyor", "The rivers are about to flood, six people wait for help", LookAt=look(g, "birlesim"), Distance=700, Yaw=200, Pitch=32, Turn=3); b.add(g, 9, 14, "Free", None, "Araçlar yalnız haritayı, görevi ve kendi ölçümlerini biliyor", "The vehicles know only the map, the task and what they measure", LookAt=g.gate(), Distance=46, Yaw=40, Pitch=26, Turn=1)
    for v, tr, en, at, cam, o in ((F, "Demirağ: 8,5 kg, havadan arama", "Demirağ: 8.5 kg, search from the air", g.doing(F, "Transit", nth=0), "Side", dict(Distance=11)), (M, "Mavera: 320 kg, suyolu ve şarj güvertesi", "Mavera: 320 kg, the river and a charging deck", g.doing(M, "Patrol", into=0.3), "Orbit", dict(Distance=18, Turn=5)), (U, "Derun: 13,5 kg, sualtı ölçümü", "Derun: 13.5 kg, sounding", g.doing(U, "Sound", nth=0), "Underwater", dict(Distance=2.6)), (A, "Arazi: 52 kg, karadan ulaştırma", "Arazi: 52 kg, delivery by land", g.doing(A, "Patrol", into=0.3), "Follow", dict(Distance=7))): b.add(g, at, 9, cam, v, tr, en, **o)
    chapter("Görev", f"Koşu {g.id}", "The mission", f"Run {g.id}")
    from story import chronicle
    rank = [q for q in chronicle(g.folder)[1] if q["weight"] >= 3 and q["vehicle"] in (F, M, U, A)]; seen = -99
    for q in rank:
        if q["atS"] - seen < 25: continue
        seen = q["atS"]; talk = "için malzeme götürüyor" in q["tr"] or "röle" in q["tr"]; b.add(g, q["atS"], 11 if q["weight"] > 3 else 9, "Fleet" if talk else ("Orbit" if q["weight"] > 3 else "Follow"), None if talk else q["vehicle"], q["tr"], q["en"], 2, 0.6, sub=f"{q['clock']} · {g.id} · {q['task'] or ''}", **(dict(Page="Talk", **P) if talk else dict(Distance={F: 20, M: 17, U: 2.8, A: 9}[q["vehicle"]], Turn=4 if q["weight"] > 3 else 0)))
    if k: chapter("Hareketli güverteye iniş", f"Koşu {k.id}", "Landing on a moving deck", f"Run {k.id}"); c0 = k.event("deck", "Contact"); b.add(k, k.doing(F, "Rendezvous"), 9, "Follow", F, "Enerjisi azalan Demirağ buluşmaya uçuyor", "Low on energy, Demirağ flies to the meeting", 2, Distance=22); b.add(k, c0, 20, "Side", M, "Temas fizikten gelir; araç güverteye taşınmaz", "The touch comes from the physics; nothing is put on the deck", 1, 0.8, Distance=12); b.add(k, k.doing(F, "Charging", "OnDeck"), 12, "Follow", M, "Mavera enerji veriyor", "Mavera gives energy", 4, 0.5, Page="Energy", Distance=14, **P)
    if y: chapter("Röle", "Doğrudan bağ koparsa", "The relay", "When the direct link breaks"); b.add(y, y.doing(F, "Relay", into=0.0), 12, "Fleet", None, "İstasyon röle istiyor, Demirağ işine ve enerjisine bakıp kabul ediyor", "The station asks; Demirağ weighs its work and energy and accepts", 2, 0.5, Page="Talk", **P); b.add(y, y.doing(F, "Relay", into=0.4), 10, "Orbit", F, "Röle yerinde", "On its post", 1, Distance=24, Turn=5); chart("role_sessizlik", "Röle sessizliği kısaltıyor", "The relay shortens the silence")
    chapter("Kampanya", n_["campaignTr"], "The campaign", n_["campaignEn"]); chart("ulasilan_kisi", "İş birliği sonucu değiştiriyor mu?", "Does cooperation change the result?", 11); chart("eslestirilmis_fark", "Aynı görevin farkı", "The difference on the same mission", 11); chart("nedenler_kisi", "Kime, neden ulaşılamadı", "Who was not reached, and why", 11); chart("guvenlik", "Güvenlik olayları", "Safety events", 9); b.card(media.words(cards / "b_son.png", n_["endTr"], "Ne biliyoruz?", logo), 13, " ".join(n_["endTr"]), " ".join(n_["endEn"]))
    b.card(media.title(cards / "b_bitis.png", "İnsan için teknoloji", "Yalnız benzetim. Kaynak, tohum ve kayıtlar teslim klasöründedir.", logo, "Hydronom · YTÜ CORE"), 6, "İnsan için teknoloji. Yalnız benzetim.", "Technology for people. Simulation only.")
    c = Cut("C_ogrenme", "Başarısızlıktan öğrenmek", "Learning from failure", folder)
    for i, q in enumerate(facts["lesson"]):
        if "card" in q: c.card(getattr(media, q["card"])(cards / f"c{i:02d}.png", *q["args"][:2], logo=logo, small=(q["args"] + [""])[2] if len(q["args"]) > 2 else "") if q["card"] != "figure" else media.figure(cards / f"c{i:02d}.png", sorted(fig.glob(f"*_{q['args'][0]}.png"))[0], q["args"][1]), q["seconds"], q["tr"], q["en"])
        else: c.add(r["lesson"][q["run"]], q["at"], q.get("seconds", 10), q.get("camera", "Follow"), q.get("vehicle"), q["tr"], q["en"], q.get("speed", 1), q.get("lead", 0.6), **q.get("options", {}))
    return [a, b, c]


def main():
    sys.stdout.reconfigure(encoding="utf-8"); c = json.load(open(sys.argv[1], encoding="utf-8")); work = pathlib.Path(sys.argv[2]); cards = work / "cards"; cards.mkdir(parents=True, exist_ok=True); seen = {}
    def run(p): return p and seen.setdefault(p, Run(p)) if p in seen or not p else seen.setdefault(p, Run(p))
    r = {k: run(v) for k, v in c["runs"].items()}; r["trials"] = [(run(x["run"]), x["tr"], x["en"]) for x in c["trials"]]; r["lesson"] = {k: run(v) for k, v in c["lesson"].items()}; facts = dict(c["facts"], figures=c["figures"]); index = []
    for name, made, folder in (("clips", clips, c["clips"]), ("films", films, c["films"])):
        pathlib.Path(folder).mkdir(parents=True, exist_ok=True); cuts = [q for q in made(r, folder, cards, c["logo"], facts) if q.parts]
        for q in cuts:
            sec = media.subtitles(q.parts, folder, q.name); first = next((p for p in q.parts if "Record" in p), None); index.append(dict(set=name, file=q.name + ".mp4", tr=q.tr, en=q.en, seconds=round(sec, 1), runs=sorted({pathlib.Path(p["Record"]).name for p in q.parts if "Record" in p}), gone=q.gone)); print(f"{name} {q.name}: {sec:.0f} s, {len(q.parts)} parts", "| missing: " + ", ".join(q.gone) if q.gone else "")
        json.dump({"Output": folder, "Language": "tr", "Jobs": [q.job() for q in cuts]}, open(work / f"{name}.json", "w", encoding="utf-8"), indent=1, ensure_ascii=False)
    json.dump(index, open(work / "index.json", "w", encoding="utf-8"), indent=1, ensure_ascii=False)


if __name__ == "__main__":
    main()
