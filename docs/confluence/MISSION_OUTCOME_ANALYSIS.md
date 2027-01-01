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

<!-- SONUC -->
