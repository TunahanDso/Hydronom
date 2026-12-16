# Retired code — preserved, not deployed

Decision (2026-12-16): Pico is no longer a target platform. The Python sensor hub is no longer an active dependency. Both are archived instead of deleted.

Snapshot directories preserve original repository-relative paths under `archive/legacy/`: root Python, Pico MCU firmware, Pico RF communication, Pico sensor firmware, explicit C# Pico USB sensor backend / protocol and their two smoke tests, Python launcher and backup runtime. Their Git trees/blobs are copied from baseline commit 2063612c0acded7793a30d0b46c607ba2463db11 then removed from original active locations. Archived projects may have historical paths/dependencies and are not expected to compile standalone. They are documentary references only.

C# generic TCP/NDJSON, serial and sensor abstractions are not inherently Python/Pico; retained for platform independence. The existing generic serial actuation path is disabled by default; explicit non-Pico configurations require validation. Historic generated outputs and past architectural reports are retained as evidence, not deployment inputs. Do not execute archived firmware or scripts as part of supported runtime. 

## 0003 / 2026-12-16

Retired native C sensor sources and managed interop, direct PCA bridge, Python HydroScan/Command and experimental 3D viewer are historical only. Build artifacts and comment-only source manifests are not deployed. See [0003](../development/0003-2026-12-16-foundation-studio.md).

C sensör kaynakları ve C# interop, doğrudan PCA köprüsü, Python HydroScan/Command ve deneysel 3D görüntüleyici yalnızca tarihsel kayıttır. Derleme çıktıları ve yorum dosyaları dağıtılmaz.
