# HR/1 wire contract — experimental

A transport is responsible for delivering whole messages; this codec does not implement stream framing, IVC discovery, authentication, or a physical command channel.

| Offset | Size | Field |
|---|---|---|
| 0 | 2 | ASCII HR (48 52 hex) |
| 2 | 1 | version = 1 |
| 3 | 1 | message kind (1 heartbeat, 2 status, 3 sensor sample) |
| 4 | 4 | sequence, unsigned little endian |
| 8 | 2 | payload length, unsigned little endian, 0..256 |
| 10 | n | payload |
| 10+n | 2 | CRC-16/CCITT-FALSE little endian |

CRC init FFFF, poly 1021, no reflection or final XOR, check 29B1 for ASCII 123456789. CRC covers header + payload; it is accidental-corruption detection, NOT protection against a malicious sender.

Heartbeat payload must be empty. Status/sensor payloads are opaque until their schemas are ratified. Unknown kinds, lengths, versions, CRC mismatches, trailing bytes and truncated input are rejected. There is no actuator command message in HR/1. A valid packet or healthy link does not grant output authority.

Common heartbeat vector (sequence 0x12345678): `48520101785634120000e8b7`.

The receiver uses local monotonic time; only validated, increasing heartbeat sequence values refresh its deadline. Modular u32 progression accepts wrap-around, rejects duplicates and deltas >= 2^31. Timeout is inclusive. Timeout/clock regression/local stop fault latches; explicit trusted local reset returns to awaiting heartbeat. Reset must never be callable from unauthenticated link traffic. A new transport session must establish identity and reset sequence tracking with local authorization. Before physical outputs: implement authenticated session protocol, bounded receive buffers, fail-safe hardware gates, per-device commissioning and independent timing validation.
