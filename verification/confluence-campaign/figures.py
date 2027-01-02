"""Figures of the Confluence campaign, each as PNG and SVG, from the records only.

  python figures.py <sources.json> <out folder>

sources.json names the folders: campaign, faults, sensors, energy, decks, relays, example (one run), statistics (statistics.json), live (performance csv), fast (the same seed, accelerated), p09 (json).
A figure whose source is missing is skipped and named at the end. Every figure carries its unit, its number of samples, its source and the commit.
"""
import locale, re, collections, csv, gzip, json, math, pathlib, sys
import numpy as np
import matplotlib
matplotlib.use("Agg")
import matplotlib.pyplot as plt
import matplotlib.patheffects

SURFACE, INK, MUTED, GRID = "#171D25", "#E8EDF3", "#9AA7B5", "#2B3440"
GROUP = {"A": "#2F659E", "B": "#4486C9", "C": "#73ABEA", "D": "#B4D5FB", "E": "#8C95A1"}
GROUP_NAME = {"A": "A bağımsız", "B": "B paylaşım", "C": "C yardımlaşma", "D": "D yardımlaşma ve enerji", "E": "E karma arıza"}
CRAFT = {"cf-demirag": ("Demirağ", "#4C9BE8"), "cf-mavera": ("Mavera", "#1FA890"), "cf-derun": ("Derun", "#D08A2E"), "cf-arazi": ("Arazi", "#C46BC0")}
VARIANT = {"normal": "Normal", "storm": "Fırtına", "torrent": "Sel"}
ACCENT, GOOD, BAD = "#FE5D02", "#1FA890", "#EB6263"
CAUSE = {"NEVER_DETECTED": "hiç görülmedi", "MISCLASSIFIED": "yanlış sınıflandı", "POSITION_ESTIMATE": "konumu yanlış", "DUPLICATE": "çift kayıt", "NOT_ASSIGNED": "iş verilmedi", "OWNER_LOST": "araç kayıp", "AID_REFUSED": "yardım reddedildi",
         "NO_REACHABLE_WAY": "yol yok", "ENERGY": "enerji", "COMMUNICATION": "haberleşme", "ARRIVED_NOT_DELIVERED": "vardı, veremedi", "REJECTED_BY_REFEREE": "hakem saymadı", "OUT_OF_TIME": "süre bitti"}
locale.setlocale(locale.LC_NUMERIC, "tr_TR.UTF-8"); plt.rcParams.update({"axes.formatter.use_locale": True, "figure.facecolor": SURFACE, "axes.facecolor": SURFACE, "savefig.facecolor": SURFACE, "text.color": INK, "axes.labelcolor": MUTED, "xtick.color": MUTED, "ytick.color": MUTED, "axes.edgecolor": GRID,
    "grid.color": GRID, "grid.linewidth": 0.8, "axes.grid": True, "axes.axisbelow": True, "axes.spines.top": False, "axes.spines.right": False, "font.family": "Segoe UI", "font.size": 12, "axes.titlesize": 12, "axes.titlecolor": MUTED, "svg.fonttype": "path", "lines.linewidth": 2, "legend.frameon": False})


def num(x):
    try:
        v = float(x)
        return v if math.isfinite(v) else None
    except (TypeError, ValueError):
        return None


def rows(path):
    return list(csv.DictReader(open(path, encoding="utf-8-sig")))


REFUSAL = {"BUSY": "başka işte", "RECALLED": "eve çağrıldı", "NO_WAY": "yol bulamadı", "CHARGING": "şarj oluyor", "TOO_LATE": "yetişemez", "ENERGY": "enerjisi yetmez", "LOCAL_ENERGY_RETURN": "enerji için dönüyor", "NOT_ABLE": "bu işi yapamaz", "OWN_TASK": "kendi işi var", "POSITION_UNCERTAIN": "konumundan emin değil", "SENSOR_LOST": "algılayıcısı susmuş", "BOGGED_DOWN": "çamura saplanmış", "NO_POSITION": "konumu yok", "BATTERY_FAILING": "bataryası eriyor"}
CONDITION = {"all-good": "her şey sağlam", "mast": "istasyon direği hasarlı", "vehicle-antenna": "Arazi'nin anteni hasarlı", "antenna-repaired": "anten sonradan düzeliyor", "aircraft-busy": "uçağa daha acil iş var", "aircraft-silent": "uçağın telsizi 90 s susuyor", "diver-near-boat": "Derun, Mavera yakında", "diver-alone": "Derun yalnız", "diver-noise": "su altı gürültüsü",
             "calm": "sakin nehir", "river": "olağan nehir", "fast-river": "iki kat akıntı", "wind-6": "6 m/s rüzgâr", "wind-9": "9 m/s rüzgâr", "gust": "inişte 5 m/s sağanak", "waves": "0,28 m dalga", "gnss-aircraft": "uçağın konumu bozuk", "gnss-both": "teknede uydu yok, uçakta zayıf", "radio-approach": "yaklaşırken telsiz yok", "radio-charging": "şarjda telsiz yok", "camera-descent": "inişte kamera 5 s karanlık", "camera-gone": "kamera tümüyle karanlık",
             "aircraft-low": "uçağın enerjisi az", "boat-low": "teknenin enerjisi az", "boat-thruster": "tekne iticisi zayıf", "battery-drop": "yolda 20 Wh kayıp",
             "aircraft-satellites-poor": "Demirağ'ın uydu konumu zayıf", "aircraft-late": "Demirağ'ın verisi gecikiyor", "boat-satellites-lost": "Mavera'da uydu konumu yok", "diver-sonar-lost": "Derun'un sonarı susuyor", "boat-camera-lost": "Mavera'nın kamerası susuyor", "rover-satellites-lost": "Arazi'de uydu konumu yok", "boat-lidar-lost": "Mavera'nın lidarı susuyor", "aerial-camera-lost": "Demirağ'ın kamerası susuyor", "rover-lidar-lost": "Arazi'nin lidarı susuyor",
             "diver-loses-90wh": "Derun 90 Wh yitiriyor", "rover-loses-150wh": "Arazi 150 Wh yitiriyor", "aircraft-loses-60wh": "Demirağ 60 Wh yitiriyor", "boat-loses-1200wh": "Mavera 1200 Wh yitiriyor", "aircraft-loses-30wh": "Demirağ 30 Wh yitiriyor", "rover-loses-300wh": "Arazi 300 Wh yitiriyor"}
