# 0018 — Bounded TCP transport / Sınırlı TCP taşıması

**Date / Tarih:** 2026-12-16 · **Milestone / Aşama:** M01.04 · **State / Durum:** Implementation, CI pending / Uygulama, CI bekliyor

## Türkçe

### Bulgu ve karar
0017, dinleyici ve istemci yaşam döngülerini sahipli hale getirdi. Ancak her yayın, her istemci için beklenmeyen yazma görevi oluşturuyordu. Semaphore yazmaları serileştiriyordu, bekleyen görev sayısını sınırlamıyordu. Ayrıca ReadLineAsync tek satırı sınırsız büyütebiliyordu. Yavaş ya da hatalı bir peer, otonomi ana döngüsünün kaynaklarını tüketmemeli.

### Uygulama
- TCP JSON dinleyicisi başına en fazla 16 aktif bağlantı; üst limitte yeni bağlantı kapatılır.
- UTF-8 NDJSON için LF dahil 1 MiB çerçeve sınırı. Parçalı ve birleşik soket okumaları, CRLF ve ilk UTF-8 BOM desteklenir. Eksik son çerçeve, hatalı UTF-8, sınır aşımı ve satır içi CR bağlantıyı kapatır. Çıktıda tek satır zorunlu; JSON semantik şema doğrulaması bu adımın kapsamında değil.
- Her peer tek, sahipli ve kapanışta beklenen yazıcıya sahiptir. FIFO en fazla 64 çerçeve ve 4 MiB bekleyen **ve yazılmakta olan** wire baytı tutar. Dolduğunda yalnızca ilgili peer kapatılır; çerçeve sessizce düşürülmez. 2 saniye yazma süresi sınırı; gerçek ağ/OS davranışına bağlıdır.
- StreamSubscribe ilk sıraya alınır, daha sonra peer görünür olur. Kaynağa kendi satırı yansıtılmaz. Yayınlayan taraf ağ teslimini beklemez; BroadcastAsync ağ teslimi/ACK değil, yerel teklif anlamındadır. Her çerçeve tek UTF-8 buffer olarak kodlanıp paylaşılır.
- TransportSnapshot: kayıtlı peer sayısı, reddedilen bağlantı, taşma, zaman aşımı, hatalı giriş, reddedilen çıkış, yerel yazma sayısı. Bunlar uzaktan teslim garantisi değildir.
- Sınırlar TcpJsonTransportLimits constructor ile ayarlanabilir; uygulama ayar dosyası ve Studio görünümü henüz eklenmedi. Sınırlar seçilmiş mühendislik varsayılanlarıdır, D315 performans ölçümleri değildir.

### Kabul planı
Lifecycle smoke projesine gerçek loopback testleri eklendi: greeting sırası, FIFO, parçalı UTF-8, birleşik satırlar, kaynağa yansıtmama, bağlantı sınırı, kesin bayt sınırı, fazla/çok satırlı çıktı, fazla ve bozuk UTF-8 giriş, yavaş peer taşması, yeni sağlıklı bağlantı ve sahipli kapanış. Windows/Linux CI sonucu ayrı kayıtla kaydedilecek.

### Açık sınırlar
Bu bir mesaj kimlik doğrulama, TLS, yetki, protokol şema veya kaynak güveni çözümü değildir. TCP command listener ayrı incelenecek. Yazma timeout'u kodda var; bağımsız deterministik timeout testi ve fiziksel kart/ağ yük ölçümü bekliyor. İşletim sistemi tamponları, callback/JSON ayrıştırma, eşzamanlı yayıncıların geçici tahsisleri ve debug log disk büyümesi kuyruk bütçesi kapsamında değildir. Birden çok yayıncı arasında küresel sıra garantisi yok; her peer kendi kabul FIFO'sunu korur. Sonraki iş: gerçek/sim/replay veri kökeni ve durum yetkisi.

## English

### Finding and decision
0017 gave the listener and sessions explicit lifetime ownership. A semaphore still serialized an unbounded number of detached per-peer writes, and ReadLineAsync could accumulate an unlimited line. A slow or malformed peer must not exhaust the autonomy loop's resources.

### Implementation
- Maximum 16 active TCP JSON sessions per listener; excess accepted sockets close.
- UTF-8 NDJSON, 1 MiB maximum wire frame including LF. Fragmented/coalesced reads, CRLF and first UTF-8 BOM supported. Incomplete EOF frames, invalid UTF-8, oversize and embedded CR close the offending connection. Outbound data must be one line; semantic JSON schema validation is outside this increment.
- One owned writer per peer, joined at shutdown. FIFO with at most 64 frames and 4 MiB pending **including in-flight** wire bytes. Overflow disconnects only the offending peer instead of silently dropping frames. Per-write deadline 2 seconds, subject to OS/network behavior.
- StreamSubscribe enters the FIFO before registration; no mirroring back to origin. BroadcastAsync only offers data locally, does not wait for or prove remote delivery. Shared immutable encoded buffers avoid per-peer copies.
- TransportSnapshot provides local registered-peer, admission rejection, overflow, write timeout, invalid ingress, rejected egress and write counters. None is a remote ACK.
- Constructor-level TcpJsonTransportLimits are adjustable; no appsettings/Studio surface yet. Defaults are engineering choices, not D315 benchmarks.

### Acceptance plan
Real loopback Lifecycle smoke regressions: greeting and FIFO, split UTF-8/coalesced lines, no sender echo, admission cap, exact byte boundary, oversize/multiline outbound rejection, oversized and malformed ingress, slow-peer overflow, healthy reconnection and owned shutdown. Windows/Linux CI evidence will be recorded separately.

### Remaining constraints
Not authentication, TLS, authorization, schema or source-trust enforcement. Command listener requires its own audit. Write deadline implementation is present; independent deterministic deadline test and physical network/load measurements remain open. OS buffers, callbacks/JSON parsing, temporary concurrent publisher allocations and debug log disk growth are outside the queue budget. Cross-publisher global ordering is not promised; each peer preserves its own accepted FIFO. Next: physical/sim/replay provenance and state authority.
