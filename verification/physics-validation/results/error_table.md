# Hata tablosu

Commit: `44c663533402305c7f611c56434aad2d34491bf5`  
Seed: `20261230`  
HydronomRoot: `/agent/repos/Hydronom`

| ID | Bitki | Sonuç | Beklenen | Ölçülen | Mutlak | Bağıl | Tolerans |
|---|---|---|---:|---:|---:|---:|---:|
| E01-LIVE-V | LiveCoreIntegrator | Pass | 1.33333333 | 1.33333333 | 1.33226763E-15 | 9.99200722E-16 | 1E-09 |
| E01-LIVE-X | LiveCoreIntegrator | Fail | 0.666666667 | 0.68 | 0.0133333333 | 0.02 | 0.0001 |
| E01-LIB-X | SimulationLibrary | Pass | 0.666666667 | 0.666666667 | 4.4408921E-16 | 6.66133815E-16 | 1E-10 |
| E02-LIVE-W | LiveCoreIntegrator | Pass | 0.222222222 | 0.222222222 | 2.77555756E-17 | 1.2490009E-16 | 1E-09 |
| E02-LIB-W | SimulationLibrary | Pass | 2.73972603 | 2.73972603 | 2.66453526E-15 | 9.7255537E-16 | 1E-10 |
| E03-LIVE-Z | LiveRuntimeSequence | Pass | 6.63275855 | 6.59071696 | 0.0420415848 | 0.00633847659 | 0.08 |
| E03-LIVE-UUV | LiveCoreIntegrator | Fail | -2 | -2 | 0 | 0 | 1E-06 |
| E03-LIB-Z | SimulationLibrary | Pass | 5.096675 | 5.096675 | 2.66453526E-15 | 5.22798738E-16 | 1E-10 |
| E04-LIVE | LiveCoreIntegrator | Pass | 0.802171606 | 0.802171606 | 4.99600361E-15 | 6.22809829E-15 | 0.02 |
| E04-LIVE-CAP | LiveCoreIntegrator | Fail | 1.28496222 | 1.2 | 0.0849622185 | 0.066120402 | 0.02 |
| E05-LIVE | LiveCoreIntegrator | Pass | 0.305689565 | 0.305698123 | 8.55767054E-06 | 2.7994644E-05 | 0.0005 |
| E05-LIB | SimulationLibrary | Pass | 0.305689565 | 0.305689565 | 6.01616534E-11 | 1.96806369E-10 | 1E-06 |
| E06-LIVE | LiveCoreIntegrator | Pass | 0.999999999 | 0.999999999 | 1.02721165E-11 | 1.02721165E-11 | 0.002 |
| E07-LIVE | LiveCoreIntegrator | Fail | 1.55827669 | 0 | 1.55827669 | 1 | 0.05 |
| E07-LIB | SimulationLibrary | Pass | 1.55827669 | 1.55827669 | 8.8817842E-16 | 5.69974786E-16 | 1E-06 |
| E08-LIVE | LiveCoreIntegrator | Fail | 12 | 12 | 3.55271368E-15 | 2.96059473E-16 | 0.05 |
| E08-LIB | SimulationLibrary | Pass | -1.3924683 | -1.3924683 | 4.4408921E-16 | 3.18922313E-16 | 0.15 |
| E09-LIVE | LiveRuntimeSequence | Fail | 0 | -0.113340576 | 0.113340576 | unmeasured | 0.001 |
| E09-LIVE-QUAD | LiveRuntimeSequence | Fail | 4.368 | 2.48 | 1.888 | 0.432234432 | 0.05 |
| E09-LIB | SimulationLibrary | Pass | 0 | 0 | 0 | unmeasured | 1E-06 |
| E10-LIVE | LiveCoreIntegrator | Fail | 0.625988798 | 0.630912176 | 0.00492337844 | 0.00786496254 | 0.0001 |
| E10-LIB | SimulationLibrary | Pass | 0.0656298231 | 0.0656298231 | 1.38777878E-16 | 2.11455511E-15 | 0.005 |
| E11-LIVE | LiveCoreIntegrator | Pass | 0 | 0 | 0 | unmeasured | 1E-12 |
| E11-LIB | SimulationLibrary | Pass | 0 | 0 | 0 | unmeasured | 1E-12 |
| E12-LIVE | LiveCoreIntegrator | Pass | 0 | 2.22044605E-16 | 2.22044605E-16 | unmeasured | 1E-12 |
| E12-LIB | SimulationLibrary | Pass | 0 | 2.22044605E-16 | 2.22044605E-16 | unmeasured | 1E-12 |
| E13-CORE | LiveCoreIntegrator | Pass | 0 | 2.48253415E-16 | 2.48253415E-16 | unmeasured | 1E-12 |
| E13-YAW | LiveCoreIntegrator | Pass | 1 | 1 | 0 | 0 | 1E-12 |
| E14-LIVE | LiveCoreIntegrator | Pass | 1 | 1 | 1.68198788E-13 | 1.68198788E-13 | 0.15 |
| E14-LIB | SimulationLibrary | Pass | 0 | 1.11022302E-16 | 1.11022302E-16 | unmeasured | 1E-10 |
| E15-LIVE-ARAZI | LiveCoreIntegrator | Fail | 0.326315789 | 0.313157895 | 0.0131578947 | 0.0403225806 | 1E-06 |
| E15-LIVE-DERUN | LiveCoreIntegrator | Pass | 0.341274382 | 0.341274308 | 7.32443252E-08 | 2.14620051E-07 | 0.005 |
| E15-MASS-FLOOR | LiveCoreIntegrator | Fail | 0.04 | 0.02 | 0.02 | 0.5 | 1E-12 |
| E16-LIVE-HOVER-F | LiveFamilyPhysics | Pass | 0 | 0 | 0 | unmeasured | 1E-09 |
| E16-LIVE-GROUNDSPD | LiveFamilyPhysics | Fail | 0 | -6 | 6 | unmeasured | 1E-06 |
| E16-LIB-VTOL | SimulationLibrary | Fail | 0 | 4.95390758 | 4.95390758 | unmeasured | 1E-06 |
| E17-ZERO | LiveFamilyPhysics | Pass | 0 | 0 | 0 | unmeasured | 1E-12 |
| E17-APP | LiveFamilyPhysics | Pass | 6.18465844 | 6.18465844 | 0 | 0 | 1E-12 |
| E17-UNITS | LiveRuntimeSequence | Fail | -19.6085785 | -216.11792 | 196.509341 | 10.0216006 | 0.2 |
| E17-HEEL | LiveRuntimeSequence | Fail | 8 | 0 | 8 | 1 | 0.01 |
| E18-LIVE | LiveRuntimeSequence | Fail | 0 | 0 | 0 | unmeasured | 1E-09 |
| E18-LIB | SimulationLibrary | Pass | 0 | 9.29947247E-14 | 9.29947247E-14 | unmeasured | 0.15 |
| E19-LIVE | LiveFamilyPhysics | Pass | -44 | -44 | 0 | 0 | 1E-12 |
| E19-SAT | LiveFamilyPhysics | Pass | -120 | -120 | 0 | 0 | 1E-12 |
| E19-SLIPRATIO | LiveFamilyPhysics | Absent | unmeasured | unmeasured | unmeasured | unmeasured | 0 |
| E20-LIVE | LiveRuntimeSequence | Pass | 2 | 2 | 0 | 0 | 0.02 |
| E20-LIB | SimulationLibrary | Pass | 31.38128 | 31.38128 | 0 | 0 | 1E-09 |
| E20-LIVE-VTOL | LiveRuntimeSequence | Pass | 3 | 3 | 0 | 0 | 0.03 |

Ölçülmeyen değerler `unmeasured` olarak yazılır; sıfır ile doldurulmaz.