CLASS = {"Charged": "indi, şarj oldu, kalktı", "Refused": "yola çıkmadan reddedildi", "BrokenOff": "güvenle vazgeçti"}
name = lambda k: CONDITION.get(k, k)


class Book:
    def __init__(self, src, out):
        self.src, self.out, self.index, self.skipped = src, pathlib.Path(out), [], []
        self.out.mkdir(parents=True, exist_ok=True)

    def has(self, *names):
        return all(n in self.src and pathlib.Path(self.src[n]).exists() for n in names)

    def begin(self, title, sub, w=11, h=6.2, **kw):
        fig, ax = plt.subplots(figsize=(w, h), **kw)
        fig.text(0.012, 1 - 0.15 / h, title, fontsize=17, fontweight="semibold", va="top")
        fig.text(0.012, 1 - 0.53 / h, sub, fontsize=11.5, color=MUTED, va="top")
        return fig, ax

    def end(self, fig, name, title, unit, n, source, commit):
        fig.text(0.012, 0.012, f"n = {n} · birim: {unit} · kaynak: {source} · sürüm {commit[:8]} · yalnız benzetim", fontsize=9, color=MUTED)
        for t in fig.findobj(matplotlib.text.Text): t.set_text(re.sub(r"(?<=\d)\.(?=\d)", ",", t.get_text()))  # decimal comma in the labels; the axes follow the locale below
        h = fig.get_figheight(); fig.tight_layout(rect=(0, 0.25 / h, 1, 1 - 0.78 / h))
        i = len(self.index) + 1
        stem = f"{i:02d}_{name}"
        fig.savefig(self.out / f"{stem}.png", dpi=170); fig.savefig(self.out / f"{stem}.svg"); plt.close(fig)
        self.index.append({"file": stem, "title": title, "unit": unit, "n": n, "source": source, "commit": commit})


def jitter(n, w=0.16):
    return (np.linspace(-w, w, n) if n > 1 else np.zeros(1))


