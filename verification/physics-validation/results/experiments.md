# Deney kayıtları

Tested source `53dab558650dbd9c124265b972b7092124d34356`. Production sources identical to `44c663533402305c7f611c56434aad2d34491bf5`: `True`.

## E01-LIVE-V — Sabit kuvvet altında hız

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Derun UUV
- Analitik referans: v = F t / m
- Varsayımlar: Sürükleme sıfır; gövde +X kuvveti; yerçekimi yok.
- Birimler: N, kg, s, m/s
- Beklenen davranış: Hız analitik değere oturur.
- Ölçülen sonuç: vx=1.33333333 m/s
- Beklenen / ölçülen: 1.33333333 / 1.33333333
- Mutlak / bağıl hata: 1.33226763E-15 / 9.99200722E-16
- Tolerans: 1E-09. Sıfır sürüklemede yarı-örtük Euler hızı analitik ile aynıdır; 1e-9 sayısal yuvarlama payıdır.
- Geçerlilik aralığı: dt<=0.05 s, |F|/m sonlu, hız tavanı kapalı.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: F=18 N; m=13.5 kg; T=1 s; dt=0.02 s; drag=0

## E01-LIVE-X — Sabit kuvvet altında konum

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Derun UUV
- Analitik referans: Sürekli analitik x = F t^2 / (2 m). Yarı-örtük Euler kapalı biçimi x = a dt^2 N(N+1)/2.
- Varsayımlar: Aynı koşu. Bu satır sürekli analitiğe göre sapmayı ve Euler kapalı biçimini birlikte raporlar.
- Birimler: m
- Beklenen davranış: Yarı-örtük Euler konumu sürekli analitiğin 0.5 a dt T kadar önündedir. Bu, dt kırpması değildir.
- Ölçülen sonuç: x=0.68 m; surekli analitik=0.666666667 m; Euler kapali bicim=0.68 m; surekli sapma=0.0133333333 m
- Beklenen / ölçülen: 0.68 / 0.68
- Mutlak / bağıl hata: 2.22044605E-16 / 3.26536184E-16
- Tolerans: 1E-09. Beklenen değer yöntem kapalı biçimidir. 1e-9 m yuvarlama payıdır. Sürekli analitiğe göre 0.0133 m sapma birinci mertebe yöntem sınırıdır, NEPTUNE-003 dt kırpması değildir ve tek başına kusur sayılmaz.
- Geçerlilik aralığı: dt=0.02 s, T=1 s, sürükleme 0, dt<=0.05 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: F=18 N; m=13.5 kg; T=1 s; dt=0.02 s; drag=0
- Not: Yöntem sınırlaması: semi-implicit Euler. NEPTUNE-003 ayrı E15 satırındadır.

## E01-LIB-X — Sabit kuvvet, kütüphane RK4 konum

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Derun UUV
- Analitik referans: x = F t^2 / (2 m)
- Varsayımlar: RK4 sabit kuvvet; ek kütle kapalı.
- Birimler: m
- Beklenen davranış: RK4 sabit ivmede konumu makine hassasiyetinde tutar.
- Ölçülen sonuç: x=0.666666667 m; vx=1.33333333 m/s
- Beklenen / ölçülen: 0.666666667 / 0.666666667
- Mutlak / bağıl hata: 4.4408921E-16 / 6.66133815E-16
- Tolerans: 1E-10. RK4 polinom yörüngede yuvarlama düzeyinde kalır; 1e-10 m yeterlidir.
- Geçerlilik aralığı: dt=0.02 s, T=1 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: F=18 N; m=13.5 kg; dt=0.02 s; RK4

## E02-LIVE-W — Sabit moment altında açısal hız

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: generic rigid body
- Analitik referans: omega = tau t / I
- Varsayımlar: Tek eksen; jiroskopik terim bu eksende sıfırdır; sönüm yok.
- Birimler: N·m, kg·m^2, rad/s
- Beklenen davranış: Yaw hızı analitik değere oturur.
- Ölçülen sonuç: wz=0.222222222 rad/s (12.7323954 deg/s)
- Beklenen / ölçülen: 0.222222222 / 0.222222222
- Mutlak / bağıl hata: 2.77555756E-17 / 1.2490009E-16
- Tolerans: 1E-09. Tek eksen sabit momentte yarı-örtük Euler hızı tamdır.
- Geçerlilik aralığı: dt<=0.05 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: tau=0.4 N·m; Izz=1.8; T=1; dt=0.02

## E02-LIB-W — Sabit moment, kütüphane RK4

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Derun UUV
- Analitik referans: omega = tau t / Izz
- Varsayımlar: Sönüm yok; tek eksen.
- Birimler: rad/s
- Beklenen davranış: RK4 açısal hızı analitik tutar.
- Ölçülen sonuç: wz=2.73972603 rad/s
- Beklenen / ölçülen: 2.73972603 / 2.73972603
- Mutlak / bağıl hata: 2.66453526E-15 / 9.7255537E-16
- Tolerans: 1E-10. RK4 sabit açısal ivmede yuvarlama düzeyindedir.
- Geçerlilik aralığı: dt=0.02 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: tau=0.4; Izz=0.146; dt=0.02

## E03-LIVE-Z — Serbest düşüş, canlı hava bitkisi

- Bitki: LIVE Runtime sequence reconstruction (family force + IntegrateMarine + clamp)
- Aile: Quad UAV
- Analitik referans: m vz' = -m g - c vz; vakum limiti z = z0 - 0.5 g t^2
- Varsayımlar: İtki yok. Canlı AerialFlightPhysics g ve c_z=max(4, 6*profil) uygular. c_z ölçüm değildir.
- Birimler: m, m/s
- Beklenen davranış: Araç düşer; sürükleme vakum analitiğinden daha yavaş düşüş üretir.
- Ölçülen sonuç: z=6.59071696 m; vz=-5.61523666 m/s; z_drag_ref=6.63275855; z_vacuum=5.096675
- Beklenen / ölçülen: 6.63275855 / 6.59071696
- Mutlak / bağıl hata: 0.0420415848 / 0.00633847659
- Tolerans: 0.08. RK2/Euler + doğrusal sürükleme için 8 cm, 1 s düşüşte yöntem payıdır. Vakum referansı ayrıca raporlanır.
- Geçerlilik aralığı: T=1 s, z0=10 m, dt=0.01 s, z>0.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: z0=10; T=1; dt=0.01; thrust=0; cz=4

