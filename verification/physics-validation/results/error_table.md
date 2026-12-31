# Hata tablosu

Tested source commit: `6e3b8efc47963fc4c2b8b06fa82b1f1529866084`  
Lab head commit: `6e3b8efc47963fc4c2b8b06fa82b1f1529866084`  
Production base: `44c663533402305c7f611c56434aad2d34491bf5`  
Production sources identical to base: `True`  
Seed: `20261230`  
Seed usage: Seed drives randomized frame round-trip and quaternion samples. Other experiments are deterministic given the seed.  
Tree: `repository-under-test`

| ID | Bitki | Sonuç | Beklenen | Ölçülen | Mutlak | Bağıl | Tolerans |
|---|---|---|---:|---:|---:|---:|---:|
| E01-LIVE-V | LiveCoreIntegrator | Pass | 1.33333333 | 1.33333333 | 1.33226763E-15 | 9.99200722E-16 | 1E-09 |
| E01-LIVE-X | LiveCoreIntegrator | Pass | 0.68 | 0.68 | 2.22044605E-16 | 3.26536184E-16 | 1E-09 |
| E01-LIB-X | SimulationLibrary | Pass | 0.666666667 | 0.666666667 | 4.4408921E-16 | 6.66133815E-16 | 1E-10 |
| E02-LIVE-W | LiveCoreIntegrator | Pass | 0.222222222 | 0.222222222 | 2.77555756E-17 | 1.2490009E-16 | 1E-09 |
| E02-LIB-W | SimulationLibrary | Pass | 2.73972603 | 2.73972603 | 2.66453526E-15 | 9.7255537E-16 | 1E-10 |
| E03-LIVE-Z | LiveRuntimeSequence | Pass | 6.63275855 | 6.59071696 | 0.0420415848 | 0.00633847659 | 0.08 |
| E03-LIVE-UUV | LiveCoreIntegrator | Fail | -1.60194546 | -2 | 0.398054541 | 0.248481956 | 0.02 |
| E03-LIB-Z | SimulationLibrary | Pass | 5.096675 | 5.096675 | 2.66453526E-15 | 5.22798738E-16 | 1E-10 |
| E04-LIVE | LiveCoreIntegrator | Pass | 0.802171606 | 0.802171606 | 4.99600361E-15 | 6.22809829E-15 | 0.02 |
| E04-LIVE-CAP | LiveCoreIntegrator | Fail | 1.28496222 | 1.2 | 0.0849622185 | 0.066120402 | 0.02 |
| E05-LIVE | LiveCoreIntegrator | Pass | 0.305689565 | 0.305698123 | 8.55767054E-06 | 2.7994644E-05 | 0.0005 |
| E05-LIB | SimulationLibrary | Pass | 0.305689565 | 0.305689565 | 6.01616534E-11 | 1.96806369E-10 | 1E-06 |
| E06-LIVE | LiveCoreIntegrator | Pass | 0.999999999 | 0.999999999 | 1.02721165E-11 | 1.02721165E-11 | 0.002 |
| E07-LIVE | LiveCoreIntegrator | Fail | -1.37883158 | -1.5 | 0.121168419 | 0.087877606 | 0.03 |
| E07-LIB | SimulationLibrary | Pass | 1.55827669 | 1.55827669 | 8.8817842E-16 | 5.69974786E-16 | 1E-06 |
| E08-LIVE | LiveCoreIntegrator | Fail | -1.3924683 | 0 | 1.3924683 | 1 | 0.05 |
| E08-LIB | SimulationLibrary | Pass | -1.3924683 | -1.3924683 | 4.4408921E-16 | 3.18922313E-16 | 0.15 |
| E09-LIVE | LiveRuntimeSequence | Fail | 0 | -0.113340576 | 0.113340576 | n/a | 0.001 |
| E09-LIVE-QUAD | LiveRuntimeSequence | Fail | 4.368 | 2.48 | 1.888 | 0.432234432 | 0.05 |
| E09-LIB | SimulationLibrary | Pass | 0 | 0 | 0 | n/a | 1E-06 |
| E10-LIVE | LiveCoreIntegrator | Fail | 0.625988798 | 0.630912176 | 0.00492337844 | 0.00786496254 | 0.0001 |
| E10-LIB | SimulationLibrary | Pass | 0.0656298231 | 0.0656298231 | 1.38777878E-16 | 2.11455511E-15 | 0.005 |
| E11-LIVE | LiveCoreIntegrator | Pass | 0 | 0 | 0 | n/a | 1E-12 |
| E11-LIB | SimulationLibrary | Pass | 0 | 0 | 0 | n/a | 1E-12 |
| E12-LIVE | LiveCoreIntegrator | Pass | 0 | 2.22044605E-16 | 2.22044605E-16 | n/a | 1E-12 |
| E12-LIB | SimulationLibrary | Pass | 0 | 2.22044605E-16 | 2.22044605E-16 | n/a | 1E-12 |
| E13-CORE | LiveCoreIntegrator | Pass | 0 | 5.43895982E-16 | 5.43895982E-16 | n/a | 1E-12 |
| E13-YAW | LiveCoreIntegrator | Pass | 1 | 1 | 0 | 0 | 1E-12 |
| E14-LIVE | LiveCoreIntegrator | Pass | 1 | 1 | 1.68198788E-13 | 1.68198788E-13 | 0.15 |
| E14-LIB | SimulationLibrary | Pass | 4 | 4.0071528 | 0.00715279796 | 0.00178819949 | 0.4 |
| E15-LIVE-ARAZI | LiveCoreIntegrator | Fail | 0.326315789 | 0.313157895 | 0.0131578947 | 0.0403225806 | 1E-06 |
| E15-LIVE-DERUN | LiveCoreIntegrator | Pass | 0.341274382 | 0.341274308 | 7.32443252E-08 | 2.14620051E-07 | 0.005 |
| E15-MASS-FLOOR | LiveCoreIntegrator | Fail | 0.04 | 0.02 | 0.02 | 0.5 | 1E-12 |
| E16-LIVE-HOVER-F | LiveFamilyPhysics | Pass | 0 | 0 | 0 | n/a | 1E-09 |
| E16-LIVE-GROUNDSPD | LiveFamilyPhysics | Absent | unmeasured | unmeasured | unmeasured | unmeasured | 0 |
| E16-LIB-VTOL | SimulationLibrary | Fail | 0 | 4.95390758 | 4.95390758 | n/a | 1E-06 |
| E17-ZERO | LiveFamilyPhysics | Pass | 0 | 0 | 0 | n/a | 1E-12 |
| E17-APP | LiveFamilyPhysics | Pass | 6.18465844 | 6.18465844 | 0 | 0 | 1E-12 |
| E17-UNITS | LiveRuntimeSequence | Fail | -19.6085785 | -216.11792 | 196.509341 | 10.0216006 | 0.2 |
| E17-HEEL | LiveRuntimeSequence | Fail | 8 | 0 | 8 | 1 | 0.01 |
| E18-LIVE | LiveRuntimeSequence | Absent | unmeasured | unmeasured | unmeasured | unmeasured | 0 |
| E18-LIB | SimulationLibrary | Pass | 0 | 9.29947247E-14 | 9.29947247E-14 | n/a | 0.15 |
| E19-LIVE | LiveFamilyPhysics | Pass | -44 | -44 | 0 | 0 | 1E-12 |
| E19-SAT | LiveFamilyPhysics | Pass | -120 | -120 | 0 | 0 | 1E-12 |
| E19-LIB | SimulationLibrary | Pass | 99 | 99.121613 | 0.121613032 | 0.00122841446 | 1 |
| E19-SLIPRATIO | LiveFamilyPhysics | Absent | unmeasured | unmeasured | unmeasured | unmeasured | 0 |
| E20-LIVE | LiveRuntimeSequence | Pass | 2 | 2 | 0 | 0 | 0.02 |
| E20-LIB | SimulationLibrary | Pass | 31.38128 | 31.38128 | 0 | 0 | 1E-09 |
| E20-LIVE-VTOL | LiveRuntimeSequence | Pass | 3 | 3 | 0 | 0 | 0.03 |
| E01-hydronom_usv_mavera_2026 | LiveCoreIntegrator | Pass | 0.303030303 | 0.303030303 | 0 | 0 | 1E-09 |
| E01-hydronom_surface_mk1 | LiveCoreIntegrator | Pass | 0.416666667 | 0.416666667 | 5.55111512E-17 | 1.33226763E-16 | 1E-09 |
| E01-hydronom_uuv_main_2026 | LiveCoreIntegrator | Pass | 0.37037037 | 0.37037037 | 1.11022302E-16 | 2.99760217E-16 | 1E-09 |
| E01-hydronom_mini_rov_2026 | LiveCoreIntegrator | Pass | 2.08333333 | 2.08333333 | 8.8817842E-16 | 4.26325641E-16 | 1E-09 |
| E01-hydronom_ugv_arazi_ref | LiveCoreIntegrator | Pass | 0.131578947 | 0.131578947 | 2.77555756E-17 | 2.10942375E-16 | 1E-09 |
| E01-hydronom_uav_quad_ref | LiveCoreIntegrator | Pass | 1.5625 | 1.5625 | 0 | 0 | 1E-09 |
| E01-hydronom_vtol_demirag_2026 | LiveCoreIntegrator | Pass | 0.588235294 | 0.588235294 | 3.33066907E-16 | 5.66213743E-16 | 1E-09 |
| E01-hydronom_sailboat_yelkin_2026 | LiveCoreIntegrator | Pass | 0.119047619 | 0.119047619 | 4.16333634E-17 | 3.49720253E-16 | 1E-09 |

Ölçülmeyen değerler `unmeasured` yazılır. Beklenen değer 0 ise bağıl hata `n/a`dır.