def campaign(b):
    op = [r for r in rows(pathlib.Path(b.src["campaign"]) / "operations.csv") if r["Result"] != "NOT_FLOWN"]
    fa = [r for r in rows(pathlib.Path(b.src["faults"]) / "operations.csv") if r["Result"] != "NOT_FLOWN"] if b.has("faults") else []
    st = json.load(open(b.src["statistics"], encoding="utf-8")); sha = op[0]["Commit"]
    gs = [g for g in "ABCD" if any(r["Group"] == g for r in op)]
    # 1 served by group and weather
    fig, axs = b.begin("Ulaşılan kişi sayısı, iş birliği düzeyine göre", "Görev başına ortalama ve %95 güven aralığı. Altı kişi aranıyor.", ncols=3, sharey=True)
    for ax, v in zip(axs, VARIANT):
        for i, g in enumerate(gs):
            s = st["groups"][f"{g}/{v}"]["metrics"]["Served"]; c = s["ci95"] or [s["mean"]] * 2
            ax.plot([i, i], c, color=GROUP[g], lw=3, solid_capstyle="round"); ax.plot(i, s["mean"], "o", ms=11, color=GROUP[g], mec=SURFACE, mew=2); ax.text(i + 0.14, s["mean"], f"{s['mean']:.2f}", va="center", fontsize=11)
        ax.set_title(f"{VARIANT[v]} (n = {st['groups'][f'D/{v}']['operations']})"); ax.set_xticks(range(len(gs)), gs); ax.set_xlim(-0.5, len(gs) - 0.2); ax.set_ylim(0, 6); ax.grid(axis="x", visible=False)
    axs[0].set_ylabel("kişi / görev"); fig.supxlabel("A bağımsız · B bilgi paylaşımı · C yardımlaşma · D yardımlaşma ve güvertede enerji", fontsize=11, color=MUTED, y=0.045)
    b.end(fig, "ulasilan_kisi", "Ulaşılan kişi sayısı", "kişi / görev", len(op), "operations.csv", sha)
    # 2 paired differences
    ps = [p for p in st["pairs"] if p["metric"] == "Served"] + st["servedByVariant"]
    fig, ax = b.begin("Aynı görevde iş birliğinin etkisi", "Eşleştirilmiş fark ve %95 güven aralığı (tohumlar bütün olarak örneklendi). Sıfırı kesen aralık fark göstermez.", h=7.4)
    for i, p in enumerate(ps):
        c = p["ci95Seeds"] or p["ci95"]; y = len(ps) - i; sure = p["pHolm"] is not None and p["pHolm"] < 0.05
        ax.plot(c, [y, y], color=ACCENT if sure else MUTED, lw=3, solid_capstyle="round"); ax.plot(p["difference"], y, "o", ms=10, color=ACCENT if sure else MUTED, mec=SURFACE, mew=2)
        ax.text(1.01, y, f"{p['difference']:+.2f}   p {'< 0.001' if p['pHolm'] < 0.001 else f"= {p['pHolm']:.3f}"}" if p["pHolm"] is not None else f"{p['difference']:+.2f}", transform=ax.get_yaxis_transform(), va="center", fontsize=10.5)
    ax.axvline(0, color=INK, lw=1); ax.set_yticks(range(len(ps), 0, -1), [f"{p['from']} → {p['to']}, {'hepsi' if p['variant'] == 'all' else VARIANT[p['variant']].lower()} ({p['n']})" for p in ps]); ax.set_xlabel("fark, kişi / görev (p: Holm düzeltmeli Wilcoxon; turuncu p < 0,05)")
    b.end(fig, "eslestirilmis_fark", "Eşleştirilmiş fark", "kişi / görev", st["pairsComplete"], "statistics.json", sha)
    # 3 distribution
    fig, axs = b.begin("Görevlerin dağılımı", "Kaç görevde kaç kişiye ulaşıldı", ncols=len(gs), sharey=True)
    for ax, g in zip(np.atleast_1d(axs), gs):
        c = collections.Counter(int(r["Served"]) for r in op if r["Group"] == g); ax.bar(range(7), [c[i] for i in range(7)], color=GROUP[g], width=0.78)
        for i in range(7):
            if c[i]: ax.text(i, c[i] + 0.25, c[i], ha="center", fontsize=10.5)
        ax.set_title(GROUP_NAME[g]); ax.set_xticks(range(7)); ax.grid(axis="x", visible=False); ax.set_xlabel("ulaşılan kişi")
    np.atleast_1d(axs)[0].set_ylabel("görev sayısı"); b.end(fig, "dagilim", "Görevlerin dağılımı", "görev", len(op), "operations.csv", sha)
    # 4, 5 causes
    cf = pathlib.Path(b.src["campaign"]) / "causes.csv"
    if cf.exists():
        ca = [r for r in rows(cf) if r["Cause"]]; kinds = [k for k, _ in collections.Counter(r["Cause"] for r in ca).most_common()]; people = sorted({r["PersonId"] for r in rows(cf)}); all_ = collections.Counter((r["PersonId"]) for r in rows(cf) if r["Group"] == "D")
        m = np.array([[sum(1 for r in ca if r["Group"] == "D" and r["PersonId"] == p and r["Cause"] == k) for k in kinds] for p in people])
        fig, ax = b.begin("D grubunda kime, neden ulaşılamadı", f"Her kişi {max(all_.values())} görevde arandı. Hücre: o nedenle ulaşılamayan görev sayısı.")
        ax.imshow(m, cmap=matplotlib.colors.LinearSegmentedColormap.from_list("s", [SURFACE, "#2F659E", "#B4D5FB"]), aspect="auto"); ax.grid(False)
        for i in range(len(people)):
            for j in range(len(kinds)):
                if m[i, j]: ax.text(j, i, m[i, j], ha="center", va="center", color=SURFACE if m[i, j] > m.max() * 0.6 else INK)
        ax.set_xticks(range(len(kinds)), [CAUSE.get(k, k) for k in kinds], rotation=25, ha="right"); ax.set_yticks(range(len(people)), [f"{p} ({int(m[i].sum())})" for i, p in enumerate(people)])
        b.end(fig, "nedenler_kisi", "Kişi başına neden", "görev", sum(all_.values()), "causes.csv", sha)
        fig, axs = b.begin("Nedenler, iş birliği düzeyine göre", "Ulaşılamayan kişi sayısı, bütün havalar", ncols=len(gs), sharex=True, sharey=True, w=13)
        for ax, g in zip(np.atleast_1d(axs), gs):
            c = collections.Counter(r["Cause"] for r in ca if r["Group"] == g); ax.barh(range(len(kinds)), [c[k] for k in kinds], color=GROUP[g], height=0.72)
            for i, k in enumerate(kinds): ax.text(c[k] + 0.5, i, c[k], va="center", fontsize=10)
            ax.set_title(f"{GROUP_NAME[g]}: {sum(c.values())}"); ax.grid(axis="y", visible=False)
        np.atleast_1d(axs)[0].set_yticks(range(len(kinds)), [CAUSE.get(k, k) for k in kinds]); np.atleast_1d(axs)[0].invert_yaxis(); b.end(fig, "nedenler_grup", "Grup başına neden", "kişi", len(ca), "causes.csv", sha)
        # time from call to help
        fig, ax = b.begin("İhbardan yardıma geçen süre", "Birikimli pay: ihbarı gelen her 100 kişiden kaçına bu süre içinde malzeme ulaştı")
        for g in gs:
            called = [r for r in rows(cf) if r["Group"] == g and num(r["CalledS"]) is not None]; t = sorted((num(r["ServedS"]) - num(r["CalledS"])) / 60 for r in called if num(r["ServedS"]) is not None and num(r["ServedS"]) >= num(r["CalledS"]))
            if t: ax.step([0, *t, 60], [0, *[100 * (i + 1) / len(called) for i in range(len(t))], 100 * len(t) / len(called)], where="post", color=GROUP[g], label=f"{GROUP_NAME[g]} ({len(t)}/{len(called)})")
        ax.set_xlim(0, 60); ax.set_ylim(0, 100); ax.set_xlabel("dakika"); ax.set_ylabel("ihbarı gelen kişilerin yüzdesi"); ax.legend(loc="upper left"); b.end(fig, "yardim_suresi", "İhbardan yardıma süre", "dakika", sum(1 for r in rows(cf) if num(r["CalledS"]) is not None), "causes.csv", sha)
    # strips
    def strip(name, title, sub, key, unit, limit=None, scale=1.0, log=False):
        fig, ax = b.begin(title, sub); data = [*op, *fa]; here = [*gs, *(["E"] if fa else [])]
        for i, g in enumerate(here):
            v = sorted(x * scale for r in data if r["Group"] == g and (x := num(r[key])) is not None)
            if not v: continue
            order = np.random.default_rng(i).permutation(len(v)); ax.plot(i + jitter(len(v), 0.24)[order], v, "o", ms=6, color=GROUP[g], alpha=0.85, mec=SURFACE, mew=0.6); m = float(np.median(v)); ax.plot([i - 0.32, i + 0.32], [m, m], color=INK, lw=2); ax.text(i + 0.35, m, f"{m:.0f}" if abs(m) >= 100 else f"{m:.3g}", va="center", fontsize=10.5)
        if limit is not None: ax.axhline(limit, color=BAD, lw=1.5, ls="--")
        if log: ax.set_yscale("log")
        ax.set_xticks(range(len(here)), [GROUP_NAME[g] for g in here]); ax.set_xlim(-0.5, len(here) - 0.3); ax.grid(axis="x", visible=False); ax.set_ylabel(unit); b.end(fig, name, title, unit, len(data), "operations.csv", sha)
    strip("rezerv", "Rezervin üstünde kalan en az enerji", "Her nokta bir görev: en az payı olan aracın payı. Kesikli çizginin altı rezerv ihlalidir. Yatay çizgi ortanca.", "LeastAboveReserveWh", "Wh", 0)
    strip("enerji", "Dört aracın harcadığı enerji", "Her nokta bir görev. Yatay çizgi ortanca.", "UsedWh", "Wh")
    strip("gecikme", "Radyo gecikmesi, P95", "Her nokta bir görevin mesajlarının 95. yüzdeliği. Benzetilmiş kanal.", "RfP95Ms", "ms")
    strip("kayip", "Kaybolan mesajların payı", "Her nokta bir görev. Benzetilmiş kanal.", "LossShare", "yüzde", None, 100)
    strip("el_degistirme", "El değiştiren işler", "Bir aracın bıraktığı, başka birinin aldığı iş sayısı", "Reassignments", "iş / görev")
    strip("adim", "Bir 50 ms'lik adımın hesap süresi, P95", "Yedi uçuş aynı anda hesaplanırken. Kesikli çizgi gerçek zaman sınırı.", "StepP95Ms", "ms", 50)
    # safety
    fig, ax = b.begin("Güvenlik olayları", "Olayın görüldüğü görev sayısı. Çarpışma, karaya oturma ve rezerv ihlali görevi başarısız yapar.")
    data = [*op, *fa]; here = [*gs, *(["E"] if fa else [])]; kinds = [("Çarpışma", lambda r: (num(r["Collisions"]) or 0) > 0), ("Karaya oturma", lambda r: (num(r["Groundings"]) or 0) > 0), ("Rezerv ihlali", lambda r: (num(r["LeastAboveReserveWh"]) or 0) < 0), ("Yanlış tamamlama", lambda r: (num(r["FalseCompletion"]) or 0) > 0), ("Yakın geçiş", lambda r: (num(r["NearMisses"]) or 0) > 0)]
    w = 0.8 / len(here)
    for i, g in enumerate(here):
        x = [r for r in data if r["Group"] == g]
        for j, (_, f) in enumerate(kinds):
            k = sum(map(f, x)); ax.bar(j + (i - (len(here) - 1) / 2) * w, k, width=w * 0.88, color=GROUP[g], label=f"{GROUP_NAME[g]} (n = {len(x)})" if j == 0 else None); ax.text(j + (i - (len(here) - 1) / 2) * w, k + 0.15, k, ha="center", fontsize=10)
    ax.set_xticks(range(len(kinds)), [k for k, _ in kinds]); ax.grid(axis="x", visible=False); ax.set_ylabel("görev"); ax.legend(); b.end(fig, "guvenlik", "Güvenlik olayları", "görev", len(data), "operations.csv", sha)
    # deck energy and served
    d = {(r["Variant"], r["Seed"]): r for r in op if r["Group"] == "D"}; c = {(r["Variant"], r["Seed"]): r for r in op if r["Group"] == "C"}; both = [k for k in d if k in c]
    fig, ax = b.begin("Güvertede alınan enerji ve görev sonucu", "Her nokta aynı görevin C ve D hâli. Yukarıda: enerjiyle daha çok kişiye ulaşıldı.")
    x = np.array([num(d[k]["DeckTakenWh"]) or 0 for k in both]); y = np.array([int(d[k]["Served"]) - int(c[k]["Served"]) for k in both]); ax.axhline(0, color=INK, lw=1); ax.plot(x, y + jitter(len(y), 0.12), "o", ms=9, color=ACCENT, mec=SURFACE, mew=1.5)
    ax.set_xlabel("güvertede alınan enerji, Wh"); ax.set_ylabel("D − C, kişi"); ax.yaxis.set_major_locator(matplotlib.ticker.MaxNLocator(integer=True)); b.end(fig, "guverte_enerji_sonuc", "Güvertede alınan enerji ve sonuç", "kişi, Wh", len(both), "operations.csv", sha)
    # refusals
    if (cf).exists():
        c = collections.Counter()
        for r in rows(cf):
            if r["Group"] != "D": continue
            for part in r["Refusals"].split():
                if ":" in part and "x" in part: c[part.split(":", 1)[1].rsplit("x", 1)[0]] += int(part.rsplit("x", 1)[1])
        top = c.most_common(12)
        if top:
            fig, ax = b.begin("Araçlar yardım çağrısını neden reddediyor", "D grubu, kişilere ait çağrılar. Aynı çağrı 29 s'de bir yinelenir, her yanıt sayılır."); ax.barh(range(len(top)), [n for _, n in top], color=GROUP["C"], height=0.72); ax.set_yticks(range(len(top)), [REFUSAL.get(k, k) for k, _ in top]); ax.invert_yaxis(); ax.grid(axis="y", visible=False); ax.set_xlabel("yanıt")
            for i, (_, n) in enumerate(top): ax.text(n, i, f" {n}", va="center")
            b.end(fig, "retler", "Ret nedenleri", "yanıt", sum(c.values()), "causes.csv", sha)


