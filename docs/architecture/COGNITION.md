# Hydronom cognitive autonomy — Bilişsel otonomi

**Decision / Karar:** 2026-12-17 · extends / genişletir [K01–K11](../../archive/development/0020-2026-12-16-cognitive-architecture.md).  
**Design inputs / Tasarım girdileri:** Hydronom Külliyatı (16.12.2026), Irmak Yörük teknik incelemesi (16.12.2026), current Runtime authority and sensor/fusion acceptance records. These documents describe the target, not trained model or physical vehicle acceptance.

## 1. System boundary / Sistem sınırı

Hydronom is a multi-expertise, physics-constrained autonomy architecture, not an LLM application. Each expert produces an explicitly typed estimate, hypothesis, calibrated parameter candidate or task proposal. The owner of each domain evaluates it. An AI expert never owns raw sensor truth, the authoritative world, task replacement, actuator output, energy limits or HydRust safety.

```mermaid
flowchart TD
    Sensors["Sensor evidence / fusion"] --> State["Versioned state + world + task"]
    Physics["Nominal physics / digital twin"] --> State
    Power["Power, health and capability evidence (target)"] -.-> State
    State --> Shadow["Runtime cognition worker (simulation shadow)"]
    Shadow --> CV["Constant velocity baseline"]
    Shadow --> OLS["Bounded window regression"]
    CV --> Compare["Same-horizon measured-reference evaluation"]
    OLS --> Compare
    State -.-> JEPA["JEPA / semantic latent hypotheses"]
    State -.-> Dynamics["PINN calibration; Neural ODE / CfC residuals"]
    State -.-> RL["RL / constrained mission policy"]
    Operator["Operator / local SLM"] -.-> Draft["Typed mission draft + version-bound approval"]
    JEPA -.-> Owners["Domain owners / deterministic verification"]
    Dynamics -.-> Owners
    RL -.-> Owners
    Draft -.-> Owners
    State --> Owners
    Owners --> Control["Planner / controller / safety / allocator"]
    Control -. "independent target acceptance required" .-> HydRust["HydRust / physical I/O safety"]
```

Solid cognition links in this diagram refer only to implemented simulation shadow comparisons. Dotted expert/authority links are design targets. No path from the current shadow worker to control exists.

### Türkçe ilkeler

- Bir modelin çıktısı gerçek değildir: kaynak, araç, runtime oturumu, referans çerçevesi, birim, örnek zamanı, görev ve dünya revizyonu, model/sözleşme sürümü, hedef zaman ve belirsizlik taşınmalıdır. Fiziksel truth, gözlem, hipotez ve karar birbirine dönüşmez.
- JEPA/algı, dünya sahibi tarafından ölçüm ve geometrik kanıtla değerlendirilir. PINN kalibrasyonunun parametreleri dijital ikizin sürümlü sahibinden geçer. LNN/CfC/Neural ODE nominal dinamiğin yerine geçmez; yalnız doğrulanmış, sınırlı artık. RL yalnız sınırları ve uygulanabilirliği bilinen strateji önerir. SLM doğal dil/görev taslağı/açıklama üretir, komut otoritesi değildir.
- Uzmanların temposu farklıdır. Kontrol döngüsü çıkarım beklemez; kuyruklar, iş süreleri, bellek ve sonuç geçerliliği sınırlandırılır. Native/GPU model yüklemesi çekirdek süreçte sınırsız çalıştırılmaz; izole işçi, zaman bütçesi ve sonlandırma testleri gerekir. HydRust hiçbir öğrenilmiş modele bağımlı olmaz.
- Belirsizlik kalibre edilmediyse bilinmiyor olarak kalır. Parametre güncellemesi, model terfisi ve geri dönüş açık sürüm/değişiklik kararı ister; görev sırasında kendiliğinden eğitim veya kontrol yetkisi kazanmaz.
- Güç, enerji rezervi, ulaşılabilir wrench, yetenek ve emniyet kısıtları gerçek ölçüm/otorite kaynaklarından gelmelidir; mevcut motion sözleşmesi bu değerleri uydurmaz ve görev uygulanabilirliğine yetmez.

### English principles