## E03-LIVE-UUV — Serbest düşüş, canlı Derun

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Derun UUV
- Analitik referans: m vz' = (rho V - m) g - c1 vz - c2 vz|vz|; z(T) bağımsız RK4 ile.
- Varsayımlar: Profil V, rho ve sürükleme varsayımdır, ölçüm değildir. Canlı IntegrateMarine bu kuvveti uygulamaz.
- Birimler: m
- Beklenen davranış: İtkisiz Derun net yüzdürme ve heave sürüklemesiyle yükselmelidir.
- Ölçülen sonuç: z=-2 m; vz=0 m/s; z_ref=-1.60194546 m; Fnet=1.55827669 N
- Beklenen / ölçülen: -1.60194546 / -2
- Mutlak / bağıl hata: 0.398054541 / 0.248481956
- Tolerans: 0.02. 1 s yükselişte 2 cm, bağımsız RK4 ve canlı yöntem farkı için paydır. Canlı konum referanstan saparsa hidrostatik yoktur.
- Geçerlilik aralığı: T=5 s, z0=-2 m, itki 0, tam batık varsayımı.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: Derun live IntegrateMarine, F=0, T=5 s
- FindingIds: NEPTUNE-002

## E03-LIB-Z — Serbest düşüş, kütüphane RK4 + GravityDynamicsModel

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Quad UAV
- Analitik referans: z = z0 - 0.5 g t^2
- Varsayımlar: Yalnız yerçekimi; sürükleme yok.
- Birimler: m
- Beklenen davranış: RK4 serbest düşüşü analitik tutar.
- Ölçülen sonuç: z=5.096675 m
- Beklenen / ölçülen: 5.096675 / 5.096675
- Mutlak / bağıl hata: 2.66453526E-15 / 5.22798738E-16
- Tolerans: 1E-10. RK4 sabit ivmede yuvarlama düzeyindedir.
- Geçerlilik aralığı: dt=0.01 s, T=1 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: z0=10; dt=0.01; GravityDynamicsModel

## E04-LIVE — Karışık sürüklemede uç hız, canlı Derun

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Derun UUV
- Analitik referans: c1 v + c2 v^2 = F
- Varsayımlar: Sabit gövde kuvveti; profil sidecar sürüklemesi. Katsayılar ölçüm değildir.
- Birimler: m/s
- Beklenen davranış: Uzun sürede hız uç hıza oturur. Profil tavanı 1.2 m/s uygulanırsa denge kesilir.
- Ölçülen sonuç: vx=0.802171606 m/s; v_term=0.802171606 m/s; profile cap=1.2
- Beklenen / ölçülen: 0.802171606 / 0.802171606
- Mutlak / bağıl hata: 4.99600361E-15 / 6.22809829E-15
- Tolerans: 0.02. 30 s sonra karışık sürükleme dengesi 2 cm/s içinde olmalıdır. Tavan keserse hata büyür.
- Geçerlilik aralığı: F=18 N, Derun canlı sürükleme, dt=0.02 s, 30 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: F=18; c1=8; c2=18; sidecar=True
- FindingIds: NEPTUNE-019

## E04-LIVE-CAP — Uç hız ve profil hız tavanı

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Derun UUV
- Analitik referans: Dinamik denge v_term; tavan ayrı bir doyumdur.
- Varsayımlar: F=40 N seçildi ki sürükleme dengesi 1.2 m/s tavanının üstüne çıksın. Tavan ölçülmüş zarf değildir.
- Birimler: m/s
- Beklenen davranış: Tavan, uç hız tavanın üstündeyse dengeyi keser.
- Ölçülen sonuç: vx_capped=1.2; v_term=1.28496222; cap=1.2
- Beklenen / ölçülen: 1.28496222 / 1.2
- Mutlak / bağıl hata: 0.0849622185 / 0.066120402
- Tolerans: 0.02. Tavan etkinse ölçülen hız v_term olamaz.
- Geçerlilik aralığı: F=40 N, profil tavanı açık.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: F=40; maxSpeed=1.2
- FindingIds: NEPTUNE-017

## E05-LIVE — Doğrusal sönüm, canlı IntegrateMarine

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Derun UUV
- Analitik referans: v = v0 exp(-c t / m)
- Varsayımlar: Kuvvet 0; yalnız doğrusal sürükleme. RK2 orta nokta.
- Birimler: m/s
- Beklenen davranış: Hız üstel söner.
- Ölçülen sonuç: vx=0.305698123 m/s
- Beklenen / ölçülen: 0.305689565 / 0.305698123
- Mutlak / bağıl hata: 8.55767054E-06 / 2.7994644E-05
- Tolerans: 0.0005. RK2 doğrusal sönümde dt=0.02 için bağıl hata 5e-4 mertebesinin altında beklenir; Phase 1 2.8e-5 bildirdi.
- Geçerlilik aralığı: v0=1 m/s, T=2 s, c=8 N·s/m.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: m=13.5; c=8; v0=1; T=2; dt=0.02

## E05-LIB — Doğrusal sönüm, kütüphane RK4

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Derun UUV
- Analitik referans: v = v0 exp(-c t / m)
- Varsayımlar: LinearDampingDynamicsModel; gövde hızı.
- Birimler: m/s
- Beklenen davranış: RK4 üstel sönümü sıkı tutar.
- Ölçülen sonuç: vx=0.305689565
- Beklenen / ölçülen: 0.305689565 / 0.305689565
- Mutlak / bağıl hata: 6.01616534E-11 / 1.96806369E-10
- Tolerans: 1E-06. RK4 dt=0.02 üstel sönümde 1e-6 m/s yeterlidir.
- Geçerlilik aralığı: T=2 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: c=8; dt=0.02

## E06-LIVE — Karesel sürükleme + sabit kuvvet

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: generic
- Analitik referans: v(t) = v_t tanh(c2 v_t t / m), v_t = sqrt(F/c2)
- Varsayımlar: Doğrusal sürükleme 0; v0=0.
- Birimler: m/s
- Beklenen davranış: Hız karesel uç hıza yaklaşır.
- Ölçülen sonuç: vx=0.999999999; v_ref=0.999999999; v_t=1
- Beklenen / ölçülen: 0.999999999 / 0.999999999
- Mutlak / bağıl hata: 1.02721165E-11 / 1.02721165E-11
- Tolerans: 0.002. RK2 karesel sürüklemede 8 s sonra 2 mm/s mertebesi beklenir.
- Geçerlilik aralığı: F=18 N, c2=18, T=8 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: m=13.5; c2=18; F=18; T=8; dt=0.02

## E07-LIVE — Yüzdürme dengesi, canlı Derun

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Derun UUV
- Analitik referans: F_net = (rho V - m) g; z(T) sürüklemeli bağımsız RK4.
- Varsayımlar: Profil hacmi ve yoğunluğu varsayımdır. Canlı IntegrateMarine bu kuvveti uygulamaz.
- Birimler: m
- Beklenen davranış: Net kuvvet ile araç 2 s içinde yükselmelidir.
- Ölçülen sonuç: z=-1.5 m; vz=0 m/s; z_ref=-1.37883158 m; F_net_ref=1.55827669 N; V=0.0137 m^3 (JSON, ölçüm değil)
- Beklenen / ölçülen: -1.37883158 / -1.5
- Mutlak / bağıl hata: 0.121168419 / 0.087877606
- Tolerans: 0.03. 2 s yükselişte 3 cm yöntem payıdır. Beklenen değer bağımsız hidrostatik+sürükleme yörüngesidir.
- Geçerlilik aralığı: z=-1.5 m, itki 0, 2 s.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: m=13.5; V=0.0137; rho=997; sidecarBuoy=True
- FindingIds: NEPTUNE-002