def conditions(b, plan, title, sub, stem):
    op = [r for r in rows(pathlib.Path(b.src[plan]) / "operations.csv") if r["Result"] != "NOT_FLOWN"]; by = collections.defaultdict(list)
    for r in op: by["-".join(r["Run"].split("-")[1:-1])].append(r)
    ks = sorted(by, key=lambda k: -np.mean([int(r["Served"]) for r in by[k]])); fig, ax = b.begin(title, sub, h=max(5, 1.9 + 0.5 * len(ks)))
    for i, k in enumerate(ks):
        v = [int(r["Served"]) for r in by[k]]; bad = [r["Result"] == "SafetyFailure" for r in by[k]]
        for j, (q, f) in enumerate(zip(v, bad)): ax.plot(q, i + jitter(len(v), 0.2)[j], "X" if f else "o", ms=9, color=BAD if f else GROUP["C"], mec=SURFACE, mew=1)
        ax.plot([np.mean(v)] * 2, [i - 0.34, i + 0.34], color=INK, lw=2); ax.text(6.25, i, f"{np.mean(v):.2f}", va="center")
    ax.set_yticks(range(len(ks)), [name(k) for k in ks]); ax.invert_yaxis(); ax.set_xlim(-0.2, 6.6); ax.set_xlabel("ulaşılan kişi (kırmızı çarpı: güvenlik ölçütü sağlanmadı; dik çizgi ortalama)"); ax.grid(axis="y", visible=False); b.end(fig, stem, title, "kişi / görev", len(op), f"{plan}/operations.csv", op[0]["Commit"])


