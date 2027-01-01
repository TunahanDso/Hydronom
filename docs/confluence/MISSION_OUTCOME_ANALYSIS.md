# Kime ulaşılamadı ve neden?

Bu belge iki soruya cevap verir: ilk sürümde normal hava neden fırtınadan kötüydü, ve donmuş sürümde (`1eb1b445`) ulaşılamayan her kişinin nedeni nedir?

Nedenler elle yazılmaz. `Hydronom.FleetSim causes <klasör>` her kişi için kayıttan on üç nedenden birini seçer, kanıtını yazar, aracın kararını ve hakemin kararını ayrı sütunlarda tutar. Dünyada gerçekten yol olup olmadığını da araçtan bağımsız hesaplar.

## 1. Normal hava neden fırtınadan kötü çıktı?

`4286efba` sürümündeki altı uçuş: normal 3/6 ve 3/6, fırtına 5/6 ve 6/6, sel 3/6 ve 2/6.

**Hava koşulu asıl neden değildi.** Her koşulda yalnız iki uçuş vardı ve sonuç, hangi kusurun hangi tohumda tetiklendiğine bağlıydı. Kusurlar koşuldan bağımsızdı; düzeltildikçe sonuçlar da yer değiştirdi.

| Kusur | Kimi etkiledi | Nasıl bulundu | Kayıt |
|---|---|---|---|
| Uçak 10 m/s planlıyor, gizli bir sınır yüzünden 6 m/s uçuyordu | Geç bulunan herkes | Planlanan ve uçulan sürat karşılaştırıldı | F-22 |
| Arama teklifi gerçek arama süresini ve enerjisini az sayıyordu; 44 aramanın 11'i yarıda kaldı | Kıyı, ova, Karaçam | Teklif ile harcanan enerji karşılaştırıldı | F-29 |
| Atama mesajı bir kez kaybolunca iş 150 s bekliyordu | Herkes | Mesaj kaydı | F-15 |
| Yanıtı gelmeyen enerji çağrısı Mavera'yı kilitliyordu | Ada, tekne | İş sahipliği çizelgesi | F-33 |
| Kıyıya koşut giden teknenin kamerası kıyıya hiç bakmıyordu | Kıyıdaki kişi | Kameranın yönü ve görülen hücreler | F-26 |
| Tekne teslim yerinde akıntıyla sürükleniyordu | Ada | 10 s'lik bekleyişin konum izi | F-21, F-44 |
| Yanaşma yeri menzilin ucunda aranmıyordu, beş deneme bir saniyede tükeniyordu | Ada | 10–13 m'de biten beş teslim | F-41, F-47 |
| Uzaktan görülen karaltı kişi sayılıyor, hakem teslimi kabul etmiyordu | Ada | Araç ile hakemin ayrıştığı tek olay | F-35, F-40 |
| Kişiye 120 m kala eve çağrılma | Karaçam | Geri çağırma anındaki uzaklık | F-43 |
| Teslim aracı sürüklenen kayığın eski yolunu izliyordu | Kayık | Tahmin ile gerçek iz | F-25 |
| Arayanın hatalı yeri karaya düşünce istasyon kayığı sürüklemiyordu; aynı yere üç kez bakılıp ihbar kapatılıyordu | Kayık (24 uçuşun 15'i) | İstasyonun yeri ile gerçek iz | F-57 |
| Çamurdan çıkmış araç kendini saplanmış sanıyordu | Ova, Karaçam | Deneme sırasında gidilen yol | F-56 |

## 2. Torrent 4/6'dan 3/6'ya neden düştü?

Aynı tohumda iki ayrı şey oldu. Arazi'nin batakta bekleme kuralı aracı korudu ama zaman harcadı (F-12). Demirağ'ın dönüş payı artınca daha az arama yaptı (F-08). Güvenlik düzeltmesi görev başarısını gerçekten düşürdü; rezerv geri gevşetilmedi. Kaybedilen pay, güvenlik dışındaki kusurlar düzeltilerek geri alındı.

Taşkın Ovası'ndaki kişi ise sel koşulunda fiziksel olarak ulaşılamaz durumdadır. Karadan yol yalnız ilk 240–480 saniyede açıktır ve Arazi'nin oraya varması daha uzun sürer. Bu kişi başarı hesabından çıkarılmadı; değişmeyen bir negatif örnektir.

## 3. İlk donmuş sürüm ve neden yeniden donduruldu?

`402e452b` ilk donmuş sürümdü. 28 pilot uçuşunda üç güvenlik olayı çıktı; üçünde de Arazi Güney Köprüsü'nden nehre düştü (F-54, F-55). Aynı pilot, sürüklenen kayığın hiç aranmadığını (F-57) ve iki çamur kusurunu (F-56, F-58) gösterdi. Hata görülmüş bir sürümle ana kampanya uçulmadı: düzeltmeler önce aynı tohumlarda, sonra yeni tohumlarda (24 ve 25) doğrulandı, sürüm `6cc88866` olarak yeniden donduruldu ve pilot baştan uçuldu. O pilotta da bir çarpışma çıktı: Mavera, geri çekilirken akıntıyla bir kayaya yaslandı (F-59). Kusur düzeltildi, sürüm `74237e49` olarak donduruldu. Üçüncü pilotta güvenlik olayı çıkmadı, ama ana kampanyanın 12. uçuşunda Demirağ iniş denemesini bıraktıktan sonra suya değdi (F-60) ve kampanya durduruldu. Düzeltmeden sonra pilotta bulunmayan koşullar da uçuldu: güverte, röle, sensör, enerji ve karma arıza denemeleri. Bu prova F-61 ile F-68 arasını gösterdi. Sürüm `1eb1b445` olarak donduruldu.

Ana kampanya 27–39 tohumlarını kullanır; 26 geliştirme sırasında görüldü. Geliştirme sırasında uçulmuş hiçbir tohum ana sonuçlara girmez.

Kural, ana uçuşlardan önce yazıldı: `1eb1b445` ile kampanya sonuna kadar uçar. Çıkan güvenlik olayı sonuçtur, sayılır ve nedeni yazılır. Sürüm yeniden dondurulmaz; yoksa yalnız temiz çıkan sürüm raporlanmış olurdu.

Aynı tohumlarda beş uçuşun karşılaştırması: 30 kişiden 16'sı yerine 21'i.

| Uçuş | `402e452b` | `6cc88866` |
|---|---:|---:|
| C-normal-s21 | 3 | 4 |
| D-storm-s22 | 3 | 5 |
| D-normal-s22 | 4 | 5 |
| B-storm-s21 | 4 | 5 |
| D-torrent-s22 | 2 | 2 |

Bu beş uçuş düzeltmeler için seçildi; genel başarı oranı değildir. `6cc88866` kaydının açıklamasındaki "düzeltmelerden önce 24" sayısı yanlıştır: yedi uçuşun ikisi eski sürümle hiç uçulmamıştı. Doğru karşılaştırma bu tablodur.

## 4. Ana kampanyanın sonucu (`1eb1b445`, 156 uçuş, 27–39 tohumları)

Her grup aynı 39 koşulda uçtu: 13 tohum, üç hava. Her uçuşta altı kişi vardı.

| Grup | Kurtarılan kişi | Ortalama (%95 aralık) | Tam görev | Güvenlik hatası |
|---|---:|---:|---:|---:|
| A bağımsız | 67 / 234 | 1,72 (1,44–2,00) | 0 | 2 |
| B bilgi paylaşımı | 135 / 234 | 3,46 (3,08–3,85) | 1 | 6 |
| C yardımlaşma | 142 / 234 | 3,64 (3,26–4,03) | 2 | 3 |
| D yardımlaşma ve güvertede enerji | 140 / 234 | 3,59 (3,18–4,03) | 1 | 4 |

- **Bilgi paylaşımı işe yaradı.** A'dan B'ye fark uçuş başına 1,74 kişi (tohum bazlı %95 aralık 1,23–2,26; Holm düzeltmeli p < 0,001). 39 koşulun 31'inde B daha iyi, 1'inde daha kötüydü.
- **Gelişmiş yardımlaşmanın ek katkısı kanıtlanmadı.** B'den C'ye fark 0,18 kişi; düzeltilmiş p = 0,25.
- **Güvertede enerjinin ek katkısı kanıtlanmadı.** C'den D'ye fark -0,05 kişi (-0,18 … 0,08); düzeltilmiş p = 0,48.
- **Hava sırası artık beklenen yönde:** normal 206, fırtına 170, sel 108 kişi (her biri 312 kişi). Eski kayıttaki "normal, fırtınadan kötü" sonucu bu sürümde yok.
- **Görevlerin çoğu tamamlanmadı.** 156 uçuşun 4'ü tam, 134'ü kısmi, 3'ü başarısız, 15'i güvenlik hatasıdır.

### Ulaşılamayan kişiler neden ulaşılamadı?

936 kişinin 484'üne ulaşıldı. Kalan 452 kişinin her biri için `causes.csv` dosyasında neden ve kanıt satırı vardır.

| Neden | A | B | C | D | Toplam |
|---|---:|---:|---:|---:|---:|
| Hiç görülmedi | 34 | 36 | 37 | 39 | 146 |
| Yanlış sınıflandı | 79 | 10 | 8 | 12 | 109 |
| Ulaşılabilir yol yoktu | 0 | 20 | 20 | 18 | 58 |
| Konumu yanlış kestirildi | 22 | 13 | 9 | 10 | 54 |
| İş kimseye verilmedi | 30 | 0 | 0 | 0 | 30 |
| Süre bitti | 0 | 11 | 8 | 7 | 26 |
| Vardı, teslim edemedi | 0 | 5 | 6 | 6 | 17 |
| Yardım reddedildi | 0 | 2 | 3 | 2 | 7 |
| İhbar kapandı, kit başka kişiye gitti | 2 | 0 | 0 | 0 | 2 |
| Enerji | 0 | 1 | 1 | 0 | 2 |
| İşi yapan araç kayboldu | 0 | 1 | 0 | 0 | 1 |

- "Hiç görülmedi", kişinin hiçbir zaman doğrulanacak kadar görülmediği anlamına gelir; bir kısmı tek bir karede göründü, ikinci bakış yapılamadı.
- Sessiz Kıyı'daki kişi en zor olanıdır: 156 uçuşun 16'sında ulaşıldı, 95'inde hiç görülmedi. Bu 95 uçuşun 91'inde tarama daha acil bir iş için yarıda bırakıldı.
- Yol yokluğunun 47'si sel koşulundadır. Taşkın Ovası'na giden yol bu havada ilk dakikalarda kapanıyor.
- Enerji yalnız 2 kişide belirleyiciydi. Güvertede şarjın kişi sayısını artırmamasının ana nedeni budur.

### Güvenlik hataları

On beş hatanın tamamı nedenine kadar izlendi; kayıtları `P12_FAILURE_REGISTER.md` içinde F-70 ile F-75 arasındadır. Yedisinde ani batarya kaybı Demirağ'ı rezervin altına indirdi, araç yine de güvenle indi. Beşinde Arazi yamaçtan ya da çamurdan suya kaydı, üçünde Mavera kayaya ya da dibe değdi. Bu kusurlar donmuş sürümde açık durumdadır.

## 5. Mavera'nın Demirağ'a enerji vermesi görevi ne zaman iyileştiriyor?

**Bu kampanyada iyileştirmedi.** 39 uçuşta 132 istek yapıldı, 28'i kabul edildi, 12 uçuşta 22 şarj gerçekleşti.

| | Şarj olan 12 çift | Şarj olmayan 27 çift |
|---|---:|---:|
| D ile C arasındaki kişi farkı | +0,08 | -0,11 |
| Demirağ'ın arama süresi, C | 1460 s | 1452 s |
| Demirağ'ın arama süresi, D | 1165 s | 1479 s |
| Demirağ'ın net kazancı | 112 Wh | 0 |
| Mavera'nın bu işe ayırdığı süre | 1104 s | 1 s |

- Ret nedenleri: 69 kez yakında uygun tekne yoktu, 35 kez istasyon daha erken hazırdı.
- Şarj olan uçuşlarda Demirağ daha az aradı. Ayrılan süre, kazanılan enerjiden daha değerliydi.
- Şarj olan uçuşlar rastgele seçilmedi; sistem uygun gördüğünde şarj etti. Bu tablo neden-sonuç kanıtı değildir.

### Ayrı iniş ve şarj denemeleri (`1eb1b445`, 17 koşul × 4 tohum = 68 uçuş)

Bu denemelerde tekne yakındadır ve uçağın bataryası bilerek dolu değildir. Soru, görevin iyileşip iyileşmediği değil, iniş ve şarjın güvenle yapılıp yapılmadığıdır.

| 146 enerji isteği | Sayı |
|---|---:|
| İndi, kilitlendi, şarj oldu, yeniden kalktı | 71 |
| Yola çıkmadan reddedildi | 68 |
| Yolda ya da güverte üstünde güvenle vazgeçti | 7 |
| Sert iniş, çarpışma, karaya oturma | 0 |

- 74 iniş görevinde 77 alçalma denemesi yapıldı, 71'i temasla bitti. Üç inişte ikinci deneme gerekti. Üç denemede kamera tümüyle karardığı için araç güverteye hiç değmeden vazgeçti.
- Temas noktasının ortadan uzaklığı: P50 0,02 m, P95 0,05 m, en çok 0,26 m. Kenara kalan pay en az 0,59 m. Alçalma hızı en çok 0,55 m/s.
- Ret nedenleri: istasyon daha erken hazır (41), yakında uygun tekne yok (23), enerji dönüşe ancak yetiyor (4).
- Şarjı 42 kez tekne bitirdi, çünkü verebileceği payı verdi. Üç kez telsiz kesilince araç şarjı bırakıp kalktı.
- **Enerji dengesi:** Mavera 5570,9 Wh verdi; 4902,4 Wh uçağa ulaştı, 668,5 Wh dönüştürücüde ısı oldu (verim 0,88). Uçak bunun 418,5 Wh'ini güvertede beklerken harcadı, bataryasında 4483,9 Wh kaldı. Dört araçta açıklanamayan en büyük fark 0,002 Wh'tir (`energy_ledger.py`, iniş denemeleri ve ana kampanya, 224 uçuş).
- Bir uçuş güvenlik ölçütünü geçemedi: `aircraft-low-s1`, A-08. Ani kayıp uçağa dönüş yolundan az pay bıraktı (8,4 Wh, gereken 16,4 Wh). Uçak şarj isteğini geri çekti ve hemen döndü; rezervin 0,2 Wh altında indi. F-71 ile aynı türdendir.

**Sonuç:** Güverteye iniş ve şarj, benzetimde güvenle çalışıyor. Ama ana görevde kişi sayısını artırdığı gösterilemedi. Şarjın yararlı olabileceği koşul, teknenin yakında, istasyonun uzakta ve uçağın enerjisinin gerçekten sınırlayıcı olduğu görevdir; bu havzada üçü bir arada seyrek oluşuyor.

### Haberleşme rölesi (`1eb1b445`, 52 uçuş, her koşulda 4 tohum)

| Koşul | Röle | İstasyonun araçtan haber alamadığı süre | İşin süresi | Çağrının sahadaki araca ulaşması |
|---|---|---:|---:|---:|
| İstasyon direği hasarlı | yok (B) | 479 s | 845 s | 367 s |
| İstasyon direği hasarlı | var (C) | 0 s | 478 s | 0,5 s |
| Arazi'nin anteni hasarlı | yok (B) | 391 s | 758 s | 281 s |
| Arazi'nin anteni hasarlı | var (C) | 63 s | 478 s | 0,5 s |
| Anten sonradan düzeliyor | var (C) | 63 s | 478 s | 0,3 s |
| Uçağın telsizi 90 s susuyor | var (C) | 147 s | 520 s | 42 s |
| Uçağa daha acil iş var | reddedildi | 393 s | 777 s | 300 s |
| Uçağın enerjisi az | reddedildi | 386 s | 718 s | 241 s |
| Derun, Mavera yakında | akustik | 0 s | – | – |
| Derun, su altı gürültüsü | akustik | 63 s | – | – |
| Derun yalnız | yok | 190 s | – | – |

- Eşleştirilmiş sekiz uçuşun sekizinde röle sessizliği ve iş süresini kısalttı. Koşul başına dört tohum vardır; tablo betimleyicidir.
- Demirağ çağrıdan ortalama 31 s sonra röle yerindeydi. Bağlantı dönünce röle işi kendiliğinden bitti (`LINK_BACK`).
- Enerjisi yetmeyen uçak röleyi gerekçesiyle reddetti (`ENERGY_80_NEEDS_101`); daha acil işi olan uçak da reddetti (`TOO_LATE`).
- Derun–Mavera–istasyon zincirinde, Mavera yakındayken Derun'un istasyonla bağlantısı hiç kopmadı. Mavera yokken ortalama 190 s sessiz kaldı.
- Mesaj kaybı görevi bozmadı: 52 uçuşun hepsi tamamlandı, çifte teslim olmadı. Röle bu denemelerde görevi kurtarmadı, hızlandırdı.

## 6. Tek arıza kampanyaları (`1eb1b445`, D grubu, olağan hava, 1–4 tohumları)

Her uçuşta yalnız bir arıza var. Her arıza dört tohumda uçtu; bu sayı küçük farkları göstermeye yetmez, tablo betimleyicidir.

| Sensör arızası | Ulaşılan kişi (1, 2, 3, 4) | Ortalama | Güvenlik |
|---|---|---:|---|
| Demirağ'ın verisi gecikiyor | 6, 4, 4, 6 | 5,00 | – |
| Demirağ'ın uydu konumu zayıf | 5, 5, 5, 5 | 5,00 | – |
| Mavera uydu konumunu yitiriyor | 5, 6, 4, 5 | 5,00 | – |
| Derun'un sonarı susuyor | 6, 5, 4, 5 | 5,00 | 1 temas (F-80) |
| Mavera'nın kamerası susuyor | 5, 5, 4, 5 | 4,75 | – |
| Arazi uydu konumunu yitiriyor | 5, 5, 4, 5 | 4,75 | – |
| Mavera'nın lidarı susuyor | 5, 4, 5, 4 | 4,50 | – |
| Demirağ'ın kamerası susuyor | 4, 4, 4, 5 | 4,25 | – |
| Arazi'nin lidarı susuyor | 5, 4, 4, 3 | 4,00 | – |

| Enerji sınırı | Ulaşılan kişi (1, 2, 3, 4) | Ortalama | Güvenlik |
|---|---|---:|---|
| Derun 90 Wh yitiriyor | 6, 5, 5, 5 | 5,25 | 4 rezerv ihlali (F-82) |
| Arazi 150 Wh yitiriyor | 6, 4, 5, 5 | 5,00 | – |
| Demirağ 60 Wh yitiriyor | 6, 5, 4, 4 | 4,75 | – |
| Mavera 1200 Wh yitiriyor | 5, 4, 5, 5 | 4,75 | – |
| Demirağ 30 Wh yitiriyor | 4, 5, 4, 5 | 4,50 | – |
| Arazi 300 Wh yitiriyor | 2, 3, 2, 3 | 2,50 | – |

Aynı dört tohumun arızasız uçuşları 6, 5, 5 ve 5 kişiye ulaştı (ortalama 5,25; `baseline`). Her arızanın aynı tohumdaki arızasız eşine göre ortalama farkı:

| Arıza | Fark, kişi | Arıza | Fark, kişi |
|---|---:|---|---:|
| Arazi 300 Wh yitiriyor | −2,75 | Mavera'nın kamerası susuyor | −0,50 |
| Arazi'nin lidarı susuyor | −1,25 | Arazi uydu konumunu yitiriyor | −0,50 |
| Demirağ'ın kamerası susuyor | −1,00 | Arazi 150 Wh yitiriyor | −0,25 |
| Mavera'nın lidarı susuyor | −0,75 | Demirağ'ın verisi gecikiyor | −0,25 |
| Demirağ 30 Wh yitiriyor | −0,75 | Demirağ'ın uydu konumu zayıf | −0,25 |
| Demirağ 60 Wh yitiriyor | −0,50 | Mavera uydu konumunu yitiriyor | −0,25 |
| Mavera 1200 Wh yitiriyor | −0,50 | Derun'un sonarı susuyor | −0,25 |
| | | Derun 90 Wh yitiriyor | 0,00 |

Dört tohumun hepsinde kötüleşen yalnız ikisidir: Arazi'nin 300 Wh yitirmesi ve lidarının susması.

- Arazi'nin enerjisini yitirmesi en pahalı arızadır. Araç rezervi koruyup döndü; bundan sonra karadaki kişilere gidecek başka araç kalmadı. Filonun en zayıf noktası budur.
- En tehlikeli bulgu sonuç tablosunda görünmüyor: Derun, sonarı susmuşken yıkık köprünün altını "açık" bildirdi (F-80, 4 uçuşun 4'ü). Kimse o geçidi kullanmadığı için kaza olmadı.
- Derun, yerinde beklerken rezervin altına indi (F-82, 4 uçuşun 4'ü).

### Karma arızalar (E grubu, 15 uçuş)

Bir uçuş tam görev (`E-normal-s27`, 6/6), 12 uçuş kısmi, iki uçuş güvenlik hatasıdır (`E-normal-s28` F-70, `E-torrent-s30` F-71). Ortalama 3,2 kişidir. E grubu A–D ile eşleştirilmez ve karşılaştırılmaz.

## 7. Eski deniz görevleri yeni sürümde (`1eb1b445`; P09 sonuçlarıyla karıştırılmaz)

Blue Horizon görevleri yeni sürümle kısa bir grup olarak yeniden uçuruldu. Aynı tohumların P09 sonuçları (`9fa08718`) yanındadır.

| | P09 | P12 |
|---|---|---|
| 10 görev: tam | 8 | 7 |
| Doğrulanan hedef | 98 / 100 | 83 / 100 |
| Çarpışma | 0 | 0 |
| Rezervin altına inen görev | 0 | 1 |
| 24 itici arızası: sağlam iticinin suçlandığı deneme | 0 | 22 |
| 24 itici arızası: çarpışma / yakın geçiş | 0 / 0 | 0 / 3 |
| 9 piste iniş: çarpışma | 0 | 0 |
| 9 piste iniş: merkeze en büyük uzaklık | 4,56 m | 1,67 m |

**Deniz görevleri geriledi.** İki neden var:

1. P12-02 denizin fiziğini düzeltti: suyla sürüklenen tekne artık yanlışlıkla frenlenmiyor, dalga tekneyi beş kat fazla sallıyor. İtici sağlığı kestirimi buna ayarlanmadı (F-83). P09'un deniz sonuçları, gerçekte olandan daha sakin bir denizde alınmıştır.
2. Batarya kaybında hemen dönme kuralı denizde fazla temkinli (F-84).

İki kusur da donmuş sürümde açıktır. Havza kampanyasının sonuçları bunlardan belirgin biçimde etkilenmedi; itici şüphesi orada gerçek arızayla başlıyor. Yeni sürüm, deniz görevlerinde P09'un yerine geçmeye hazır değildir.