## E07-LIB — Yüzdürme net kuvveti, kütüphane MarineHydrodynamicsModel

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Derun UUV
- Analitik referans: F_z = -m g + rho V g
- Varsayımlar: Tam batmış; sakin su. Hacim profil JSON'dan, ölçüm değil.
- Birimler: N
- Beklenen davranış: Kütüphane net dikey kuvveti analitik hidrostatikle aynıdır.
- Ölçülen sonuç: Fz=1.55827669 N
- Beklenen / ölçülen: 1.55827669 / 1.55827669
- Mutlak / bağıl hata: 8.8817842E-16 / 5.69974786E-16
- Tolerans: 1E-06. Cebirsel hidrostatik 1e-6 N içinde kalmalıdır.
- Geçerlilik aralığı: Tam batık, dalga yok.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: V=0.0137; rho=997

## E08-LIVE — Hidrostatik doğrultma, canlı Derun

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Derun UUV
- Analitik referans: tau = -rho V g GM sin(phi); ölçülen moment I * delta(omega) / dt.
- Varsayımlar: GM = CoB_z - CoM_z profil geometrisidir, ölçülmüş GM değildir.
- Birimler: N·m
- Beklenen davranış: 12 deg roll ilk adımda doğrultma momenti üretmelidir.
- Ölçülen sonuç: tau_inferred=0 N·m; tau_ref=-1.3924683 N·m; roll=12 deg; GM_profile=0.05 m
- Beklenen / ölçülen: -1.3924683 / 0
- Mutlak / bağıl hata: 1.3924683 / 1
- Tolerans: 0.05. İlk adım sonlu farkı 0.05 N·m içinde referansa oturmalıdır. Sıfır moment, doğrultmanın yokluğudur.
- Geçerlilik aralığı: roll0=12 deg, itki/moment 0, dt=0.02.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: roll0=12 deg; dt=0.02
- FindingIds: NEPTUNE-002

## E08-LIB — Hidrostatik doğrultma momenti, kütüphane

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Derun UUV
- Analitik referans: tau_body = (r_CoB - r_CoM) x (R^T F_b)
- Varsayımlar: Küçük açı yaklaşımı ile karşılaştırılır; model tam çapraz çarpım kullanır.
- Birimler: N·m
- Beklenen davranış: Roll momenti doğrultucu işaret taşır.
- Ölçülen sonuç: tau_x=-1.3924683 N·m; small-angle ref=-1.3924683
- Beklenen / ölçülen: -1.3924683 / -1.3924683
- Mutlak / bağıl hata: 4.4408921E-16 / 3.18922313E-16
- Tolerans: 0.15. 12 deg'de sin yaklaşımı ile tam çapraz çarpım 0.15 N·m içinde kalmalıdır.
- Geçerlilik aralığı: Tam batık, yaw=pitch=0.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: GM_profile=0.05; heel=12 deg

## E09-LIVE — Bağıl akıntı, canlı Runtime kuvveti

- Bitki: LIVE Runtime sequence reconstruction (family force + IntegrateMarine + clamp)
- Aile: Mavera USV
- Analitik referans: v = U iken F_drag(v - U) = 0
- Varsayımlar: Canlı yol F += D_linear * U ekler; IntegrateMarine ayrıca -D_linear v uygular. Karesel bağıl terim yoktur.
- Birimler: m/s^2
- Beklenen davranış: Araç akıntıyla birlikte giderken ivme ~0 olmalıdır.
- Ölçülen sonuç: applied current force Fx=2.48 N; ax=-0.113340576 m/s^2; vx=0.397733188
- Beklenen / ölçülen: 0 / -0.113340576
- Mutlak / bağıl hata: 0.113340576 / n/a
- Tolerans: 0.001. Bağıl yasa 1e-3 m/s^2 içinde sıfır ivme ister. Canlı model karesel terimi kaçırır; v=U doğrusal durumda tesadüfen yakın olabilir.
- Geçerlilik aralığı: U=0.4 m/s doğu, yaw=0.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: U=0.4; DlinX=6.2; DquadX=11.8
- FindingIds: NEPTUNE-007

## E09-LIVE-QUAD — Duran araçta karesel bağıl akıntı

- Bitki: LIVE Runtime sequence reconstruction (family force + IntegrateMarine + clamp)
- Aile: Mavera USV
- Analitik referans: F = c1 U + c2 U |U|
- Varsayımlar: Canlı ek kuvvet yalnız c1 U kullanır.
- Birimler: N
- Beklenen davranış: Duran araçta bağıl sürükleme karesel terimi de içermelidir.
- Ölçülen sonuç: F_live=2.48 N; F_relative=4.368 N
- Beklenen / ölçülen: 4.368 / 2.48
- Mutlak / bağıl hata: 1.888 / 0.432234432
- Tolerans: 0.05. Karesel terim Mavera için c2 U^2 = 11.8*0.16 ≈ 1.89 N'dur; 0.05 N tolerans bunu gizlemez.
- Geçerlilik aralığı: v=0, U=0.4 m/s.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: U=0.4
- FindingIds: NEPTUNE-007

## E09-LIB — Bağıl akıntı, kütüphane MarineHydrodynamicsModel

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Derun UUV
- Analitik referans: v = U iken yatay sürükleme 0; dikey kuvvet hidrostatik kalır.
- Varsayımlar: Derun z=-1.5 m'de tam batıktır. Mavera z=0 yarı batık olduğu için bu deneye alınmadı.
- Birimler: N
- Beklenen davranış: Kütüphane bağıl hız kullanır; Fx ~ 0.
- Ölçülen sonuç: Fx=0 N; Fz=1.55827669 N; Fz_hydro=1.55827669
- Beklenen / ölçülen: 0 / 0
- Mutlak / bağıl hata: 0 / n/a
- Tolerans: 1E-06. Bağıl hız sıfırken yatay kuvvet yuvarlama düzeyinde kalmalıdır.
- Geçerlilik aralığı: U=0.4 m/s, z=-1.5 m.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: U=0.4