def decks(b):
    r0 = rows(next(pathlib.Path(b.src["decks"]).glob("*.csv"))); sha = r0[0]["Commit"]; by = collections.defaultdict(list)
    for r in r0: by[r["Condition"]].append(r)
    ks = list(by); ends = collections.Counter(r["Class"] for r in r0).most_common(); colour = dict(zip([e for e, _ in ends], ["#1FA890", "#4C9BE8", "#D08A2E", "#C46BC0", "#9887EF", "#EB6263"]))
    fig, ax = b.begin("Güverteye iniş denemeleri", "Her enerji isteğinin sonucu, koşula göre. Güvenle vazgeçmek başarılı iniş sayılmaz. Sert iniş ya da çarpışma olmadı." if not any((num(r.get("HardLandings")) or 0) + (num(r.get("Collisions")) or 0) for r in r0) else "Her enerji isteğinin sonucu, koşula göre. Güvenle vazgeçmek başarılı iniş sayılmaz.", h=max(6, 2 + 0.42 * len(ks)))
    for i, k in enumerate(ks):
        left = 0
        for e, _ in ends:
            n = sum(1 for r in by[k] if r["Class"] == e)
            if n: ax.barh(i, n, left=left, color=colour[e], height=0.7, edgecolor=SURFACE, linewidth=2); ax.text(left + n / 2, i, n, ha="center", va="center", color=SURFACE, fontsize=10.5); left += n
    for e, n in ends: ax.plot([], [], "s", color=colour[e], ms=10, label=f"{CLASS.get(e, e)} ({n})")
    ax.set_yticks(range(len(ks)), [name(k) for k in ks]); ax.invert_yaxis(); ax.grid(axis="y", visible=False); ax.set_xlabel("enerji isteği"); ax.legend(loc="upper center", bbox_to_anchor=(0.5, -0.09), ncol=min(3, len(ends))); b.end(fig, "inis_sonuclari", "Güverteye iniş sonuçları", "istek", len(r0), "decks.csv", sha)
    off = sorted(v for r in r0 if (v := num(r.get("OffM"))) is not None); 
    if off:
        fig, ax = b.begin("İniş hassasiyeti", "Temas noktasının işaretin ortasına uzaklığı, birikimli"); ax.step([0, *off], [0, *[100 * (i + 1) / len(off) for i in range(len(off))]], where="post", color=CRAFT["cf-demirag"][1])
        for q in (50, 95): v = np.percentile(off, q); ax.plot(v, q, "o", color=ACCENT, ms=9, mec=SURFACE, mew=2); ax.annotate(f"P{q}: {v:.2f} m", (v, q), xytext=(10, -14), textcoords="offset points")
        ax.set_xlabel("metre"); ax.set_ylabel("inişlerin yüzdesi"); ax.set_ylim(0, 102); b.end(fig, "inis_hassasiyeti", "İniş hassasiyeti", "m", len(off), "decks.csv", sha)
    # A whole flight is a point: the rows of the meetings hold the net gain of the battery, which the aircraft's own use on the deck has made smaller.
    e = [(q["FromWh"], q["ToWh"]) for p in sorted(pathlib.Path(b.src["decks"]).glob("*/summary.json")) for q in (json.load(open(p, encoding="utf-8-sig")).get("Decks") or []) if q["FromWh"] > 0]
    if e:
        g, t = np.array(e).T; fig, ax = b.begin("Güvertede enerji aktarımı", "Bir nokta bir uçuş. Mavera'nın verdiği ve Demirağ'a ulaşan enerji; aradaki fark dönüştürücüde ısı olur."); m = g.max() * 1.05; ax.plot([0, m], [0, m], color=MUTED, lw=1, ls="--"); ax.text(m * 0.8, m * 0.84, "kayıpsız", color=MUTED); ax.plot(g, t, "o", ms=8, color=ACCENT, mec=SURFACE, mew=1); ax.set_xlabel("Mavera'nın verdiği, Wh"); ax.set_ylabel("Demirağ'a ulaşan, Wh"); ax.text(0.02, 0.94, f"toplam {t.sum():.0f} / {g.sum():.0f} Wh, verim {t.sum() / g.sum():.3f}".replace(".", ","), transform=ax.transAxes); b.end(fig, "enerji_aktarimi", "Enerji aktarımı", "Wh", len(e), "decks/*/summary.json", sha)


def relays(b):
    r0 = rows(pathlib.Path(b.src["relays"]) / "relays.csv"); sha = r0[0]["Commit"]; ks = sorted({r["Condition"] for r in r0}); two = [k for k in ks if {"B", "C"} <= {r["Group"] for r in r0 if r["Condition"] == k}] or ks
    fig, ax = b.begin("Röle, istasyonla sessizliği kısaltıyor mu?", "Sahadaki aracın istasyona hiçbir yoldan ulaşamadığı toplam süre. B: röle yok. C: röle istenebilir.", h=max(5, 2 + 0.55 * len(ks)))
    for i, k in enumerate(ks):
        m = {}
        for g in "BC":
            v = [x for r in r0 if r["Condition"] == k and r["Group"] == g and (x := num(r["SilentS"])) is not None]
            if v: m[g] = np.mean(v); ax.plot(v, [i + (0.13 if g == "C" else -0.13)] * len(v), "o", ms=6, color=GROUP["A"] if g == "B" else ACCENT, alpha=0.8); ax.plot(m[g], i + (0.13 if g == "C" else -0.13), "D", ms=10, color=GROUP["A"] if g == "B" else ACCENT, mec=INK, mew=1)
    ax.plot([], [], "D", color=GROUP["A"], ms=9, label="B, ortalama"); ax.plot([], [], "D", color=ACCENT, ms=9, label="C, ortalama"); ax.set_yticks(range(len(ks)), [name(k) for k in ks]); ax.invert_yaxis(); ax.grid(axis="y", visible=False); ax.set_xlabel("sessiz süre, s"); ax.legend(); b.end(fig, "role_sessizlik", "Röle ve sessizlik", "s", len(r0), "relays.csv", sha)
    c = [r for r in r0 if r["Group"] == "C"]; fig, ax = b.begin("Rölenin taşıdığı mesajlar", "Koşul başına ortalama, C grubu", h=max(5, 2 + 0.5 * len(ks))); kk = [k for k in ks if any(r["Condition"] == k for r in c)]
    for i, k in enumerate(kk):
        u = np.mean([num(r["PassedUp"]) or 0 for r in c if r["Condition"] == k]); d = np.mean([num(r["PassedDown"]) or 0 for r in c if r["Condition"] == k]); ax.barh(i - 0.19, u, height=0.34, color=CRAFT["cf-demirag"][1], label="araçtan istasyona" if i == 0 else None); ax.barh(i + 0.19, d, height=0.34, color=CRAFT["cf-mavera"][1], label="istasyondan araca" if i == 0 else None); ax.text(u, i - 0.19, f" {u:.0f}", va="center", fontsize=10); ax.text(d, i + 0.19, f" {d:.0f}", va="center", fontsize=10)
    ax.set_yticks(range(len(kk)), [name(k) for k in kk]); ax.invert_yaxis(); ax.grid(axis="y", visible=False); ax.set_xlabel("mesaj / deneme"); ax.legend(); b.end(fig, "role_mesajlari", "Rölenin taşıdığı mesajlar", "mesaj", len(c), "relays.csv", sha)


