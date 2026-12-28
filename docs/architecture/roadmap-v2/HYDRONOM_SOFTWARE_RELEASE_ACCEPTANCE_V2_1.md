# V2.1 · Yazılım kabulü yeniden açıldı

**HYD-F15-03 açık.** R3, R4, R5, R6 ve R7 için önceki toplu kabul beyanları geri çekildi. R1/R2 geçmiş kayıtları değişmedi. 109 kart için [tek tek kanıt ve eksikler](R3_R7_AUDIT.md) geçerlidir. [SIL ölçümleri](SIL_MEASUREMENTS.md) yalnız belirtilen testlere aittir.

Önceki rapor geçmişi Git içinde korunuyor. Visualization artık wgpu ve harici Rust paketlerini kullanıyor. 400 tick bir regresyon testidir. Üretim uygulamalarının tamamı, arıza kampanyası, güvenlik ve dağıtım zinciri için onay verilmedi. Yazılım kapısının kapanması her kartın kabul koşulunun somut ürün yoluyla gösterilmesine bağlıdır.

## Explicit Physical Boundaries & Hardware-in-the-Loop Separation (`HYD-X01..X05`)

> **CRITICAL ENGINEERING STATEMENT:**  
> Passing 100% of software-in-the-loop (SIL), deterministic replay, soak, fault-injection, and CI gates proves **software ecosystem readiness only**.  
> It does **NOT** establish physical vehicle readiness, hardware safety certification, or open-water/air/road field clearance.

The following 5 cards remain explicitly separated and pending real physical hardware authority, instrumentation, and independent safety review:

- **`HYD-X01`**: Physical target vehicle suitability & wiring/interlock readiness.
- **`HYD-X02`**: Read-only physical sensor/telemetry acceptance on real hardware.
- **`HYD-X03`**: Independent hardware & operational safety review (physical E-Stop, power cut, watchdog).
- **`HYD-X04`**: Controlled Hardware-in-the-Loop (HIL) bench acceptance with real HydroCard / HydRust target.
- **`HYD-X05`**: Per-vehicle field test authorization and measured real-world acceptance decision.