- A model output is not truth. Bind every claim to vehicle, runtime session, frame, unit, sample time, task/world revision, model/schema identity, target time and uncertainty. Keep truth, observation, hypothesis and decision distinct.
- JEPA/learned perception proposes hypotheses to world ownership and independent geometry; PINN calibration publishes candidates to a versioned twin owner; Neural ODE/CfC/LNN provide bounded residuals only; RL proposes constrained mission strategies; SLM translates intent/explains and never commands.
- Different experts have different timescales. The control loop must not await inference. Bound mailboxes, work, memory and validity. Untrusted/native/GPU model execution needs an isolated worker, deadline and termination tests before integration. HydRust stays independent.
- Uncalibrated uncertainty stays unknown. Parameter/model promotion and rollback are independently versioned, tested decisions. No automatic live training or control authority.
- Power reserve, achievable wrench, capabilities and safety constraints come from verified owners. The current motion input does not synthesize them or assert task feasibility.

## 2. Implementation layout / Uygulama yerleşimi

| Actual path / Gerçek dizin | Responsibility / Sorumluluk |
|---|---|
| [Core/Cognition/Models](../../src/Hydronom.Core/Cognition/Models) | Session, source, revision, schema and model identity; trained artifact/dataset/evaluation hash shape (not artifact verification). |
| [Core/Cognition/Motion](../../src/Hydronom.Core/Cognition/Motion) | Typed SI motion observations, point forecasts, same-epoch validation and exact/interpolated reference evaluation. |
| [AI/Cognition/Motion](../../src/Hydronom.AI/Cognition/Motion) | Constant velocity and bounded ordinary least squares velocity regression, paired shadow experiment. |
| [Runtime/Cognition](../../src/Hydronom.Runtime/Cognition) | One worker, one queued observation, nonblocking publication, lifecycle control and historical diagnostic counters. |
| [AI clients/orchestration](../../src/Hydronom.AI) | Separate language-model advisory only; fixture moved to tests. |
| [Lifecycle smoke](../../tests/Hydronom.Runtime.LifecycleSmokeTest/Program.cs) and [real process check](../../scripts/check-runtime-cognition.ps1) | Analytical, provenance, failure, shutdown and actual Runtime shadow checks. |

No empty JEPA/PINN/LNN/RL folders are created. Add their domain-specific contracts and actual algorithms only when the respective prerequisite is met. Do not turn `Hydronom.AI` into the sole owner of every intelligent algorithm; domain owners remain in Core and Runtime composes them.

### First experiment / İlk deney

Simulation-only committed state supplies world-frame (p,v), in metres and m/s. The control state source sample time, task/world revisions and session are preserved. The deterministic baseline is (p_{t+h}=p_t+v_t h). The fitted expert estimates each axis of acceleration by ordinary least squares on velocity vs actual capture time over a bounded window; (p_{t+h}=p_t+v_t h+0.5 \hat a h^2). The fit is local, not a PINN, neural network or environmental force estimate. There is no trained neural model or predictive probability distribution.

Default shadow horizon 500 ms; source decimation 50 ms; maximum 16 samples, 1 s window, minimum 3 samples and 100 ms span, maximum 250 ms internal/reference gap. Nonfinite, duplicate, regressing, stale, unsupported domain and cross-epoch inputs are rejected/reset. A new task/world/profile epoch discards pending comparisons and fitted history. The paired forecasts share origin and target, with fit revision identities. Evaluate against exact later capture or a bounded interpolated reference (labelled); no future sample is used in the fit. Record per-model position error in metres; do not equate fit RMSE with predictive uncertainty. Historical diagnostics are read-only; no safety/control channel consumes them.

Default enabled **only in simulation**; `Runtime:Cognition:Enabled=false` disables the worker. A capacity-one mailbox drops new offers if full (counted); inference is not awaited on scheduler or actuation paths. The current managed algorithms are finite bounded loops; the worker has no general-purpose plugin execution, GPU or remote calls. An unhandled worker error terminates the shadow worker (reported) without granting authority or mutating physics.

## 3. Research and delivery gates / Araştırma ve teslim kapıları

The stages below are part of M02/M05/M06/M09, not independent promises. M01 sensor lifecycle/configuration and external component evidence work resumes after the foundation checkpoint.