## E10-LIVE — Enerji korunumu, canlı IntegrateAdvanced

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: generic rigid body
- Analitik referans: Torksuz rijit cisimde dönme kinetik enerjisi korunur.
- Varsayımlar: Jiroskopik terim açık; sönüm yok. Yarı-örtük Euler enerjiyi korumaz.
- Birimler: J
- Beklenen davranış: 20 s sonra bağıl enerji değişimi sayısal yöntem mertebesinde kalmalıdır; büyük sapma kusurdur.
- Ölçülen sonuç: KE0=0.625988798 J; KE1=0.630912176 J; rel=0.00786496254
- Beklenen / ölçülen: 0.625988798 / 0.630912176
- Mutlak / bağıl hata: 0.00492337844 / 0.00786496254
- Tolerans: 0.0001. Korunum için 1e-4 bağıl sapma üst sınırıdır. Phase 1 ~7.9e-3 bildirdi.
- Geçerlilik aralığı: dt=0.02, 20 s, omega=(30,-10,40) deg/s.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: I=(1.2,1.5,1.8); m=10
- FindingIds: NEPTUNE-001

## E10-LIB — Enerji korunumu, kütüphane RK4

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Derun UUV
- Analitik referans: Torksuz dönme enerjisi korunur.
- Varsayımlar: RK4 + quaternion normalize.
- Birimler: J
- Beklenen davranış: RK4 enerjiyi canlı Euler'den daha iyi korur; yine de tam simplektik değildir.
- Ölçülen sonuç: KE0=0.0656298231; KE1=0.0656298231; rel=2.11455511E-15
- Beklenen / ölçülen: 0.0656298231 / 0.0656298231
- Mutlak / bağıl hata: 1.38777878E-16 / 2.11455511E-15
- Tolerans: 0.005. 20 s RK4 için 5e-3 bağıl sapma kabul; daha sıkı sınır yöntem hatasını gizlemeden raporlanır.
- Geçerlilik aralığı: dt=0.01 s, 20 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: RK4 dt=0.01

## E11-LIVE — Momentum korunumu, canlı IntegrateAdvanced

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: generic
- Analitik referans: Dış kuvvet yokken p = m v sabittir.
- Varsayımlar: Tek cisim; çarpışma yok.
- Birimler: m/s
- Beklenen davranış: Hız değişmez.
- Ölçülen sonuç: |dv|=0
- Beklenen / ölçülen: 0 / 0
- Mutlak / bağıl hata: 0 / n/a
- Tolerans: 1E-12. Kuvvetsiz adım hızı bit düzeyine yakın korur.
- Geçerlilik aralığı: 2 s, dt=0.02.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: v0=(0.7,-0.2,0.1)

## E11-LIB — Momentum korunumu, kütüphane RK4

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Derun UUV
- Analitik referans: Dış kuvvet yokken hız sabittir.
- Varsayımlar: ExternalWrenchOnly.
- Birimler: m/s
- Beklenen davranış: RK4 hızı korur.
- Ölçülen sonuç: |dv|=0
- Beklenen / ölçülen: 0 / 0
- Mutlak / bağıl hata: 0 / n/a
- Tolerans: 1E-12. Kuvvetsiz RK4 yuvarlama düzeyindedir.
- Geçerlilik aralığı: 2 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: RK4

## E12-LIVE — Quaternion normalizasyonu, canlı Orientation

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: generic
- Analitik referans: |q| = 1
- Varsayımlar: Her Combine sonrası Orientation kurucusu normalize eder.
- Birimler: 1
- Beklenen davranış: Norm 1 kalır.
- Ölçülen sonuç: max | |q|-1 | = 2.22044605E-16
- Beklenen / ölçülen: 0 / 2.22044605E-16
- Mutlak / bağıl hata: 2.22044605E-16 / n/a
- Tolerans: 1E-12. IEEE-754 normalize sonrası 1e-12 yeterlidir.
- Geçerlilik aralığı: 10 s, dt=0.02.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: seed=20261230; omegaDeg=(15.2455467,16.5839843,21.3098039); 500 steps

## E12-LIB — Quaternion normalizasyonu, kütüphane RK4

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Derun UUV
- Analitik referans: |q| = 1
- Varsayımlar: RK4 her adımda normalize eder.
- Birimler: 1
- Beklenen davranış: Norm 1 kalır.
- Ölçülen sonuç: max | |q|-1 | = 2.22044605E-16
- Beklenen / ölçülen: 0 / 2.22044605E-16
- Mutlak / bağıl hata: 2.22044605E-16 / n/a
- Tolerans: 1E-12. Aynı sayısal gerekçe.
- Geçerlilik aralığı: 10 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: RK4 500 steps

## E13-CORE — Çerçeve dönüşümü gidiş-dönüş

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Orientation
- Analitik referans: R^T R v = v
- Varsayımlar: Sağ-el quaternion. RightWorld adı +Y'yi gövde +Y olarak döndürür; etiket tartışması ayrıdır.
- Birimler: m/s
- Beklenen davranış: Gidiş-dönüş kimliktir.
- Ölçülen sonuç: max|err|=5.43895982E-16 over 16 seeded samples; last RightWorld=Vec3 { X = -0.831433745167939, Y = -0.5074473677155098, Z = 0.22630752615548347, Length = 1 }
- Beklenen / ölçülen: 0 / 5.43895982E-16
- Mutlak / bağıl hata: 5.43895982E-16 / n/a
- Tolerans: 1E-12. Birim quaternion dönüşümü 1e-12 içinde kimliktir.
- Geçerlilik aralığı: seed=20261230; 16 random orientations.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: seed=20261230; Orientation.BodyToWorld/WorldToBody
- FindingIds: NEPTUNE-004

## E13-YAW — Yaw +90 deg ileri eksen

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Orientation
- Analitik referans: Yaw +90 deg: +X -> +Y
- Varsayımlar: Sağ-el, Z yukarı.
- Birimler: 1
- Beklenen davranış: İleri eksen +Y olur.
- Ölçülen sonuç: ForwardWorld=Vec3 { X = 2.220446049250313E-16, Y = 1, Z = 0, Length = 1 }
- Beklenen / ölçülen: 1 / 1
- Mutlak / bağıl hata: 0 / 0
- Tolerans: 1E-12. Analitik dönüş 1e-12.
- Geçerlilik aralığı: roll=pitch=0.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: yaw=90

## E14-LIVE — Sayısal integrasyon yakınsaması, canlı konum

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Derun UUV
- Analitik referans: Yarı-örtük Euler konum hatası O(dt)
- Varsayımlar: Sürükleme 0. Dört dt: 0.04, 0.02, 0.01, 0.005.
- Birimler: 1
- Beklenen davranış: Gözlenen mertebe ~1 olmalıdır.
- Ölçülen sonuç: observed order (last halving)=1
- Beklenen / ölçülen: 1 / 1
- Mutlak / bağıl hata: 1.68198788E-13 / 1.68198788E-13
- Tolerans: 0.15. Birinci mertebe yöntem için 0.85-1.15 beklenir; 0.15 mutlak mertebe payı.
- Geçerlilik aralığı: T=1 s, F=18 N.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: dt=0.04/0.02/0.01/0.005

