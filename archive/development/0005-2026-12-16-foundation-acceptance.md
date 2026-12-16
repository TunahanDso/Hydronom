# 0005 · Foundation acceptance and main merge / Temel kabulü ve main birleşimi

Date / Tarih: 2026-12-16 (Europe/Istanbul).
Tested code / Test edilen kod: `f6111587f4f7cfed70a6d4541873d287eed96b99`
Main merge / Main birleşimi: `f66936c0c46c1a7d546e23bf11378714705ab59f`. The merge tree equals the tested tree (`ed536adb9cf3e1277cf949579d9f5503038d8a35`).
PR: https://github.com/TunahanDso/Hydronom/pull/8
CI: [Foundation and Studio](https://github.com/TunahanDso/Hydronom/actions/runs/49684138667), [HydRust contracts](https://github.com/TunahanDso/Hydronom/actions/runs/49684138634).

## English

Both Windows and Linux jobs passed every step: checkout, repository guard (937 active tracked paths), Runtime Release build, GroundStation Release build, Studio Release build, Gateway and contract test build, and actual local Gateway HTTP integration. Each OS passed 14 assertions: absent vehicle/sensor data, disconnected transport, stale input, fresh input, future timestamp rejection as fresh, JSON round trip, rejection of remote and non-origin URI, incompatible version, missing fields, oversized body, HTTP failure, cancellation, and live Gateway reporting an absent Runtime. Rust host tests, host-link example, ARMv7-R no_std check, .NET HR/1 smoke test and Release Runtime also passed. The previous rejected revision found an entirely commented historical SimpleDecision; it was archived in 0004 and the guard was not weakened. PR #8 was merged only after these results were successful, and its exact tree was confirmed. This report is documentation-only and does not modify tested code.

Limitations: no full solution build or every legacy smoke test claimed; Windows/Linux UI code compiled but no actual desktop window/compositor acceptance was run. No Jetson SPE BSP, HIL, physical sensors, outputs, real-time latency or safety certification. The Gateway is not authenticated; Studio is loopback-only. Studio is explicitly read-only. All future increments must build upon this verified base.

## Türkçe

Windows ve Linux işlerinin tüm adımları başarılı: checkout, depo politika denetimi (937 aktif takip edilen yol), Runtime Release, GroundStation Release, Studio Release, Gateway ve sözleşme testi derlemesi ve gerçek yerel Gateway HTTP entegrasyonu. Her işletim sisteminde 14 kontrol geçti: gözlenmeyen araç/sensör, kopuk bağlantı, bayat ve taze veri ayrımı, gelecekteki zamanın taze sayılmaması, JSON gidiş-dönüş, uzaktaki ve origin olmayan URI reddi, uyumsuz sürüm, eksik alan, fazla büyük gövde, HTTP hatası, iptal ve gerçek Gateway'in Runtime yokluğunu doğru bildirmesi. Rust host testleri, host-link örneği, ARMv7-R no_std kontrolü, .NET HR/1 smoke testi ve Runtime Release derlemesi de geçti. Önceki başarısız sürüm tümü yorum içindeki SimpleDecision dosyasını ortaya çıkardı; 0004 ile arşivlendi, kalite kuralı gevşetilmedi. PR #8 yalnızca bu kontroller geçtikten sonra main'e alındı; merge ağacının test edilen ağaçla aynı olduğu doğrulandı. Bu rapor sadece dokümantasyondur ve test edilmiş koda dokunmaz.

Sınırlar: bütün çözümün ve eski smoke testlerin tamamının çalıştırıldığı iddia edilmez; Windows/Linux masaüstü kodu derlendi fakat gerçek bir grafik oturumunda pencere kabulü yapılmadı. Jetson SPE BSP, HIL, gerçek sensör/çıkışlar, zamanlama gecikmesi ve güvenlik sertifikasyonu doğrulanmadı. Gateway kimlik doğrulaması yoktur, Studio sadece loopback ve salt okunurdur. Bundan sonraki bütün geliştirmeler bu kabul edilmiş temeli güçlendirmelidir.
