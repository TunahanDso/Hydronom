# Hydronom engineering archive

This archive is permanent project memory, separate from active products.

- [Development register](development/INDEX.md): one numbered report per coherent change, committed together with the changes.
- [Legacy](legacy/README.md): retired source snapshots; not active build, runtime, hardware or deployment targets.
- Each report must capture date, base revision, motivation, alternatives, precise changes, architecture consequences, test commands/results (including not run), risks, rollback, acceptance gates and next step.
- Never rewrite previous reports to hide a problem; append a correction or a later entry. Do not claim a test passed without evidence.
- Development priority: changes must strengthen the final platform-independent architecture and remain reviewable, reversible and measurable. Hardware-specific code belongs at an adapter boundary.

## Release policy / Yayın politikası

Every new record is bilingual (English and Turkish); earlier records receive a language companion without altering their historical results. Each update reaches main only after its acceptance checks pass, preferably through a reviewed PR; preserve history, never force-push main.

Her yeni kayıt İngilizce ve Türkçe tutulur; eski kayıtlara tarihsel sonuçlarını değiştirmeyen dil eşlikçisi eklenir. Her değişiklik kabul kontrolleri başarılı olduğunda main'e alınır; öncelik PR üzerinden birleştirmedir, main'e force-push yapılmaz.