## E14-LIB — Sayısal integrasyon yakınsaması, kütüphane RK4

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Derun UUV
- Analitik referans: Doğrusal sönümde RK4 gözlenen mertebesi 4 olmalıdır. v = v0 exp(-c t / m).
- Varsayımlar: Polinom olmayan üstel sönüm. Dört dt: 0.04, 0.02, 0.01, 0.005. Yuvarlama tabanındaki mertebe tanımsızdır.
- Birimler: 1
- Beklenen davranış: Son yarılamada gözlenen mertebe ~4 olur.
- Ölçülen sonuç: last observed order=4.0071528; finest abs error=2.32869279E-13
- Beklenen / ölçülen: 4 / 4.0071528
- Mutlak / bağıl hata: 0.00715279796 / 0.00178819949
- Tolerans: 0.4. RK4 için 3.6-4.4 beklenir; 0.4 mutlak mertebe payıdır.
- Geçerlilik aralığı: T=2 s, c=8, v0=1.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: RK4 linear drag four dts

## E15-LIVE-ARAZI — Zaman adımı duyarlılığı, ARAZI dt=0.10

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: ARAZI UGV
- Analitik referans: İstenen dt kadar fizik zamanı ilerlemelidir.
- Varsayımlar: ARAZI canlı sürüklemesi kapalıdır; subSteps=1. IntegrateAdvanced dt>0.05 ise 0.05'e kırpar.
- Birimler: m/s
- Beklenen davranış: dt=0.10 tek adım, 10 x 0.01 s ile aynı hızı vermelidir.
- Ölçülen sonuç: vx_dt0.10=0.313157895; vx_sliced=0.326315789; liveDragX=0
- Beklenen / ölçülen: 0.326315789 / 0.313157895
- Mutlak / bağıl hata: 0.0131578947 / 0.0403225806
- Tolerans: 1E-06. Kırpma yoksa hızlar 1e-6 içinde çakışır. Sapma NEPTUNE-003'tür.
- Geçerlilik aralığı: dt=0.10 vs 10*0.01, F=10 N, v0=0.3.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: ARAZI enableHydrodynamicDrag=false
- FindingIds: NEPTUNE-003

## E15-LIVE-DERUN — Zaman adımı duyarlılığı, Derun dt=0.10

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Derun UUV
- Analitik referans: Sert sürüklemede alt adım açılır; toplam süre korunmalıdır.
- Varsayımlar: Derun canlı sürüklemesi alt adımı açar.
- Birimler: m/s
- Beklenen davranış: dt=0.10 ile dilimli ilerleme yakın olmalıdır; kırpma beklenmez.
- Ölçülen sonuç: vx_dt0.10=0.341274308; vx_sliced=0.341274382
- Beklenen / ölçülen: 0.341274382 / 0.341274308
- Mutlak / bağıl hata: 7.32443252E-08 / 2.14620051E-07
- Tolerans: 0.005. Alt adım farkı 5 mm/s içinde kalabilir; 0.05 s kırpması çok daha büyük sapma üretir.
- Geçerlilik aralığı: dt=0.10.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: Derun live drag on

## E15-MASS-FLOOR — Kütle tabanı 1 kg

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: generic
- Analitik referans: a = F / m
- Varsayımlar: IntegrateAdvanced invMass = 1/max(mass, 1).
- Birimler: m/s
- Beklenen davranış: 0.5 kg, 1 N, 0.02 s -> 0.040 m/s. Taban 1 kg ise 0.020 m/s.
- Ölçülen sonuç: vx=0.02; expected=0.04
- Beklenen / ölçülen: 0.04 / 0.02
- Mutlak / bağıl hata: 0.02 / 0.5
- Tolerans: 1E-12. Kütle tabanı yoksa hız tam 0.04 olur.
- Geçerlilik aralığı: Mevcut profiller 2.4 kg üzerindedir; kusur yine de durur.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: m=0.5 kg; F=1 N; dt=0.02
- FindingIds: NEPTUNE-016

## E16-LIVE-HOVER-F — Rüzgârsız hover net kuvvet

- Bitki: LIVE family physics (GroundTirePhysics|AerialFlightPhysics|SailboatDynamicsModel)
- Aile: Quad UAV
- Analitik referans: T = m g iken net kuvvet 0
- Varsayımlar: Hız 0; rüzgâr girdisi AerialFlightPhysics imzasında yoktur.
- Birimler: N
- Beklenen davranış: Hover itkisi ağırlığı karşılar.
- Ölçülen sonuç: Fz=0 N; T=31.38128 N
- Beklenen / ölçülen: 0 / 0
- Mutlak / bağıl hata: 0 / n/a
- Tolerans: 1E-09. Cebirsel hover 1e-9 N.
- Geçerlilik aralığı: Duruş, seviye.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: m=3.2

## E16-LIVE-GROUNDSPD — Canlı hava sürüklemesi rüzgâra göre

- Bitki: LIVE family physics (GroundTirePhysics|AerialFlightPhysics|SailboatDynamicsModel)
- Aile: Quad UAV
- Analitik referans: Sürükleme v - v_wind ile hesaplanır.
- Varsayımlar: Ağaç kaynağı AerialFlightPhysics.ApplyGravityAndAerodynamicDrag imzasında rüzgâr argümanı yoktur. Bu, kaynak incelemesidir; sonuç sabit yazılmaz.
- Birimler: N
- Beklenen davranış: Rüzgâr bağıl hızı canlı hava yasasında ölçülebilir olmalıdır.
- Ölçülen sonuç: wind-relative drag unmeasured; AerialFlightPhysics signature has no wind argument
- Beklenen / ölçülen: unmeasured / unmeasured
- Mutlak / bağıl hata: unmeasured / unmeasured
- Tolerans: 0. Özellik yoksa değer uydurulmaz.
- Geçerlilik aralığı: Quad canlı hava yardımcısı.
- Sonuç: Absent
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: source inspection of AerialFlightPhysics.cs
- FindingIds: NEPTUNE-015

## E16-LIB-VTOL — VTOL sürükleme yön bağımsızlığı, kütüphane

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Demirag VTOL
- Analitik referans: Aynı hava hızında |F| yönelimden bağımsızdır.
- Varsayımlar: Hover itkisi; rüzgâr 0; 8 m/s doğu ve kuzey.
- Birimler: N
- Beklenen davranış: Main kütüphane sürüklemeyi dünya hızına uygularsa |F| değişir. P04 gövde hızına alır.
- Ölçülen sonuç: |F|_east=10.0151858; |F|_north=14.9690934; dF=4.95390758
- Beklenen / ölçülen: 0 / 4.95390758
- Mutlak / bağıl hata: 4.95390758 / n/a
- Tolerans: 1E-06. İzotrop olmayan gövde için bile aynı gövde-ileri uçuşta |F| aynı kalmalıdır.
- Geçerlilik aralığı: 8 m/s, hover.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: VtolAerialDynamicsModel; not on live Runtime path
- FindingIds: NEPTUNE-012