def series(folder, hz=0.5):
    f = pathlib.Path(folder) / "frames.jsonl.gz"; nxt, out = -1.0, []
    for l in (gzip.open(f, "rt", encoding="utf-8") if f.exists() else open(f.with_suffix(""), encoding="utf-8-sig")):
        i = l.find('"T":'); t = float(l[i + 4:l.find(",", i)])
        if t >= nxt: nxt = t + 1 / hz; out.append(json.loads(l))
    return out


def ground(ax, scene, names=False):
    """The land as the basin made it, seen from above."""
    n, m = scene["GridRows"], scene["GridColumns"]; z = np.array(scene["GroundZ"]).reshape(n, m); x0, y0, d = scene["GridMinX"], scene["GridMinY"], scene["GridStepM"]; box = (x0, x0 + d * (m - 1), y0, y0 + d * (n - 1))
    land = matplotlib.colors.LinearSegmentedColormap.from_list("land", ["#2E3A33", "#46523F", "#6B6A52", "#8C8576"]); light = matplotlib.colors.LightSource(315, 45); rgb = light.shade(np.clip(z, 0, None), cmap=land, blend_mode="soft", vert_exag=2.2, dx=d, dy=d, vmin=0, vmax=max(40, z.max()))
    wet = z < 0; deep = np.clip(-z / 6, 0, 1)[..., None]; rgb[..., :3] = np.where(wet[..., None], (1 - deep) * np.array([0.17, 0.38, 0.47]) + deep * np.array([0.07, 0.19, 0.28]), rgb[..., :3]); ax.imshow(rgb, origin="lower", extent=box, interpolation="bilinear"); ax.grid(False); ax.set_xlim(-800, 800); ax.set_ylim(-800, 800)
    edge = [matplotlib.patheffects.withStroke(linewidth=3, foreground="#0C1117")]
    for r in scene["Basin"]["Roads"]: q = np.array(r["Line"]); ax.plot(q[:, 0], q[:, 1], color="#B9B2A1", lw=1.4 if r["Kind"] == "asphalt" else 0.9, alpha=0.8)
    if names:
        for h in scene["Basin"]["Buildings"]: ax.plot(h["X"], h["Y"], "s", ms=3, color="#E8EDF3")
        put = []
        for p in scene["Basin"]["Places"]:
            y = p["Y"] + 22
            while any(abs(y - b_) < 42 and abs(p["X"] - a_) < 230 for a_, b_ in put): y -= 44
            put.append((p["X"], y)); ax.text(p["X"], y, p["Name"], ha="center", fontsize=10.5, path_effects=edge)
        for p in scene["Basin"]["Bridges"]: ax.plot(p["X"], p["Y"], "D", ms=8, color=ACCENT, mec="#0C1117"); ax.annotate(p["Name"], (p["X"], p["Y"]), xytext=(9, -13), textcoords="offset points", fontsize=9.5, color=ACCENT, path_effects=edge)


def work(b, s, run, sha):
    """Who owned which task and when, and who talked to whom."""
    kinds = {"sweep": ("tarama", "#4C9BE8"), "search": ("arama", "#1FA890"), "deliver": ("ulaştırma", "#FE5D02"), "relay": ("röle", "#C46BC0"), "sound": ("derinlik", "#D08A2E"), "charge": ("şarj", "#9887EF"), "land": ("iniş", "#9887EF")}; bars = []; moved = []
    for x in s["Supports"]:
        k = x["Call"]["Kind"]; owner = None; t0 = 0
        if k not in kinds: continue
        for q in x["Steps"]:
            if q["State"] == "Accepted" or (q["State"] in ("Assisting", "EnRoute") and q["By"] in CRAFT and owner != q["By"]):
                if owner: bars.append((owner, k, t0, q["AtS"], x["Call"]["CallId"]))
                if owner and owner != q["By"]: moved.append((q["AtS"], owner, q["By"]))
                owner, t0 = q["By"], q["AtS"]
            elif q["State"] in ("Completed", "Failed", "Cancelled", "Reassigned", "Released", "Negotiating") and owner: bars.append((owner, k, t0, q["AtS"], x["Call"]["CallId"])); last = owner; owner = None if q["State"] != "Negotiating" else owner
        if owner: bars.append((owner, k, t0, x["EndedS"] or s["SimSeconds"], x["Call"]["CallId"]))
    fig, ax = b.begin("Hangi işi, ne zaman, kim üstlendi", f"Her çubuk bir aracın üstlendiği iş. Koşu {run}.", h=6.4); names = list(CRAFT)
    for o, k, a, z, i in bars:
        if o in names and z > a: ax.barh(names.index(o), (z - a) / 60, left=a / 60, height=0.62, color=kinds[k][1], edgecolor=SURFACE, linewidth=1.5)
    for k in dict.fromkeys(k for _, k, *_ in bars): ax.plot([], [], "s", ms=10, color=kinds[k][1], label=kinds[k][0])
    ax.set_yticks(range(4), [CRAFT[n][0] for n in names]); ax.invert_yaxis(); ax.grid(axis="y", visible=False); ax.set_xlabel("görev dakikası"); ax.legend(ncol=6, loc="upper center", bbox_to_anchor=(0.5, 1.1)); b.end(fig, "is_sahipligi", "İş sahipliği", "dakika", len(bars), "summary.json, Supports", sha)
    who = ["GROUND", *CRAFT]; m = np.zeros((5, 5)); f = pathlib.Path(b.src["example"]) / "messages.jsonl.gz"
    for l in gzip.open(f, "rt", encoding="utf-8"):
        if '"what":"delivered"' not in l: continue
        o = json.loads(l); a, z = o.get("From"), o.get("at")
        if a in who and z in who: m[who.index(a), who.index(z)] += 1
    if m.sum():
        fig, ax = b.begin("Kim kime ulaştı", f"Yerine varan mesaj sayısı, benzetilmiş telsiz ve akustik hat. Koşu {run}.", w=9, h=7); ax.imshow(m, cmap=matplotlib.colors.LinearSegmentedColormap.from_list("s", [SURFACE, "#2F659E", "#B4D5FB"])); ax.grid(False); lab = ["İstasyon", *(c[0] for c in CRAFT.values())]
        for i in range(5):
            for j in range(5):
                if m[i, j]: ax.text(j, i, f"{int(m[i, j])}", ha="center", va="center", color=SURFACE if m[i, j] > m.max() * 0.6 else INK)
        ax.set_xticks(range(5), lab); ax.set_yticks(range(5), lab); ax.set_xlabel("alan"); ax.set_ylabel("gönderen"); b.end(fig, "mesaj_akisi", "Mesaj akışı", "mesaj", int(m.sum()), "messages.jsonl", sha)


