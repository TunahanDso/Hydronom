# P08 ile ATLAS P07 (PR 44) birlikte

30 Aralık 2026. `development/crosscurrent-studio-p08` (`3b286ae3`) ile `origin/development/grok-atlas-p07-completion` ayrı ve geçici bir çalışma ağacında birleştirildi.
Birleşim hiçbir dala yazılmadı. PR 44'ün dalına dokunulmadı. Üretim yetkisi verilmedi; bütün çıkışlar `VirtualOnly`.

## Çakışmalar

İki tarafta da değişen yedi dosya var. Beşini Git kendisi birleştiriyor. Kalan ikisi elle çözülüyor ve ikisinde de iki tarafın davranışı korunuyor:

| Dosya | Çakışan yer | Çözüm |
|---|---|---|
| `Runtime/CommandServer.cs` | `using` sırası; `ControlMissionDirect` (P08) ile `TrySetManualModeDirect` ve kiralı `TrySetManualDrive` (P07) aynı yerde | P07'nin `using` listesi ve `Hydronom.Runtime.Tasks`; üç yöntem yan yana; eski, kirasız `TrySetManualDrive` imzası düşer |
| `Runtime/Execution/HydRustHostProcessExecutor.cs` | Aynı okuyucu iş parçacığının iki ayrı yorumu | Yorumlardan biri |

## Birleşik kodda çalıştırılan testler

| Paket | Sonuç |
|---|---|
| Security.Tests | 14/14 |
| Core / Runtime / Studio / FleetSim (canlı olmayan) | 192 / 103 / 178 / 119, hepsi geçti (Runtime için aşağıdaki nota bakın) |
| `P07CompletionProcessTests`, gerçek Gateway ve Runtime süreçleri | 2/2 |
| `LiveFleetTests`, üç Runtime ve üç `hydrust-host` | 3/3 |

`AllEightProfiles_ExecuteThroughRealHydRustHost…` beş paket ve arka planda beş görev birlikte çalışırken **bir kez kaldı**. Tek başına ve ardından üç tam tekrarda geçti.
Neden saptanmadı; yük altında zaman aşımı olası, ama gösterilmedi. Süre sınırı değiştirilmedi. Kabul testlerinin tamamı birleşik kodda çalıştırılmadı.

## Sorulanlar

| Soru | Yanıt | Kanıt |
|---|---|---|
| Köprü kapalı veya ulaşılamazken Gateway "uygulandı" diyebilir mi? | Hayır, kabul edilmemiş yanıt döner | `P07_01_GatewayNeverReturnsAcceptedTrue_WhenBridgeDisabledOrUnreachable` |
| Yinelenen veya değiştirilmiş komut etki yapar mı? | Hayır | `SignedBridge_AcceptsValidCommand_RejectsTamperedOrReplayedWithZeroSideEffects_AndRevokesLeaseOnDisconnect` |
| Bağlantı kopunca operatör kirası kalır mı? | Hayır, geri alınır | aynı test |
| İmzasız komut kabul edilir mi? | Varsayılan olarak hayır | `P07_02_CommandServer_RejectsUnauthenticatedByDefault_EnforcesAuthReplayAndManualLease` |
| Acil durdurma hız sınırına takılır mı? | Hayır | `P07_08_RateLimiter_NeverBlocksEmergencyStop_AndLeaseManagerIsolatesVehicles` |
| Motor kapasitesi olmayan profil sessizce sıfırla sürülür mü? | Hayır, reddedilir | `ResolveHostChannels_RejectsMotorizedProfileWithZeroThrustCapacity_NeverFallsBackToZeroNewtons` |

## Birleştirirken dikkat edilecekler

- **Davranış değişir:** imzasız `CommandServer` istemcileri artık reddedilir. PR 45 ve P08 üzerindeki eski istemcilerin ya imzalaması ya da yalıtılmış SIL'de açıkça izin alması gerekir.
- **`HoldMission`, `ResumeMission` ve `ReturnHome` elle sürüş kirasından geçmez.** Birleşik kodda bu komutlar da imza, rol, araç kimliği, süre ve yineleme denetiminden geçer.
  Elle sürüş kirası başka bir operatördeyken ikinci bir yetkili operatör yine de görevi durdurabilir veya eve gönderebilir. Güvenli yönde komutlar oldukları için bu bilinçli olabilir;
  `ResumeMission` için karar verilmesi gerekir.
- **Filo iletileri imzasızdır.** `HYDFLEET/1` akustik ve radyo iletileri benzetimde kimlik doğrulaması taşımaz. P07'nin imzası yalnız operatör komut yolundadır. Gerçek bağlantı için HydroLink tarafında ayrı iş gerekir.
- Kapanış sırası (köprü, komut sunucusu, HydRust) birleşik kodda yalnız yukarıdaki süreç testleriyle sınandı.
