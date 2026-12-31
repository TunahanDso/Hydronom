> **[V2.2 · 192 görev · 461 bağımlılık](AUTONOMOUS_COMMISSIONING.md)** · 168 temel kart + 20 yazılım ve 4 dış kabul kartı. [Birleşik görev grafiği](HYDRONOM_TASKS_V2.json). Yeni paralel başlangıç **HYD-AC-01**. Aşağıdaki V2.1 sayıları, sıra ve sürüm kararları tarihsel kapsamı gösterir. Yeni paket planlandı.

> **[Cooperative Autonomy](COOPERATIVE_AUTONOMY.md)** · Operation Blue Horizon paketlerinin mevcut kartlarla ilişkisi ve açık kabul koşulları. Kart sayısı ve durumu değişmedi.

# Hydronom • Ekosistem ana planı V2.1

28 Aralık 2026 · 168 görev, 384 doğrudan bağımlılık, 21 bölüm. 60 eski F kimliği ve 100 V2.0 ek kart korunmuştur; 8 HYD-ADT kartı eklenmiştir.

- [Ana belge ve Gemini talimatları](HYDRONOM_MASTER_V2.md) — 09. bölüm Active Digital Twin, 18. bölüm güncel R3 promptu, 20. bölüm tüm kartlar.
- [Makine tarafından okunabilir görev listesi](HYDRONOM_TASKS_V2.json) — 168 görev, topolojik sıra ve çift yönlü bağımlılık.
- [Çevrimdışı rehber](HYDRONOM_MASTER_V2.html) — yeni kartlar ve arama dahil.

## Güncel kabul

[R3–R7 denetimi ve 109 açık kart](R3_R7_AUDIT.md) · [Çalıştırma ve ölçüm](SIL_MEASUREMENTS.md) · [Sürüm kararı](HYDRONOM_SOFTWARE_RELEASE_ACCEPTANCE_V2_1.md)

## Başlangıç ve devam

**Aktif dal `main`.** 28 Aralık 2026 tarihinde `development/f01-f02-core` geçmişiyle birlikte `main` dalına fast-forward aktarıldı. Önceki geliştirme dalları birleştirildi ve kaldırıldı. Haziran 2025 tarihli yedi `codex/*` dalı `archive/legacy-codex/*` etiketleri ile korunuyor. R3–R7 için güncel kabul kaydı yukarıdaki denetimdir. Yeni çalışmaya `origin/main` üzerinden devam et.

[İlk V2 kesiti](https://github.com/TunahanDso/Hydronom/tree/9f9ab0509024538491730c0a27e4d9f078dcccab). [R2 kabul commit'i](https://github.com/TunahanDso/Hydronom/commit/6f22d4c98ff847911baa2ccf66449b3468ad68d6), [CI 52237144405](https://github.com/TunahanDso/Hydronom/actions/runs/52237144405): Windows, Ubuntu, Web success. 54 kayıtlı kapalı yazılım görevi (11 tarihsel + 43 R1/R2 CI kabul kaydı), 109 açık yazılım ve 5 dış kabul. Yerel rapor 53 proje/184 xUnit/34 Rust/32 smoke; tüm deneyler bağımsız tekrar edilmedi.

**Sıradaki HYD-F13-03.** Git durumunu ve uzak dalı doğrula; R2'yi yeniden yazma. Yeni ADT görevleri R3/R4/R5/R7'ye bağlı, ADT-08 F15-03 sürüm kapısına bağlı zorunlu yazılım öncülüdür. Hydronom üst seviye otonomi, HydroLink ortak sözleşme, HydRust gerçek zamanlı yerel kontrol ve fiziksel cihaz I/O sahibi; Studio .NET/Avalonia, Rust wgpu görselleştirme. Shadow sıfır etki; fiziksel kabul X01–05 ile ayrı. Yeni ADT kartları planlanmıştır; uygulanmış oldukları iddia edilmez.