## E17-ZERO — Sıfır rüzgârda yelken itkisi

- Bitki: LIVE family physics (GroundTirePhysics|AerialFlightPhysics|SailboatDynamicsModel)
- Aile: Yelkin sailboat
- Analitik referans: Gerçek rüzgâr 0 ise tahrik 0
- Varsayımlar: Yardımcı motor yok.
- Birimler: N
- Beklenen davranış: Sıfır rüzgârda kuvvet sıfırdır.
- Ölçülen sonuç: |F|=0
- Beklenen / ölçülen: 0 / 0
- Mutlak / bağıl hata: 0 / n/a
- Tolerans: 1E-12. Model sözleşmesi kesin sıfırdır.
- Geçerlilik aralığı: Duruş.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: true wind 0

## E17-APP — Görünür rüzgâr hızı

- Bitki: LIVE family physics (GroundTirePhysics|AerialFlightPhysics|SailboatDynamicsModel)
- Aile: Yelkin sailboat
- Analitik referans: v_app = v_wind - v_boat
- Varsayımlar: Yelken modeli görünür rüzgârı bu farkla kurar.
- Birimler: m/s
- Beklenen davranış: Hesaplanan görünür hız analitik farka eşittir.
- Ölçülen sonuç: app=6.18465844; ref=6.18465844
- Beklenen / ölçülen: 6.18465844 / 6.18465844
- Mutlak / bağıl hata: 0 / 0
- Tolerans: 1E-12. Vektör farkı 1e-12.
- Geçerlilik aralığı: Rüzgâr (0,-6), tekne (1.5,0).
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: SailboatDynamicsModel.ComputeWrench

## E17-UNITS — Yelken yaw sönümü birimi

- Bitki: LIVE Runtime sequence reconstruction (family force + IntegrateMarine + clamp)
- Aile: Yelkin sailboat
- Analitik referans: Sönüm -10 * omega_z (rad/s)
- Varsayımlar: Source-derived: ApplySailEnvironment constructs RigidBody6DofState with VehicleState.AngularVelocity (deg/s) and does not call FromVehicleState. ApplySailEnvironment örnek metodu olduğu için tam Runtime örneği kurulmadı; durum kurulumu ağaç kaynağından türetildi.
- Birimler: N·m
- Beklenen davranış: 20 deg/s doğru çevrilirse sönüm FromVehicleState momenti ile aynıdır.
- Ölçülen sonuç: Tz_runtime_source=-216.11792; Tz_rad=-19.6085785; Source-derived: ApplySailEnvironment constructs RigidBody6DofState with VehicleState.AngularVelocity (deg/s) and does not call FromVehicleState.
- Beklenen / ölçülen: -19.6085785 / -216.11792
- Mutlak / bağıl hata: 196.509341 / 10.0216006
- Tolerans: 0.2. Kaynak FromVehicleState kullanıyorsa momentler 0.2 N·m içinde çakışır ve test geçer.
- Geçerlilik aralığı: wz=20 deg/s.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: source-derived ApplySailEnvironment state construction
- FindingIds: NA-001,HN-005

## E17-HEEL — Yelken yatmasının düzlem kelepçesi

- Bitki: LIVE Runtime sequence reconstruction (family force + IntegrateMarine + clamp)
- Aile: Yelkin sailboat
- Analitik referans: Denge yatması durumda kalmalıdır.
- Varsayımlar: Runtime ApplyEnvironmentAwareSyntheticPhysicsPostStep yansıma ile çağrıldı. Model EquilibriumHeelAngleDeg hesaplar.
- Birimler: deg
- Beklenen davranış: 8 deg roll, yüzey post-step sonrası korunmalıdır.
- Ölçülen sonuç: roll_before=8; roll_after=0; model heel=-13.346133
- Beklenen / ölçülen: 8 / 0
- Mutlak / bağıl hata: 8 / 1
- Tolerans: 0.01. Üretim kelepçeyi kaldırırsa roll 8 deg kalır ve test geçer.
- Geçerlilik aralığı: Yüzey aracı Runtime post-step.
- Sonuç: Fail
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: reflection: Program.ApplyEnvironmentAwareSyntheticPhysicsPostStep
- FindingIds: NEPTUNE-005,NEPTUNE-014

## E18-LIVE — Zemin eğimi, canlı ARAZI

- Bitki: LIVE Runtime sequence reconstruction (family force + IntegrateMarine + clamp)
- Aile: ARAZI UGV
- Analitik referans: Eğimde F_parallel = m g sin(theta); tan(theta)<mu ise duruş.
- Varsayımlar: Runtime kaynaklarında GroundVehicleDynamicsModel, TerrainHeightField ve slopeRad yoktur. Eğim girdisi canlı yolda ölçülemez.
- Birimler: m
- Beklenen davranış: 10 deg eğimde araç kaymalı veya sürtünmeyle durmalıdır.
- Ölçülen sonuç: live slope response unmeasured; Runtime ground path has no slope input
- Beklenen / ölçülen: unmeasured / unmeasured
- Mutlak / bağıl hata: unmeasured / unmeasured
- Tolerans: 0. Özellik yoksa beklenen ve ölçülen değer yazılmaz.
- Geçerlilik aralığı: Canlı ARAZI.
- Sonuç: Absent
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: source inspection of Hydronom.Runtime
- FindingIds: NEPTUNE-013,NEPTUNE-005

## E18-LIB — Zemin eğimi, kütüphane GroundVehicleDynamicsModel

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: ARAZI UGV
- Analitik referans: tan(theta)<mu ise statik tutuş kaymayı keser; aksi halde m g sin(theta) hızlandırır.
- Varsayımlar: mu=0.55 ve yay teması varsayılandır, ölçüm değildir. 2 s RK4, itki 0.
- Birimler: m/s
- Beklenen davranış: 10 deg ve mu=0.55 için tan(theta)<mu; araç duruşa yakın kalmalıdır.
- Ölçülen sonuç: speed=9.29947247E-14 m/s; x=0.00183030845; m g sin=64.7104623 N; hold=True
- Beklenen / ölçülen: 0 / 9.29947247E-14
- Mutlak / bağıl hata: 9.29947247E-14 / n/a
- Tolerans: 0.15. Yay teması oturması 0.15 m/s artık hıza izin verir. Canlı bitkide bu model yoktur.
- Geçerlilik aralığı: 10 deg, mu=0.55, 2 s, dt=0.01.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: slope=10 deg; mu=0.55; T=2 s

## E19-LIVE — Lastik yanal kayma, uygulama tutarlılığı

