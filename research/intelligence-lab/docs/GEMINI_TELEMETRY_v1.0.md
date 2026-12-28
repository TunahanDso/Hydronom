# Gemini · Hydronom Intelligence Lab · Telemetri gereksinimleri v1.0

Durum öneri. Kapsam çevrimdışı SIL kayıtları. Runtime değişikliği içermez.
Kaynak incelemesi 503438b6c73c386579fb2b11fc0c68139209f3ba, LongMissionAdaptivePerformanceTests.cs.

## P0 — karşılaştırılabilir koşu

Her koşu için tek UTF-8 JSON nesnesi, kampanya için nesne dizisi. schema_version "1.0".
Zorunlu kimlikler experiment_id, run_id, vehicle_id, family, profile_digest, scenario_id,
scenario_digest, seed (gerçek simülasyon seed’i), learning_arm (Fixed / Passive / Active),
adt_mode (Disabled / Shadow / PredictiveAdvisory), model_hash (tam), git_commit_sha
(deneyi üreten sürüm), runtime_version, provenance, split, training_set ve evaluation_set.
Aynı karşılaştırmada başlangıç ve çevreyi sabitleyin. initial_state, environment,
sensor_profile, timestep (s) ve budget (s) gönderin. Bilinmeyen alan null ve eksiklik nedeni.
Üretilen raporun commit’i deney sürümü değildir.

## P0 — görev ve enerji

terminalStatus değerleri MissionCompleted, MissionFailed, MissionTimeout, MissionAborted,
EnergyReserveReached veya FixedTicksComplete. missionCompleted boolean, totalTicks gerçek sayı,
missionDurationSec, waypointsCompleted, waypointsTotal, totalPathLengthM, finalDistanceToTargetM,
meanCrossTrackErrorM, collisionCount, hold_position_ticks, unnecessary_hold_ticks ayrı.
energy_wh yalnızca görev tüketimi, learning_cost_wh yalnızca öğrenme maliyeti,
energy_basis "separate". Ortak eğitim maliyeti varsa tekrar saymamak için training_session_id
ve amortisman politikasını ekleyin. Rejenerasyon ayrı recovered_wh alanında.
Özetleri yuvarlamadan yazın. Doğrulamada durum-bayrak uyumu ve toplam tick sayısını kontrol edin.

## P1 — karar zinciri ve eğri

samples dizisinde tick, simTimeSec, correlationId (stratejiler arası ortak), motionExpected
(boolean), estX, estY, estZ (m), energyStepWh, controlMode, crossTrackErrorM, heldOutRmseM
(aynı değerlendirme kümesi), horizon (s), prediction, truth, observation, estimatedState,
activeTwinModelHash, candidates, selectedDecision, motionTarget, hydroLinkCommand, virtualOutput,
subsequentState ve missionOutcome. Hareket beklentisini gerçek hareketten bağımsız kaydedin.
Örneklerin zamanını ve sensör gecikmesini koruyun. Yalnızca simülasyon verisi.

## Geçiş

Mevcut xUnit satırını .log veya .txt olarak paylaşabilirsiniz. Bu satır tek başına seed,
model hash ve ADT içermediğinden eşleşmiş analize giremez. unnecHold toplam HoldPosition değildir.
Yeni alanlar için minör, birim veya anlam değişiklikleri için majör sürüm artırın.
