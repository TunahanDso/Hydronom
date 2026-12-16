# 0028 — Simulation control state ownership / Simülasyon kontrol durumu sahipliği

Date / Tarih: 2026-12-17  
Base / Temel: `4f7c116e602e6a35c8b0c63fecb7c8f3ff8288c2`  
Scope / Kapsam: M01.04, M01.07 — proposed, CI pending / öneri, CI bekleniyor.

## Türkçe

**Neden:** Ana döngünün değişebilir yerel durumu, dış konum önbelleği, hareket telemetrisi ve tanısal füzyon arasındaki örtük kopyalama kaynak ve zaman bilgisini kaybettirebiliyordu. Külliyattaki ortak durum ilkesi, farklı anlamlara sahip durumları tek bir değişebilir nesneye zorlamak anlamına gelmez.

**Karar:** Sim modunda tek yazarlı `SimulationControlState` fiziksel-model döngüsü durumunu taşır. Başlangıç bilinmeyen kaynak, örnek zamanı yok ve revizyon 0'dır. Sonraki geçerli fiziksel-model adımı veya açıkça izin verilmiş, sonlu, UTC, monoton ve taze dış konum örneği atomik snapshot üretir. Reddedilen dış aday önceki snapshot'ı değiştirmez; eski önbellek fiziksel adım sonrasında tekrar yetki kazanmaz. Yalnız sentetik fizik adımı tanısal füzyona fiziksel gerçek örneği sağlar; dış konum sentetik sensör zincirinde tekrar üretilmez. Gateway hareket özetinde isteğe bağlı revizyon ve map frame birlikte doğrulanır; eski sözleşme korunur. Araç kimliği etkin profil > senaryo > telemetri > varsayılan önceliğiyle yürütme başlangıcında sabitlenir.

**Dosyalar:** Runtime StateRuntime/SimulationControlState, Vehicles/RuntimeVehicleIdentity, RuntimeScenarioController, Program ve ExternalPose/OpsTelemetry/RuntimeTelemetry/SyntheticPhysics parçaları; Gateway RuntimeSummary mapper; üç mevcut smoke projesi (OpsVehicleProfileTelemetry, RuntimeSummaryIngress, ScenarioVehicleProfileSnapshot).

**Alternatif:** Tanısal kestirimi doğrudan kontrol yetkisi yapmak, gerekçesiz kaynak değişimi ve çevrimsel sentetik ölçüm riski yaratır. Bu nedenle fiziksel-model ve tanısal kestirim sınırı korunur.

**Kabul planı:** Foundation and Studio Windows/Linux Release derlemesi, tam bağımsız smoke matrisi, canlı Gateway/Studio ve HydRust contracts; yeni regresyonlar mevcut smoke projeleri içinde çalışır. CI sonuçları ayrı kabul kaydında belirtilecek. Bu aşamada yerel derleme veya HIL yapılmadı.

**Sınırlar:** Tek yazarlı Sim yürütmesi; gerçek aktüatör yetkisi veya ortak operasyonel füzyon tamamlanmadı. Dış konumda tanısal füzyon ilerletilmez; sağlık özeti eski kalabilir. Kaynak değişiminde örnek zamanı önceki kaynakla karşılaştırıldığında geri gidebilir; Gateway'in zaman kontrolü bunu reddedebilir. Revizyon süreç içidir, yeniden başlatmada sıfırlanır. Frame dönüşümü yapılmaz. Sonraki adım: scheduler, limiter ve aktüatör girişlerinin veri geçerliliği ve zaman sınırları.

**Geri dönüş:** Kabul edilmezse dal birleştirilmez; kabul sonrası tek kod merge commit'i geri alınabilir, kabul kayıtları tarihsel kanıt olarak saklanır.

## English

**Reason:** The mutable loop state, external-pose cache, movement telemetry and diagnostic fusion previously had implicit copying boundaries that could lose provenance. A common state contract does not imply conflating physical simulation truth and estimated state.

**Decision:** The simulation loop owns one single-writer `SimulationControlState`. Its initial snapshot has unknown source, no sample time, and revision zero. Valid physical-model steps and explicitly enabled finite, fresh, UTC, monotonically ordered external observations commit snapshots; rejection leaves state unchanged. A cached observation cannot regain authority after physics resumes. Only actual synthetic physics steps produce diagnostic physics-truth samples. Optional revision and map frame are validated together in Gateway, preserving legacy messages without either field. Vehicle identity resolves active profile > scenario > telemetry > default and is fixed at startup.

**Files:** Runtime state owner and identity resolver, scenario controller, Program and four ProgramParts, Gateway runtime summary mapper, three existing smoke projects.

**Alternative rejected:** Making the diagnostic estimate implicitly own simulation physics would introduce unreviewed authority transitions and feedback into synthetic sensors.

**Acceptance plan:** Foundation and Studio Windows/Linux Release, independent smoke matrix, live Gateway/Studio and HydRust contracts. New cases are part of existing smoke executables; record actual CI results separately. No local build or HIL at this stage.

**Limitations:** Simulation-only, single-writer scope, not physical actuator authority or a completed shared operational fusion migration. Diagnostic health can become stale while external pose is active. Across source transitions, sample time may regress relative to another source; Gateway's ordering checks may reject such movement. Revision is process-local; frame transformation is not implemented. Next: scheduler, limiter and actuator inputs, validity and timing boundaries.

**Rollback:** Do not merge on failed acceptance; after merge revert the code merge commit if needed, preserving historical evidence.