def example(b):
    R = b.src["example"]; fr = series(R); man = json.load(open(pathlib.Path(R) / "manifest.json", encoding="utf-8")); sha, run = man.get("GitCommit", ""), man.get("RunId", pathlib.Path(R).name); T = np.array([f["T"] for f in fr]) / 60
    def of(k, get):
        v = []
        for f in fr:
            try: x = get(next(q for q in f["Vehicles"] if q["Id"] == k)); v.append(np.nan if x is None else x)
            except (KeyError, TypeError, StopIteration): v.append(np.nan)
        return np.array(v, float)
    def lines(name, title, sub, unit, get, only=None, **kw):
        fig, ax = b.begin(title, f"{sub} Koşu {run}.", **kw); ends = []
        for k, (n, c) in CRAFT.items():
            if only and k not in only: continue
            y = of(k, get)
            if np.isfinite(y).any(): ax.plot(T, y, color=c, label=n)
        ax.set_xlabel("görev dakikası"); ax.set_ylabel(unit); ax.legend(ncol=4, loc="upper center", bbox_to_anchor=(0.5, 1.08)) if not only or len(only) > 1 else None; return fig, ax
    fig, ax = lines("x", "Enerji, görev boyunca", "Bataryada kalan enerjinin başlangıca oranı.", "yüzde", lambda v: 100 * v["Detail"]["Energy"]["RemainingWh"] / v["Detail"]["Energy"]["InitialWh"]); ax.set_ylim(0, 105); b.end(fig, "enerji_zaman", "Enerji, görev boyunca", "%", len(fr), run, sha)
    fig, ax = lines("x", "Demirağ'ın yüksekliği", "Nehir düzeyine göre. Sıfıra yakın yerler iniş ve kalkıştır.", "m", lambda v: v["Position"]["Z"], ["cf-demirag"]); b.end(fig, "yukseklik", "Demirağ'ın yüksekliği", "m", len(fr), run, sha)
    def four(name, title, sub, unit, get, second=None, h=7.6):
        """One panel for each vehicle; the same scale for all."""
        fig, axs = b.begin(title, f"{sub} Koşu {run}.", nrows=2, ncols=2, sharex=True, sharey=True, h=h)
        for ax, (k, (n, c)) in zip(axs.flat, CRAFT.items()):
            if second: ax.plot(T, of(k, second[1]), color=MUTED, lw=1.2, label=second[0])
            ax.plot(T, of(k, get), color=c, lw=1.2); ax.set_title(n, loc="left")
        for ax in axs[-1]: ax.set_xlabel("görev dakikası")
        for ax in axs[:, 0]: ax.set_ylabel(unit)
        return fig, axs
    fig, axs = four("x", "Konum kestirim hatası ve aracın kendi belirsizliği", "Renkli: gerçek hata, yalnız hakem bilir. Gri: aracın bildirdiği bir standart sapma.", "m", lambda v: v["EstimateErrorM"], ("kendi belirsizliği", lambda v: v["Detail"]["PositionStdM"])); b.end(fig, "konum_hatasi", "Konum kestirim hatası", "m", len(fr), run, sha)
    fig, axs = four("x", "Sürat", "Yere göre gerçek sürat.", "m/s", lambda v: v["SpeedMps"] if "SpeedMps" in v else math.hypot(v["Velocity"]["X"], v["Velocity"]["Y"])); b.end(fig, "surat", "Sürat", "m/s", len(fr), run, sha)
    fig, axs = four("x", "Çekilen güç", "Bataryadan çekilen elektrik gücü.", "W", lambda v: v["Detail"]["PowerW"]); b.end(fig, "guc", "Çekilen güç", "W", len(fr), run, sha)
    s = json.load(open(pathlib.Path(R) / "summary.json", encoding="utf-8")); work(b, s, run, sha)
    keys = [("RainMmPerHour", "yağmur, mm/saat", CRAFT["cf-demirag"][1]), ("RiseM", "nehir yükselmesi, m", CRAFT["cf-mavera"][1]), ("FlowFactor", "akış katsayısı", CRAFT["cf-derun"][1]), ("VisibilityM", "görüş, m", CRAFT["cf-arazi"][1])]
    fig, axs = b.begin("Havzanın değişen koşulları", f"Araçlar bu değerleri bilmez, yalnız ölçtüklerini bilir. Koşu {run}.", nrows=4, sharex=True, h=8.2)
    for ax, (k, n, c) in zip(axs, keys): ax.plot(T, [f["Basin"][k] for f in fr], color=c); ax.set_title(n, loc="left")
    axs[-1].set_xlabel("görev dakikası"); b.end(fig, "ortam", "Havzanın koşulları", "çeşitli, başlıklarda", len(fr), run, sha)
    # map
    scene = json.load(open(pathlib.Path(R) / "scene.json", encoding="utf-8-sig"))
    fig, ax = b.begin("Görev alanı: Birleşen Nehirler", f"Tohumdan üretilen arazi, köyler, yollar ve köprüler. Koşu {run}.", w=10.4, h=10.6); ground(ax, scene, names=True); ax.set_xlabel("doğu, m"); ax.set_ylabel("kuzey, m"); b.end(fig, "gorev_alani", "Görev alanı", "m", scene["GridColumns"] * scene["GridRows"], "scene.json", sha)
    fig, ax = b.begin("Araçların izlediği yol", f"Dört aracın gerçek yörüngesi. Daire: yardım ulaştı, çarpı: ulaşmadı. Koşu {run}.", w=10.4, h=10.6); ground(ax, scene)
    for k, (n, c) in CRAFT.items(): ax.plot(of(k, lambda v: v["Position"]["X"]), of(k, lambda v: v["Position"]["Y"]), color=c, lw=2, label=n, path_effects=[matplotlib.patheffects.withStroke(linewidth=3.6, foreground="#0C1117")])
    for p in fr[-1]["Basin"]["People"]: done = p["SuppliedS"] is not None; ax.plot(p["X"], p["Y"], "o" if done else "X", ms=11, color=GOOD if done else BAD, mec=INK); ax.annotate(p["Id"], (p["X"], p["Y"]), xytext=(8, 6), textcoords="offset points", fontsize=10, path_effects=[matplotlib.patheffects.withStroke(linewidth=3, foreground="#0C1117")])
    ax.set_aspect("equal"); ax.set_xlabel("doğu, m"); ax.set_ylabel("kuzey, m"); ax.legend(ncol=4, loc="upper center", bbox_to_anchor=(0.5, 1.05)); b.end(fig, "yollar", "Araçların yolu", "m", len(fr), run, sha)