- Bitki: LIVE family physics (GroundTirePhysics|AerialFlightPhysics|SailboatDynamicsModel)
- Aile: ARAZI UGV
- Analitik referans: Uygulama tutarlılığı: F_y = -clamp(v_y * 55, 120 N)
- Varsayımlar: Bu satır GroundTirePhysics formülünü yeniden yazar; fiziksel kabul değildir. 55 N/(m/s) ölçüm değildir.
- Birimler: N
- Beklenen davranış: Yardımcı fonksiyon kendi belgelenmiş yasasını uygular.
- Ölçülen sonuç: Fy=-44; formula=-44
- Beklenen / ölçülen: -44 / -44
- Mutlak / bağıl hata: 0 / 0
- Tolerans: 1E-12. Uygulama tutarlılığı 1e-12 N. Fiziksel lastik kabulü E19-LIB satırındadır.
- Geçerlilik aralığı: vy=0.8 m/s, slip=0.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: implementation consistency: GroundTirePhysics.ApplyLateralGripAndSlip
- FindingIds: NEPTUNE-013

## E19-SAT — Lastik yanal doyum, uygulama tutarlılığı

- Bitki: LIVE family physics (GroundTirePhysics|AerialFlightPhysics|SailboatDynamicsModel)
- Aile: ARAZI UGV
- Analitik referans: Uygulama tutarlılığı: |F_y| <= 120 N
- Varsayımlar: Doyum sınırı GroundTirePhysics sabitidir, ölçüm değildir.
- Birimler: N
- Beklenen davranış: Yüksek kaymada yardımcı fonksiyon 120 N tavanını uygular.
- Ölçülen sonuç: Fy=-120
- Beklenen / ölçülen: -120 / -120
- Mutlak / bağıl hata: 0 / 0
- Tolerans: 1E-12. Uygulama tutarlılığı. Fiziksel sürtünme konisi E19-LIB'dedir.
- Geçerlilik aralığı: vy=5 m/s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: implementation consistency: saturation

## E19-LIB — Lastik sürtünme konisi, kütüphane GroundVehicleDynamicsModel

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: ARAZI UGV
- Analitik referans: |F_tangent| <= mu N; yanal kuvvet kaymaya karşı; F·v_slip <= 0.
- Varsayımlar: mu=0.55 ve düz CompactedDirt benzeri zemin varsayımdır. Normal kuvvet net Fz + mg ile kestirilir.
- Birimler: N, W
- Beklenen davranış: Temas varken teğetsel kuvvet koni içinde kalır, kaymaya karşıdır ve enerji yutar.
- Ölçülen sonuç: N=180 N; |Ftan|=99.121613 N; muN=99 N; Fy=-99.0747337 N; Fy*vy=-59.4448402 W
- Beklenen / ölçülen: 99 / 99.121613
- Mutlak / bağıl hata: 0.121613032 / 0.00122841446
- Tolerans: 1. Koni aşımı 1 N içinde tutulur. Ölçülen |Ftan| beklenen mu N tavanının altında olmalıdır; eşitlik beklenmez.
- Geçerlilik aralığı: düz zemin, vy=0.6 m/s, vx=0.4 m/s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: GroundVehicleDynamicsModel flat contact

## E19-SLIPRATIO — Boyuna kayma oranı

- Bitki: LIVE family physics (GroundTirePhysics|AerialFlightPhysics|SailboatDynamicsModel)
- Aile: ARAZI UGV
- Analitik referans: kappa = (omega r - v) / max(|v|, eps)
- Varsayımlar: Kaynak incelemesi: GroundTirePhysics.cs içinde kayma oranı sembolü aranır.
- Birimler: 1
- Beklenen davranış: Kayma oranı canlı yolda ölçülebilir olmalıdır.
- Ölçülen sonuç: slip ratio unmeasured; GroundTirePhysics source has no slip-ratio symbol
- Beklenen / ölçülen: unmeasured / unmeasured
- Mutlak / bağıl hata: unmeasured / unmeasured
- Tolerans: 0. Ölçülmeyen değer sıfır yazılmaz.
- Geçerlilik aralığı: Canlı ARAZI.
- Sonuç: Absent
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: source inspection of GroundTirePhysics.cs
- FindingIds: NEPTUNE-013

## E20-LIVE — Rotor itki dengesi, canlı Quad

- Bitki: LIVE Runtime sequence reconstruction (family force + IntegrateMarine + clamp)
- Aile: Quad UAV
- Analitik referans: T = m g iken az = 0
- Varsayımlar: AerialFlightPhysics + IntegrateMarine. Sürükleme hız 0 iken 0.
- Birimler: m, m/s
- Beklenen davranış: Hover'da irtifa ve dikey hız korunur. Zemin kelepçesi z>=0.
- Ölçülen sonuç: z=2; vz=0; T=31.38128 N
- Beklenen / ölçülen: 2 / 2
- Mutlak / bağıl hata: 0 / 0
- Tolerans: 0.02. 2 s hover'da 2 cm sapma sayısal/kelepçe payıdır.
- Geçerlilik aralığı: z0=2 m, dt=0.02, 2 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: T=mg=31.38128; m=3.2

## E20-LIB — Rotor itki dengesi, kütüphane multirotor

- Bitki: Hydronom.Simulation library (SimulationEngine RK4 / IDynamicsModel)
- Aile: Quad UAV
- Analitik referans: Toplam rotor itkisi m g
- Varsayımlar: Varsayılan Quad-X; MaxThrustPerRotor 18 N.
- Birimler: N
- Beklenen davranış: Dört eşit rotor hover itkisi üretir; net yaw ~0.
- Ölçülen sonuç: Fz=31.38128; Tz=0
- Beklenen / ölçülen: 31.38128 / 31.38128
- Mutlak / bağıl hata: 0 / 0
- Tolerans: 1E-09. Eşit dağıtım cebirseldir.
- Geçerlilik aralığı: Seviye hover.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: ComputeWrenchFromRotorThrusts

## E20-LIVE-VTOL — Rotor itki dengesi, canlı Demirag

- Bitki: LIVE Runtime sequence reconstruction (family force + IntegrateMarine + clamp)
- Aile: Demirag VTOL
- Analitik referans: T = m g
- Varsayımlar: Canlı Demirag VtolAerialDynamicsModel çağırmaz; AerialFlightPhysics kullanır.
- Birimler: m
- Beklenen davranış: Hover irtifası korunur. Geçiş/kanat canlıda yoktur.
- Ölçülen sonuç: z=3; vz=0
- Beklenen / ölçülen: 3 / 3
- Mutlak / bağıl hata: 0 / 0
- Tolerans: 0.03. 1 s hover 3 cm.
- Geçerlilik aralığı: z0=3 m.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: m=8.5; T=83.35652499999999
- FindingIds: NEPTUNE-001,NEPTUNE-009

