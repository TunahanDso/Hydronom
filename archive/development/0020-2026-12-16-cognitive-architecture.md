# 0020 · Bütünleşik otonomi / Integrated autonomy

2026-12-16 · Base / Taban `0a38ae09f8eb1ff533236c269896a02becc1da3a`

[PDF](../../docs/architecture/Hydronom.pdf) · [XeLaTeX](../../docs/architecture/Hydronom.tex)

## Türkçe

Ayrı süreçlerin aynı görev ve kanıta dayanması için K01–K11 kararlarını kaydettik. Sıralı tek döngü ve sınırsız ortak yazma seçenekleri gecikme ve çelişki nedeniyle elendi. README hedefi ve belge bağlantılarını, dizin bu kaydı ekler. Kapsam 16 sayfalık Türkçe makale ve kaynağıdır. M02–M06 içinde öğrenme ve görev doğrulama yer alır. M09 saha olgunluğunu kapsar. Çalışan kod ve yetkiler değişmedi.

Aşağıdaki derleme iki kez başarılı oldu. Sayfalar görsel olarak kontrol edildi, taşma ve eksik karakter uyarısı yok. PDF ve kaynak Git nesneleri yerel özetlerle eşleşti. Yazılım, model, HIL veya saha testi çalıştırılmadı. Risk, hedef tasarımın mevcut işlev sanılmasıdır. Kabul için derlenebilir kaynak, okunabilir çıktı ve değişmeyen kod gerekir. Geri almak için belge commit'ini geri çevirin. Sıradaki iş M01.04 kaynak kökeni denetimidir.

## English

K01–K11 define how independent processes share mission intent and evidence. A blocking pipeline and unrestricted shared writes were rejected due to latency and conflict risks. The README links the Turkish article and source and maps cognition into M02–M06 with field maturity in M09. The register adds this record. Runtime code and permissions are unchanged.

Both compilation passes succeeded. All 16 rendered pages were reviewed without overflow or missing glyph warnings. PDF and source Git blobs match local hashes. No software, model, HIL or field tests ran. Readers could mistake target behavior for implemented functionality. Acceptance requires a buildable source, readable output and unchanged software. Revert this documentation commit to roll back. Next is M01.04 provenance review.

## Build / Derleme

TeX Live with XeLaTeX, TikZ, Noto Serif and Noto Sans.

```sh
cd docs/architecture
xelatex -halt-on-error Hydronom.tex
xelatex -halt-on-error Hydronom.tex
pdfinfo Hydronom.pdf
pdftoppm -scale-to 620 -png Hydronom.pdf review
```

PDF SHA-256 `45537f9d3dd36f8143ca64fcf70f0a5cdd93ec9846bdc128694f1fc808419fd6`
