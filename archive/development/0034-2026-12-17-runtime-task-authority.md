# 0034 — Runtime görev otoritesi / Runtime task authority

**Date / Tarih:** 2026-12-17 · **M01.04** · CI acceptance pending / CI kabulü bekleniyor.

## Türkçe

- Runtime görev yöneticisini tek kilit altında çalıştıran `RuntimeTaskAuthority` ile giriş/çıkış görev kopyaları ayrıldı. Görevin tekrar atanması, temizlenmesi, waypoint değişimi ve aşama geçişi yeni bir otorite revizyonu oluşturur; sıradan rapor üretimi oluşturmaz.
- Algı kanıtı, planlama/geometry snapshot'ı, karar, controller adayı ve son simülasyon aktüasyon kapısı görev revizyonuna bağlandı. Eski waypoint için hesaplanmış kuvvet yeni göreve taşınamaz. Geçişte limiter ve aktüatör host modeli yeniden nötrlenir.
- STOP/EStop ve GoToPoint, command authority ile birlikte görev işlemini sıralar. Eksik X/Y veya sonlu olmayan hedef reddedilir. Senaryo tick'i ve durdurma aynı kilitte çalışır; bekleyen async senaryo yüklemesi STOP veya daha yeni başlatma tarafından geçersizleştirilebilir. Aynı konumda farklı objective kimliği eşdeğer sayılmaz.
- Testler: değişebilir koleksiyon sahipliği, tekrar atama, waypoint geçişi, eski algı/plan/output reddi ve gerçek TCP komutları; gecikmeli yükleyici ile STOP sırasında senaryo yarışı için deterministik regresyon.
- Sınır: yalnız Sim host; fiziksel çıkış izni, gerçek zaman, ağ kimlik doğrulaması, Core IMissionOrchestrator'ın bağımsız eşzamanlı kullanımı ve kapsamlı policy validation kabul edilmedi. Runtime explicit replacement tüm görev şeritlerini temizler; disarm görevleri korur.

## English

- Runtime task ownership is serialized by `RuntimeTaskAuthority`, with detached task collections. Explicit replacement, clear, waypoint progression and phase transitions increment authority revision; routine reporting does not.
- Perception evidence, planning/geometry, decisions, controller outputs and the final host-model actuation gate are bound to the task revision. Prior waypoint outputs cannot be held across a transition.
- STOP/EStop and GoToPoint serialize mission mutations with command authority. Incomplete or nonfinite coordinates are rejected. Scenario tick and stop share one lock; a pending asynchronous scenario load can be superseded. Equal coordinates do not imply equal objective ownership.
- Regression coverage: collection ownership, replacement, waypoint progression, stale evidence/plan/output rejection, real TCP commands and deterministic delayed scenario start cancellation.
- Scope: simulation host only. Physical I/O, real-time guarantees, network authentication, independent concurrent Core orchestration and comprehensive policy validation remain open. Explicit runtime replacement clears all mission lanes; disarm retains the mission.
