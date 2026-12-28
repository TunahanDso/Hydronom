# Irmak için sistem tanılama rehberi

Önce bir soruyu ayır. Sensörler bize hareketi, ölçülen kuvvet ise o hareketin hangi yük altında oluştuğunu anlatır. Sadece kumanda sinyalini biliyorsan kilogram cinsinden kütle çıkarmak genellikle mümkün olmaz.

## 1 · Sistem tanılama
Sürtünmesiz bir doğrultuda 20 N uyguladığında hız 0,5 saniyede 1 m/s artıyorsa ivme 2 m/s² ve etkin kütle 10 kg olur. Python karşılığı `20 / (1 / .5)`. Suda bu değer eklenmiş kütleyi de içerebilir. Bunu tartı sonucu gibi yorumlama.

## 2 · Parametrik model
İleri hareketi m a = F − d₁ v − d₂ |v|v ile sınırla. v = 2 m/s, d₁ = 2, d₂ = 0,7 için direnç 6,8 N. Python ile `2*2 + .7*abs(2)*2`. Geri giderken v² kullanmak yönü bozar. Dönüşte F yerine moment, m yerine Izz ve hız yerine açısal hız kullan. Aktüatör için gecikmeli komutun birinci dereceden cevabını ayrı tanıla.

## 3 · En küçük kareler
Her aralık için X satırı [F, −v, −|v|v], hedef Δv/Δt. Bilinmeyenler [1/m, d₁/m, d₂/m]. `np.linalg.lstsq(X,y,rcond=None)[0]` hata karelerinin toplamını küçültür. Sonuç [0,1, 0,2, 0,07] ise ikinci katsayıyı ilkine bölerek 2 bulursun. WLS güvenilir aralıklara daha fazla ağırlık verir. Ridge katsayıları küçültür. Huber uç hataların etkisini sınırlar. Hiçbiri eksik kuvvet bilgisini geri getirmez.

## 4 · Özyinelemeli en küçük kareler
Yeni örnekle eski tahmini düzelt. β_yeni = β + K(y − xβ). Tahmin 2, ölçüm 3, kazanç 0,2 ise tek boyutta `2 + .2*(3-2)` sonucu 2,2. `Estimator('rls').update(x,y)` önce eski, sonra güncel tahmini döndürür. Unutma katsayısı 0,98 geçmiş bilgiyi azaltır. Gürültüde katsayılar daha çok oynayabilir.

## 5 · Kalman filtreleme
Parametrelerin yavaş değiştiğini varsay. Ölçüm gürültüsü arttıkça güncellemeye verilen ağırlık küçülür. Tek boyutta P=1, R=4, H=1 için `1/(1+4)` kazancı 0,2 yapar. Burada EKF, logaritmik kütle ve dirençlerden ivmeye giden doğrusal olmayan fonksiyonu her adımda doğrusallaştırır. Pozitif sonuç tek başına doğruluk kanıtı değildir.

## 6 · Model belirsizliği
OLS katsayı kovaryansı yaklaşık σ²(XᵀX)⁻¹. `np.sqrt(np.diag(cov))` standart hataları verir. Örneğin varyans 0,04 ise standart hata 0,2. Bu değer ters kütleye aitse doğrudan kg olarak aktarma. Türev almak sensör gürültüsünü yükseltir ve ardışık hataları ilişkilendirir. Bağımsız hata varsayımını kontrol et.

## 7 · Tanımlanabilirlik
F = K u ve sürtünme ihmal edilirse ivme (K/m)u olur. `2/10 == 4/20` doğru. İki ayrı fiziksel sistem aynı tepkiyi verir. Kuvvet kalibrasyonu olmadan yalnızca K/m oranını savunabilirsin. Tanılama kodu bu nedenle achievedFx ister.

## 8 · Gözlenebilirlik
Durumun sensör geçmişinden çıkarılıp çıkarılamayacağını sor. Konum ve sabit hız için 0,1 s aralıklı iki konum ölçümünün matrisi `[[1,0],[1,.1]]`. `np.linalg.matrix_rank(O)` iki verir. Hızı gözleyebilmen kütleyi de bulabileceğin anlamına gelmez. CLI observability yalnızca parametre regresörünü sınar.

## 9 · Kalıcı uyarım
Aynı hızda kalırsan v ve |v|v orantılıdır. `np.linalg.matrix_rank([[1,1],[2,2]])` bir çıkar. Değişen hız ve kuvvet içeren kayıtlar gerekir. Tam kayıt iyi görünse bile kayan pencerelerde tekil değerler küçülebilir. Tanılamada sütun normlarıyla ölçeklenmiş koşul sayısı 10⁴ üstündeyse kesin fiziksel değer yayımlanmıyor.

## 10 · Çevrimiçi öğrenme
Önce tahmin et, sonra hatayı ölç, en son güncelle. `before, after = model.update(x,y)`. Ölçüm 4, ilk tahmin 3, son tahmin 3,9 olduğunda gerçek ileriye dönük hata 1. Sonraki 0,1 değeri aynı örneğe uyumdur. Bu projede tüm akış kayıttan yürür.

## 11 · Model sapması
CUSUM için `max(0, old + error - reference - margin)` kullanılır. 0,3 hata, 0,1 referans, 0,05 pay ile birikim 0,15 artar. Page–Hinkley değişen ortalamayı izler. Yük artışı ve akıntı değişimi benzer iz bırakabilir. Alarm neden teşhisi değildir.

## 12 · Pekiştirmeli öğrenmeye bağlantı
Tanılama bir sonraki durumu kestirir. Bir politika hangi eylemin seçileceğini belirler. Örneğin `v_next = 1 + .05*2` ile bir adım sonrası 1,1 m/s çıkar. Düşük hız hatası görevin tamamlanacağı anlamına gelmez. Paket 04 politika eğitmez.
