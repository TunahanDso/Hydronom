# 0021 · Hydronom giriş makalesi / Introductory article
2026-12-16 · Base / Taban `2f3316e5b717df3f629296f4ad27c86128b59eef`

[PDF](../../docs/architecture/Hydronom-Makale.pdf) · [XeLaTeX](../../docs/architecture/Hydronom-Makale.tex)

## Türkçe

Birinci sınıf öğrencileri için karar belgesini değiştirmek yerine bağımsız bir makale eklendi. README ve dizin güncellendi. Yirmi bölümde ölçüm, fizik, öğrenme, yetki ve yazılım ilişkileri Mavera örneği üzerinden açıklanır. Örnek değerler ölçüm sanılmamalıdır. Mimari ve çalışan kod değişmedi.

Aşağıdaki çift derleme ve 27 sayfanın görsel incelemesi tamamlandı. Eksik karakter, taşma veya çözümsüz atıf yok. Yerel Git özetleri yüklenen nesnelerle eşleşti. Yazılım ve saha testleri çalıştırılmadı. Kabul kapsamı belge ve bağlantılardır. Geri dönüş için belge commit'ini geri çevirin. M01.04 devam ediyor.

## English

A separate first-year introduction preserves the decision paper. The README and register link the article. Twenty sections trace measurements, physics, learning, authority and software through a Mavera example. Illustrative values are not field results. Architecture and executable code are unchanged.

Both build passes and visual review of 27 pages completed without missing glyphs, overflow or unresolved citations. Uploaded blobs matched local Git hashes. Acceptance covers documentation and links only. Software and field tests were not run. Revert the documentation commit to roll back. M01.04 remains active.

## Build / Derleme
XeLaTeX, Noto Serif, Noto Sans

```sh
cd docs/architecture
xelatex -halt-on-error Hydronom-Makale.tex
xelatex -halt-on-error Hydronom-Makale.tex
pdftoppm -scale-to 550 -png Hydronom-Makale.pdf article
```
