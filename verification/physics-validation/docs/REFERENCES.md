# Matematiksel referanslar

Tüm referanslar SI birimindedir. g = 9.80665 m/s². Bu ifadeler üretim kodundan kopyalanmış integratör çağrıları değildir.

## 1. Sabit kuvvet

Sürükleme yokken `v = v0 + (F/m) t`, `x = x0 + v0 t + (F/(2m)) t²`.

Yarı-örtük Euler hızı bu rejimde tamdır. Konum `0.5 (F/m) dt T` kadar analitiğin önündedir. Bu sapma birinci mertebe yöntem sınırıdır; `dt` kırpması değildir. E01-LIVE-X beklenen değeri Euler kapalı biçimidir.

Geçerlilik: sabit F, sabit m, dt ≤ 0.05 s (canlı `MaxTimeStep`).

## 2. Sabit moment

Tek eksende `ω = ω0 + (τ/I) t`, `θ = θ0 + ω0 t + (τ/(2I)) t²`. Jiroskopik terim tek eksende sıfırdır.

## 3. Serbest düşüş

Vakum: `vz = vz0 - g t`, `z = z0 + vz0 t - (g/2) t²`.

Doğrusal sürüklemeli düşüş, bağımsız `LinearDragPosition` ile `F = -mg` alınarak hesaplanır. Canlı hava bitkisi `cz = max(4.0, 6·profil_z)` kullanır; bu katsayı ölçüm değildir.

## 4. Uç hız

Doğrusal: `v = F / c1`. Karesel: `v = sqrt(F / c2)`. Karışık: `c1 v + c2 v² = F` pozitif kökü.

## 5. Doğrusal sürükleme

`v(t) = F/c + (v0 - F/c) exp(-c t / m)`.

## 6. Karesel sürükleme

`F > 0`, `v0 = 0`: `vt = sqrt(F/c2)`, `v(t) = vt tanh(c2 vt t / m)`.

Sürüklenerek yavaşlama: `v(t) = v0 / (1 + (c2/m) |v0| t)`.

## 7. Yüzdürme dengesi

`Fnet = (ρ V - m) g`. Nötr hacim `V = m / ρ`. Profil V ve ρ ölçüm değildir.

## 8. Hidrostatik doğrultma

Küçük açı: `τ = -ρ V g GM sin(φ)`. Laboratuvar GM olarak profil `CoB_z - CoM_z` kullanır; bu ölçülmüş GM değildir.

## 9. Bağıl akıntı

Sürükleme `v - U` ile hesaplanır. `v = U` iken sürükleme 0'dır. Duran araçta `F = c1 U + c2 U|U|`.

## 10–11. Enerji ve momentum

Dış kuvvet yokken `p = m v` sabittir. Torksuz rijit cisimde dönme kinetik enerjisi sürekli modelde korunur.

## 12–13. Quaternion ve çerçeve

`|q| = 1`. `Rᵀ R v = v`. Yaw +90° ileri ekseni +Y'ye taşır.

## 14–15. Yakınsama ve zaman adımı

Gözlenen mertebe `p = log(e(dt)/e(dt/2)) / log(2)`. En az dört adım: 0.04, 0.02, 0.01, 0.005 s. RK4 mertebesi polinom olmayan doğrusal sönümde ölçülür. Hata `1e-12` altındaysa mertebe `undefined` yazılır.

Canlı `IntegrateAdvanced` `dt > 0.05` ise adımı 0.05 s'ye kırpar. Sürüklemesi kapalı profilde alt adım açılmaz.

Kütle tabanı: `invMass = 1 / max(m, 1)`.

## 16. Rüzgâr

Hava sürüklemesi `v - v_wind` ile hesaplanmalıdır. Canlı `AerialFlightPhysics` rüzgâr argümanı almaz.

## 17. Yelken görünür rüzgâr

`v_app = v_wind - v_boat`. Sıfır gerçek rüzgârda tahrik 0. Yaw sönümü rad/s ister.

## 18. Zemin eğimi

`F∥ = m g sin(θ)`, `N = m g cos(θ)`. `tan(θ) < μ` ise statik tutuş.

## 19. Lastik kayması

Canlı yasa `Fy = -clamp(vy · 55, 120 N)`. Boyuna kayma oranı canlıda yoktur. Katsayılar ölçüm değildir.

## 20. Rotor hover

`T = m g` iken düşey ivme 0.

## Tolerans gerekçesi

- Cebirsel kimlikler: 1e-9 … 1e-12.
- RK4 polinom hareket: 1e-10 m.
- Canlı RK2 doğrusal sönüm: 5e-4 m/s (gözlenen bağıl hata ~2.8e-5).
- Birinci mertebe konum: analitik sapma yöntem hatası olarak Fail kalır; Euler ilerlemesi ayrıca yazılır.
- Kusur testlerinde tolerans, kusuru geçirecek kadar büyütülmez.