## E01-hydronom_usv_mavera_2026 — Aile sabit kuvvet hızı

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Mavera USV
- Analitik referans: v = F t / m
- Varsayımlar: Sürükleme sıfır. Kütle profil JSON değeridir, ölçüm değildir.
- Birimler: m/s
- Beklenen davranış: Her profil kendi kütlesiyle analitik hıza oturur.
- Ölçülen sonuç: vx=0.303030303 m/s; m=16.5 kg
- Beklenen / ölçülen: 0.303030303 / 0.303030303
- Mutlak / bağıl hata: 0 / 0
- Tolerans: 1E-09. Sıfır sürüklemede yarı-örtük Euler hızı tamdır.
- Geçerlilik aralığı: dt=0.02 s, T=0.5 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: profile=hydronom_usv_mavera_2026; F=10; T=0.5

## E01-hydronom_surface_mk1 — Aile sabit kuvvet hızı

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Surface MK1
- Analitik referans: v = F t / m
- Varsayımlar: Sürükleme sıfır. Kütle profil JSON değeridir, ölçüm değildir.
- Birimler: m/s
- Beklenen davranış: Her profil kendi kütlesiyle analitik hıza oturur.
- Ölçülen sonuç: vx=0.416666667 m/s; m=12 kg
- Beklenen / ölçülen: 0.416666667 / 0.416666667
- Mutlak / bağıl hata: 5.55111512E-17 / 1.33226763E-16
- Tolerans: 1E-09. Sıfır sürüklemede yarı-örtük Euler hızı tamdır.
- Geçerlilik aralığı: dt=0.02 s, T=0.5 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: profile=hydronom_surface_mk1; F=10; T=0.5

## E01-hydronom_uuv_main_2026 — Aile sabit kuvvet hızı

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Derun UUV
- Analitik referans: v = F t / m
- Varsayımlar: Sürükleme sıfır. Kütle profil JSON değeridir, ölçüm değildir.
- Birimler: m/s
- Beklenen davranış: Her profil kendi kütlesiyle analitik hıza oturur.
- Ölçülen sonuç: vx=0.37037037 m/s; m=13.5 kg
- Beklenen / ölçülen: 0.37037037 / 0.37037037
- Mutlak / bağıl hata: 1.11022302E-16 / 2.99760217E-16
- Tolerans: 1E-09. Sıfır sürüklemede yarı-örtük Euler hızı tamdır.
- Geçerlilik aralığı: dt=0.02 s, T=0.5 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: profile=hydronom_uuv_main_2026; F=10; T=0.5

## E01-hydronom_mini_rov_2026 — Aile sabit kuvvet hızı

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Mini ROV
- Analitik referans: v = F t / m
- Varsayımlar: Sürükleme sıfır. Kütle profil JSON değeridir, ölçüm değildir.
- Birimler: m/s
- Beklenen davranış: Her profil kendi kütlesiyle analitik hıza oturur.
- Ölçülen sonuç: vx=2.08333333 m/s; m=2.4 kg
- Beklenen / ölçülen: 2.08333333 / 2.08333333
- Mutlak / bağıl hata: 8.8817842E-16 / 4.26325641E-16
- Tolerans: 1E-09. Sıfır sürüklemede yarı-örtük Euler hızı tamdır.
- Geçerlilik aralığı: dt=0.02 s, T=0.5 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: profile=hydronom_mini_rov_2026; F=10; T=0.5

## E01-hydronom_ugv_arazi_ref — Aile sabit kuvvet hızı

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: ARAZI UGV
- Analitik referans: v = F t / m
- Varsayımlar: Sürükleme sıfır. Kütle profil JSON değeridir, ölçüm değildir.
- Birimler: m/s
- Beklenen davranış: Her profil kendi kütlesiyle analitik hıza oturur.
- Ölçülen sonuç: vx=0.131578947 m/s; m=38 kg
- Beklenen / ölçülen: 0.131578947 / 0.131578947
- Mutlak / bağıl hata: 2.77555756E-17 / 2.10942375E-16
- Tolerans: 1E-09. Sıfır sürüklemede yarı-örtük Euler hızı tamdır.
- Geçerlilik aralığı: dt=0.02 s, T=0.5 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: profile=hydronom_ugv_arazi_ref; F=10; T=0.5

## E01-hydronom_uav_quad_ref — Aile sabit kuvvet hızı

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Quad UAV
- Analitik referans: v = F t / m
- Varsayımlar: Sürükleme sıfır. Kütle profil JSON değeridir, ölçüm değildir.
- Birimler: m/s
- Beklenen davranış: Her profil kendi kütlesiyle analitik hıza oturur.
- Ölçülen sonuç: vx=1.5625 m/s; m=3.2 kg
- Beklenen / ölçülen: 1.5625 / 1.5625
- Mutlak / bağıl hata: 0 / 0
- Tolerans: 1E-09. Sıfır sürüklemede yarı-örtük Euler hızı tamdır.
- Geçerlilik aralığı: dt=0.02 s, T=0.5 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: profile=hydronom_uav_quad_ref; F=10; T=0.5

## E01-hydronom_vtol_demirag_2026 — Aile sabit kuvvet hızı

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Demirag VTOL
- Analitik referans: v = F t / m
- Varsayımlar: Sürükleme sıfır. Kütle profil JSON değeridir, ölçüm değildir.
- Birimler: m/s
- Beklenen davranış: Her profil kendi kütlesiyle analitik hıza oturur.
- Ölçülen sonuç: vx=0.588235294 m/s; m=8.5 kg
- Beklenen / ölçülen: 0.588235294 / 0.588235294
- Mutlak / bağıl hata: 3.33066907E-16 / 5.66213743E-16
- Tolerans: 1E-09. Sıfır sürüklemede yarı-örtük Euler hızı tamdır.
- Geçerlilik aralığı: dt=0.02 s, T=0.5 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: profile=hydronom_vtol_demirag_2026; F=10; T=0.5

## E01-hydronom_sailboat_yelkin_2026 — Aile sabit kuvvet hızı

- Bitki: LIVE Runtime plant / VehicleState.IntegrateMarine|IntegrateAdvanced
- Aile: Yelkin sailboat
- Analitik referans: v = F t / m
- Varsayımlar: Sürükleme sıfır. Kütle profil JSON değeridir, ölçüm değildir.
- Birimler: m/s
- Beklenen davranış: Her profil kendi kütlesiyle analitik hıza oturur.
- Ölçülen sonuç: vx=0.119047619 m/s; m=42 kg
- Beklenen / ölçülen: 0.119047619 / 0.119047619
- Mutlak / bağıl hata: 4.16333634E-17 / 3.49720253E-16
- Tolerans: 1E-09. Sıfır sürüklemede yarı-örtük Euler hızı tamdır.
- Geçerlilik aralığı: dt=0.02 s, T=0.5 s.
- Sonuç: Pass
- Commit / seed: `53dab558650dbd9c124265b972b7092124d34356` / `20261230`
- Yapılandırma: profile=hydronom_sailboat_yelkin_2026; F=10; T=0.5

