# 0009 — Retired sensor and authority identifiers / Emekli sensör ve yetki kimlikleri

Date / Tarih: 2026-12-16

## English

The first complete-solution CI run of 0008 exposed CS0117 in SensorSourceInfo: a factory referenced the retired sensor runtime mode. Rust and the Ops web build passed; the .NET build did not. The candidate was not merged.

- Removed unused retired Pico and Python source factories and backend enum members. Existing surviving numeric identifiers are unchanged.
- Removed retired Python state modes, source identifiers and the authority opt-in. Undefined sources (including retired numeric IDs), unknown source, undefined modes, disabled and compare-only modes now reject authoritative updates, even if a caller supplies an explicit allow-list.
- Extended the existing pipeline smoke with retired identifiers 60/61, undefined 999 and retired mode 20, disabled and compare-only modes; CI runs it on Windows and Linux.
- Old code remains recoverable through Git history. This is not physical sensor validation; HydRust hardware integration remains a separate gate.

CI evidence for the initial failure: [HydRust](https://github.com/TunahanDso/Hydronom/actions/runs/49686993285), [Foundation](https://github.com/TunahanDso/Hydronom/actions/runs/49686993291). Retest pending.

## Türkçe

0008'in ilk tam çözüm CI çalışması, emekli çalışma moduna referans veren SensorSourceInfo fabrikasında CS0117 derleme hatasını yakaladı. Rust ve Ops web derlemesi başarılıydı; .NET başarısızdı. Aday main ile birleştirilmedi.

- Kullanılmayan Pico/Python kaynak fabrikaları ve backend enum üyeleri kaldırıldı. Kalan sayısal kimlikler korunuyor.
- Python durum modu, kaynak kimlikleri ve yetki açma seçeneği kaldırıldı. Tanımsız (emekli kimlikler dahil) ve Unknown kaynaklar ile tanımsız, Disabled ve CompareOnly modları, açık izin listesi verilse dahi ana durum güncellemesini reddediyor.
- Pipeline smoke testine emekli 60/61, tanımsız 999, emekli mod 20, Disabled ve CompareOnly regresyonları eklendi; Windows/Linux CI çalıştıracak.
- Eski kod Git geçmişinden erişilebilir. Fiziksel sensör doğrulaması yapılmadı; HydRust donanım entegrasyonu ayrı bir kabul kapısı.

İlk hata kanıtı: [HydRust](https://github.com/TunahanDso/Hydronom/actions/runs/49686993285), [Foundation](https://github.com/TunahanDso/Hydronom/actions/runs/49686993291). Tekrar test bekleniyor.