def live(b):
    r = rows(b.src["live"]); t = np.array([num(x["sim_s"]) or 0 for x in r]) / 60; keep = t > 0
    fig, axs = b.begin("Gerçek zamanlı görevde hesap yükü", "Studio, FleetSim, dört Runtime ve dört HydRust aynı bilgisayarda. Kesikli çizgi 50 ms sınırı.", nrows=2, sharex=True, h=7.4)
    for ax, k, n, c in ((axs[0], "step_p95_ms", "adım süresi P95, ms", CRAFT["cf-demirag"][1]), (axs[1], "real_time_factor", "gerçek zaman katsayısı", CRAFT["cf-mavera"][1])):
        y = np.array([np.nan if num(x[k]) is None else num(x[k]) for x in r]); ax.plot(t[keep], y[keep], color=c, lw=1.5); ax.set_title(n, loc="left")
    axs[0].axhline(50, color=BAD, ls="--", lw=1.5); axs[0].set_yscale("log"); axs[0].set_yticks([1, 5, 10, 50, 100, 300], ["1", "5", "10", "50", "100", "300"]); axs[0].minorticks_off(); axs[1].set_xlabel("görev dakikası"); b.end(fig, "gercek_zaman", "Gerçek zamanlı hesap yükü", "ms; katsayı", int(keep.sum()), pathlib.Path(b.src["live"]).name, b.src.get("commit", ""))


def load(b):
    r = rows(b.src["load"]); t = np.array([num(x["wall_s"]) or 0 for x in r]) / 60; of = lambda k: np.array([np.nan if num(x[k]) is None else num(x[k]) for x in r]); fig, axs = b.begin("Gerçek zamanlı görevde bilgisayarın yükü", "Studio (3B çizim ve film kaydı), benzetim, Runtime ve HydRust süreçleri, Gateway aynı bilgisayarda", nrows=3, sharex=True, h=8.6)
    for ax, ks, n in ((axs[0], (("cpu_percent", "bütün bilgisayar", MUTED), ("studio_cpu_percent", "Studio", CRAFT["cf-demirag"][1]), ("fleet_cpu_percent", "filo", CRAFT["cf-mavera"][1])), "işlemci, %"), (axs[1], (("studio_mb", "Studio", CRAFT["cf-demirag"][1]), ("fleet_mb", "filo", CRAFT["cf-mavera"][1]), ("gateway_mb", "Gateway", CRAFT["cf-derun"][1])), "bellek, MB"), (axs[2], (("gpu_percent", "ekran kartı", CRAFT["cf-arazi"][1]),), "ekran kartı, %")):
        for k, l, c in ks: ax.plot(t, of(k), color=c, lw=1.5, label=l)
        ax.set_title(n, loc="left"); ax.set_ylim(0, 1.3 * max(np.nanmax(of(k)) for k, _, _ in ks))
        if len(ks) > 1: ax.legend(ncol=3, loc="upper right")
    axs[2].set_xlabel("dakika"); b.end(fig, "bilgisayar_yuku", "Gerçek zamanlı görevde bilgisayarın yükü", "%; MB", len(r), pathlib.Path(b.src["load"]).name, b.src.get("commit", ""))


def physics(b):
    r = rows(b.src["physics"]); print(list(r[0]))


def p09(b):
    d = json.load(open(b.src["p09"], encoding="utf-8")); fig, ax = b.begin("P09: aynı 75 deniz görevi, önce ve sonra", "Tam biten görev, grup başına 15 görev. Ayrı bir sürüm ve ayrı bir görevdir; havza sonuçlarıyla toplanmaz.")
    for i, (n, o, k) in enumerate(d["groups"]): ax.bar(i - 0.2, o, 0.36, color=GROUP["A"], label="P08" if i == 0 else None); ax.bar(i + 0.2, k, 0.36, color=ACCENT, label="P09" if i == 0 else None); ax.text(i - 0.2, o + 0.2, o, ha="center"); ax.text(i + 0.2, k + 0.2, k, ha="center")
    ax.set_xticks(range(len(d["groups"])), [g[0] for g in d["groups"]]); ax.set_ylim(0, 17); ax.grid(axis="x", visible=False); ax.set_ylabel("tam biten görev / 15"); ax.legend(ncol=2); b.end(fig, "p09", "P09 önce ve sonra", "görev", 75, "P09 campaign-6, P08 campaign-4", d["commit"])


def main():
    src = json.load(open(sys.argv[1], encoding="utf-8")); b = Book(src, sys.argv[2])
    for names, draw in ((("campaign", "statistics"), campaign), (("decks",), decks), (("relays",), relays), (("sensors",), lambda b: conditions(b, "sensors", "Sensör arızaları", "D grubunun görevleri, her biri tek bir arızayla. Her nokta bir görev.", "sensor_arizalari")),
                        (("energy",), lambda b: conditions(b, "energy", "Sınırlı enerji", "D grubunun görevleri, başlangıçta eksik ya da görevde azalan enerjiyle. Her nokta bir görev.", "sinirli_enerji")), (("example",), example), (("live",), live), (("load",), load), (("p09",), p09)):
        if b.has(*names): draw(b)
        else: b.skipped.append("/".join(names))
    json.dump(b.index, open(b.out / "index.json", "w", encoding="utf-8"), indent=1, ensure_ascii=False)
    sys.stdout.reconfigure(encoding="utf-8"); print(len(b.index), "figures; skipped:", ", ".join(b.skipped) or "none")


if __name__ == "__main__":
    main()
