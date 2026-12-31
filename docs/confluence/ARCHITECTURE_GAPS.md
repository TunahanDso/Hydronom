# Mimari boşluklar ve P12 kararları

| No | Boşluk | P12 kararı | Neden böyle |
|---|---|---|---|
| G-01 | Dünya düz su ve birkaç tümsekten ibaret | `Hydronom.Simulation/Basin`: tohumdan üretilen 12×12 km havza. Yükseklik, su yüzeyi, yatak, akıntı, örtü, yol, köprü ayrı katmanlar. Senaryo onu `World` alanıyla seçer; eski senaryolar aynen çalışır | Eski görevler ve kayıtlar bozulmaz |
| G-02 | Su seviyesi sabit | Düşey başlangıç noktası *o anki su yüzeyidir*. Su yükselince bütün zemin aynı miktarda alçalır. Seviye saniyede milimetrenin altında değiştiği için bu, sabit hızlı bir eşya sistemine geçiştir ve kuvvetleri değiştirmez | Bütün araçların derinlik, su çekimi ve kıyı mantığı değişmeden doğru kalır; taşkın gerçekten araziyi kaplar |
| G-03 | Kara aracı filoda yok | Alan `ground`. Harita üzerinde eğim, örtü ve yol maliyetli yol bulma; gövde `GroundPlane` ile eğim, tutunma ve yuvarlanma direncini gerçekten görür | Dağın içinden geçemez, çamurda kayar |
| G-04 | Araçlar birbirinden yalnız konum yardımı isteyebiliyor | Genel sözleşme ağı protokolü: çağrı, teklif, atama, kabul, yürütme, sonuç. Çağıran araç veya istasyon yöneticidir; teklif eden araç kendi enerjisine, dönüş rezervine ve işine bakarak reddedebilir | İş birliği senaryoya yazılmaz, yetenek ve maliyetten doğar |
| G-05 | Hareketli bir yere iniş yok | Güverte `MovingDeck` olarak gövde denklemine girer, tepkisi tekneye uygulanır. İniş bağıl ölçümle yapılır | Işınlama ve eşitlenmiş koordinat yok |
| G-06 | Araçlar arasında enerji akışı yok | Ayrı enerji defteri: verenin kaybı, alanın kazancı, dönüşüm kaybı, güç ve kapasite sınırı, verenin dönüş rezervi | Enerji yoktan oluşmaz |
| G-07 | Yağmur, sis, çamur, heyelan, köprü yıkılması yok | Zamana bağlı çevre: her değişken hangi fiziksel modeli ve hangi sensörü etkilediğiyle birlikte tanımlanır | Yalnız görsel olan açıkça öyle işaretlenir |
| G-08 | Haberleşmeyi arazi kesmiyor | `FleetChannel` iki uç arasında arazi profiline bakar: kırınım kaybı ve kapanma | Röle ihtiyacı fizikten doğar |
| G-09 | Hakem insan ve ikmal bilmiyor | Ayrı kurtarma ölçütleri; deniz görevlerinin ölçütleri aynı kalır | Eski sonuçlarla karşılaştırma bozulmaz |
| G-10 | Studio'da haberleşme, enerji, karar panelleri dağınık | Kayıttan beslenen paneller; kayıtta olmayan alan "yok" diye gösterilir | Sahte veri üretilmez |

## Sınırlar

- Otonomi çekirdeği, güdüm ve üst düzey güvenlik Hydronom'da; tahsis, bekçi ve yürütme HydRust'ta kalır.
- Studio kapalıyken görev eksiksiz çalışır.
- Simülatörün gerçeği (`TruePosition`, nesne kimliği) yalnız FleetSim, hakem ve Studio'nun "gerçek" katmanındadır. Bunu denetleyen otomatik test P12'nin kabul ölçütüdür.
- Sözleşmeler yalnız isteğe bağlı alanlarla genişler; eski kayıtlar açılmaya devam eder.