| ID | Expert / Uzman | Prerequisite / Önkoşul | Acceptance evidence / Kabul kanıtı |
|---|---|---|---|
| C01 | Common provenance, model identity, bounded shadow motion experiment | M01 committed state, task/world and temporal contracts | Analytical acceleration comparison; invalid/time/epoch tests; CI and actual Sim process. Implemented in 0042, accepted in [0043](../../archive/development/0043-2026-12-17-cognition-foundation-acceptance.md). |
| C02 | Model/dataset registry, offline replay and experiment ledger | M02 versioned data, units, domain, capture, uncertainty | Content-addressed immutable artifacts, verified SHA-256 bytes, dataset lineage and held-out split, reproducible run, version rollback; no self-approval. |
| C03 | Classical state/perception baselines and uncertainty | M05 measurements, calibration, clocks, observation models | Reference error distributions, covariance consistency, dropout/latency, OOD and missingness; no unverified physical truth. |
| C04 | JEPA / temporal latent perception | C02–03, camera/sonar/LiDAR observation identities, calibrated geometry | Separate latent vs metric hypotheses, observation/action history; held-out detection/tracking or prediction metrics; uncertainty, latency/VRAM and missing-data tests; no collision guarantees. |
| C05 | PINN / physics-informed parameter identification | C02–03; platform-specific nominal dynamics, excitation, actuator/energy calibration | Identifiability, physical bounds, held-out state/power error vs nominal model; version-control candidate and rollback; never overwrite live physics from a training run. |
| C06 | Neural ODE, LNN/LTC/CfC or alternative residual models | C03–05; time-aligned actuator input and true residual dataset | A/B nominal vs nominal+bounded residual; stability, saturation, actual dt, OOD, timeout, reset, WCET/latency and rollback. Choose based on measured improvement, not name. |
| C07 | Constrained RL / mission optimization | C02, M06 twin, energy/capability/task owner and safe action set | Reproducible offline training/SIL, held-out scenarios, safety filter, energy/mission cost vs classical planner; no real exploration or direct actuation. |
| C08 | Neuro-symbolic typed mission reasoning / SLM | M04 authority, M06 mission types, geometry, capability/energy feasibility | Schema + rule/constraint validation; draft digest and bounded approval; invalidation on changes; adversarial/malformed text rejection. Text suggestion alone is not accepted execution. |
| C09 | Target inference isolation, model deployment, resource scheduling | C02 and per-expert metrics | CPU reference parity, bounded IPC, timeout/quarantine, memory/latency p50/p95/p99/max under control load, OOD withdrawal, artifact authenticity and rollback. |
| C10 | SIL/HIL/field and operator projection | M08/09, separate HydRust and physical I/O acceptance | Fault injection, independent safety tests, measured power/wrench, domain-transfer evidence, qualified field procedures, distinguish shadow/validated/operational UI. |

## 4. Technology decisions / Teknoloji kararları

**Chosen now:** .NET 8/C# core, immutable typed contracts, managed bounded reference algorithms, `System.Threading.Channels` mailbox, independent Rust/HydRust target. No new inference/training dependency or Python/C source. Model identity is not a signature or a deployment authorization.

**Candidate after measurable acceptance, not installed:**
- [ONNX Runtime .NET](https://onnxruntime.ai/docs/get-started/with-csharp.html) for portable inference with CPU as golden reference; [execution providers](https://onnxruntime.ai/docs/execution-providers/) (CUDA / TensorRT / others) only when target-compatible and parity, resource and isolation checks pass. No claim of supported Jetson package, latency or model export compatibility without actual target build.
- [.NET TorchSharp](https://github.com/dotnet/TorchSharp) as a candidate for separate offline tensor training and experiments. Export parity, license, reproducibility and target runtime support are explicit gates. Native dependencies remain third-party binaries; no new C/C++ or Python production source.
- Consider constraint solvers, EKF/UKF or factor graphs, state-space identification, probabilistic uncertainty calibration, constrained trajectory optimization and model predictive control as classical comparators. Select concrete libraries/algorithms only against platform needs and tests; no automatic algorithm preference.

C02 must define artifact format and loading verification before any actual learned model runtime adapter. Research approaches are grounded in the supplied technical documents and model cards; each implementation needs reproducible baseline comparison. Do not bundle dummy weights, fabricated metrics or physical/field performance claims.

## 5. Operational boundary / Operasyon sınırı

The language-model gateway now uses the shared textual advisory validator and never waives operator review. The advisory response explicitly marks physical feasibility unvalidated. The fixture provider lives only in test code. None of these text checks is a constraint proof. Current motion forecasts and results are diagnostic; nominal physics, planning, safety limiter, actuator allocation and HydRust authority remain unchanged.

Yeni gerçek model eklenirken hedef modelin artifact özeti, veri kökeni, eğitim/kalibrasyon koşulu, platform alanı, bağımsız doğrulama, önkoşullar, belirsizlik ve son kullanma zamanı tasarımdan önce tanımlanır. Runtime dış dünyadan gelen bir model bildiriminin kendi kendine yetkili olduğunu kabul etmez.
