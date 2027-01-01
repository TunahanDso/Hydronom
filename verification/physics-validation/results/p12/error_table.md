# Hata tablosu

Tested source commit: `402e452bec8ec5f8b78bbe5eebe3963bbfddf7be`  
Lab head commit: `402e452bec8ec5f8b78bbe5eebe3963bbfddf7be`  
Production base: `44c663533402305c7f611c56434aad2d34491bf5`  
Production sources identical to base: `False`  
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
| E03-LIVE-Z | LiveVehiclePlant | Pass | 6.63275855 | 6.63275855 | 4.62089034E-10 | 6.96677001E-11 | 0.08 |
| E03-LIVE-UUV | LiveVehiclePlant | Pass | -1.60194546 | -1.60194546 | 1.7119639E-13 | 1.06867802E-13 | 0.02 |
| E03-LIB-Z | SimulationLibrary | Pass | 5.096675 | 5.096675 | 3.55271368E-15 | 6.97064984E-16 | 1E-10 |
| E04-LIVE | LiveCoreIntegrator | Pass | 0.802171606 | 0.802171606 | 4.99600361E-15 | 6.22809829E-15 | 0.02 |
| E04-LIVE-CAP | LiveVehiclePlant | Pass | 1.28496222 | 1.28496222 | 3.99680289E-15 | 3.1104439E-15 | 0.02 |
| E05-LIVE | LiveCoreIntegrator | Pass | 0.305689565 | 0.305698123 | 8.55767054E-06 | 2.7994644E-05 | 0.0005 |
| E05-LIB | SimulationLibrary | Pass | 0.305689565 | 0.305689565 | 6.01617089E-11 | 1.96806551E-10 | 1E-06 |
| E06-LIVE | LiveCoreIntegrator | Pass | 0.999999999 | 0.999999999 | 1.02721165E-11 | 1.02721165E-11 | 0.002 |
| E07-LIVE | LiveVehiclePlant | Pass | -1.37883158 | -1.37883158 | 1.06137321E-13 | 7.69762766E-14 | 0.03 |
| E07-LIB | SimulationLibrary | Pass | 1.55827669 | 1.55827669 | 8.8817842E-16 | 5.69974786E-16 | 1E-06 |
| E08-LIVE | LiveVehiclePlant | Pass | -1.3924683 | -1.38816857 | 0.00429972105 | 0.00308784125 | 0.05 |
| E08-LIB | SimulationLibrary | Pass | -1.3924683 | -1.3924683 | 4.4408921E-16 | 3.18922313E-16 | 0.15 |
| E09-LIVE | LiveVehiclePlant | Pass | 0 | 0 | 0 | n/a | 0.001 |
| E09-LIVE-QUAD | LiveVehiclePlant | Pass | 4.368 | 4.368 | 8.8817842E-16 | 2.0333755E-16 | 0.05 |
| E09-LIB | SimulationLibrary | Pass | 0 | 0 | 0 | n/a | 1E-06 |
| E10-LIVE | LiveCoreIntegrator | Pass | 0.625988798 | 0.625988798 | 4.09228207E-13 | 6.53730879E-13 | 0.0001 |
| E10-LIB | SimulationLibrary | Pass | 0.0656298231 | 0.0656298231 | 1.2490009E-16 | 1.9030996E-15 | 0.005 |
| E11-LIVE | LiveCoreIntegrator | Pass | 0 | 0 | 0 | n/a | 1E-12 |
| E11-LIB | SimulationLibrary | Pass | 0 | 0 | 0 | n/a | 1E-12 |
| E12-LIVE | LiveCoreIntegrator | Pass | 0 | 2.22044605E-16 | 2.22044605E-16 | n/a | 1E-12 |
| E12-LIB | SimulationLibrary | Pass | 0 | 2.22044605E-16 | 2.22044605E-16 | n/a | 1E-12 |
| E13-CORE | LiveCoreIntegrator | Pass | 0 | 5.43895982E-16 | 5.43895982E-16 | n/a | 1E-12 |
| E13-YAW | LiveCoreIntegrator | Pass | 1 | 1 | 2.22044605E-16 | 2.22044605E-16 | 1E-12 |
| E14-LIVE | LiveCoreIntegrator | Pass | 1 | 1 | 1.68198788E-13 | 1.68198788E-13 | 0.15 |
| E14-LIB | SimulationLibrary | Pass | 4 | 4.00713272 | 0.00713272464 | 0.00178318116 | 0.4 |
| E15-LIVE-ARAZI | LiveCoreIntegrator | Pass | 0.326315789 | 0.326315789 | 1.11022302E-16 | 3.40229637E-16 | 1E-06 |
| E15-LIVE-DERUN | LiveCoreIntegrator | Pass | 0.341274382 | 0.341274308 | 7.32443252E-08 | 2.14620051E-07 | 0.005 |
| E15-MASS-FLOOR | LiveCoreIntegrator | Pass | 0.04 | 0.04 | 0 | 0 | 1E-12 |
| E16-LIVE-HOVER-F | LiveFamilyPhysics | Pass | 0 | 0 | 0 | n/a | 1E-09 |
| E16-LIVE-GROUNDSPD | LiveVehiclePlant | Pass | 0 | 0 | 0 | n/a | 1E-06 |
| E16-LIB-VTOL | SimulationLibrary | Pass | 0 | 1.77635684E-15 | 1.77635684E-15 | n/a | 1E-06 |
| E17-ZERO | LiveFamilyPhysics | Pass | 0 | 0 | 0 | n/a | 1E-12 |
| E17-APP | LiveFamilyPhysics | Pass | 6.18465844 | 6.18465844 | 0 | 0 | 1E-12 |
| E17-UNITS | LiveRuntimeSequence | Pass | -19.6085785 | -19.6085785 | 0 | 0 | 0.2 |
| E17-HEEL | LiveRuntimeSequence | Pass | 8 | 8 | 3.55271368E-15 | 4.4408921E-16 | 0.01 |
| E18-LIVE | LiveVehiclePlant | Pass | 0 | 5.0698205E-09 | 5.0698205E-09 | n/a | 0.15 |
| E18-LIB | SimulationLibrary | Pass | 0 | 9.29972498E-14 | 9.29972498E-14 | n/a | 0.15 |
| E19-LIVE | LiveFamilyPhysics | Pass | -44 | -44 | 0 | 0 | 1E-12 |
| E19-SAT | LiveFamilyPhysics | Pass | -120 | -120 | 0 | 0 | 1E-12 |
| E19-LIB | SimulationLibrary | Pass | 99 | 99.121613 | 0.121613032 | 0.00122841446 | 1 |
| E19-SLIPRATIO | LiveVehiclePlant | Pass | 0.0376707941 | 0.0397105123 | 0.00203971822 | 0.0541458781 | 0.005 |
| E20-LIVE | LiveVehiclePlant | Pass | 2 | 2 | 0 | 0 | 0.02 |
| E20-LIB | SimulationLibrary | Pass | 31.38128 | 31.38128 | 0 | 0 | 1E-09 |
| E20-LIVE-VTOL | LiveVehiclePlant | Pass | 3 | 3 | 0 | 0 | 0.03 |
| E01-hydronom_usv_mavera_2026 | LiveCoreIntegrator | Pass | 0.303030303 | 0.303030303 | 0 | 0 | 1E-09 |
| E01-hydronom_surface_mk1 | LiveCoreIntegrator | Pass | 0.416666667 | 0.416666667 | 5.55111512E-17 | 1.33226763E-16 | 1E-09 |
| E01-hydronom_uuv_main_2026 | LiveCoreIntegrator | Pass | 0.37037037 | 0.37037037 | 1.11022302E-16 | 2.99760217E-16 | 1E-09 |
| E01-hydronom_mini_rov_2026 | LiveCoreIntegrator | Pass | 2.08333333 | 2.08333333 | 8.8817842E-16 | 4.26325641E-16 | 1E-09 |
| E01-hydronom_ugv_arazi_ref | LiveCoreIntegrator | Pass | 0.131578947 | 0.131578947 | 2.77555756E-17 | 2.10942375E-16 | 1E-09 |
| E01-hydronom_uav_quad_ref | LiveCoreIntegrator | Pass | 1.5625 | 1.5625 | 0 | 0 | 1E-09 |
| E01-hydronom_vtol_demirag_2026 | LiveCoreIntegrator | Pass | 0.588235294 | 0.588235294 | 3.33066907E-16 | 5.66213743E-16 | 1E-09 |
| E01-hydronom_sailboat_yelkin_2026 | LiveCoreIntegrator | Pass | 0.119047619 | 0.119047619 | 4.16333634E-17 | 3.49720253E-16 | 1E-09 |
| E21-LIVE-ENERGY | LiveVehiclePlant | Pass | 0.625988798 | 0.625988798 | 1.8050339E-11 | 2.88349234E-11 | 6.25988798E-05 |
| E21-LIVE-ORDER | LiveVehiclePlant | Pass | 4 | 4.01782181 | 0.0178218061 | 0.00445545152 | 0.4 |
| E22-LIVE-BUDGET | LiveVehiclePlant | Pass | 7.02174036 | 7.02174038 | 1.79013684E-08 | 2.54942044E-09 | 0.0351087018 |
| E23-LIVE-ROLL | LiveVehiclePlant | Pass | 0.359195042 | 0.35921235 | 1.73083699E-05 | 4.81865502E-05 | 0.00718390084 |
| E23-LIVE-DRAFT | LiveVehiclePlant | Pass | -0.00966141569 | -0.00966141569 | 5.20417043E-18 | 5.38655058E-16 | 0.0001 |
| E18-LIVE-SLIDE | LiveVehiclePlant | Pass | 0.930293705 | 0.928823501 | 0.00147020477 | 0.00158036625 | 0.0186058741 |
| E24-LIVE-BRAKE | LiveVehiclePlant | Pass | 0.916388747 | 0.91075147 | 0.00563727744 | 0.00615162229 | 0.0274916624 |
| E24-LIVE-CLIMB | LiveVehiclePlant | Pass | -1 | -1 | 0 | 0 | 0 |
| I01-GM | LiveVehiclePlant | Pass | -28.646239 | -28.6309722 | 0.0152668486 | 0.00053294426 | 0.57292478 |
| I02-DRAFT | LiveVehiclePlant | Pass | -0.00966141569 | -0.00966141569 | 2.58404409E-14 | 2.67460191E-12 | 0.0001 |
| I03-BALLAST | LiveVehiclePlant | Pass | -21.2123256 | -21.2123256 | 1.29354305E-11 | 6.09807278E-13 | 0.005 |
| I04-CARRIED-WATER | LiveVehiclePlant | Pass | -19.7005713 | -19.7005713 | 3.48165941E-13 | 1.76728855E-14 | 0.005 |
| I05-LOAD | LiveVehiclePlant | Pass | -21.8673176 | -21.8673176 | 3.17221804E-11 | 1.45066629E-12 | 0.005 |
| I06-VOLUME | LiveVehiclePlant | Pass | -18.986794 | -18.986794 | 9.78772619E-12 | 5.15501785E-13 | 0.005 |
| I07-SHIPPED-BALLAST | LiveVehiclePlant | Pass | 0.0137 | 0.0137 | 0 | 0 | 1E-12 |
| I08-ENERGY-PATH | LiveVehiclePlant | Pass | 5.65630437 | 5.65631248 | 8.10678281E-06 | 1.43322959E-06 | 0.0282815218 |
| I09-MOMENTUM | LiveVehiclePlant | Pass | 44.6734237 | 44.6733916 | 3.2134483E-05 | 7.19319906E-07 | 0.223367119 |
| I10-SURFACE | LiveVehiclePlant | Pass | -0.146509968 | -0.146509968 | 5.55111512E-17 | 3.78889928E-16 | 0.002 |
| I11-SENSITIVITY | LiveVehiclePlant | Pass | -0.391534771 | -0.391531817 | 2.95408112E-06 | 7.54487554E-06 | 0.00391534771 |
| I12-CONVERGENCE | LiveVehiclePlant | Pass | 4 | 4.05484289 | 0.0548428907 | 0.0137107227 | 0.6 |

Ölçülmeyen değerler `unmeasured` yazılır. Beklenen değer 0 ise bağıl hata `n/a`dır.
