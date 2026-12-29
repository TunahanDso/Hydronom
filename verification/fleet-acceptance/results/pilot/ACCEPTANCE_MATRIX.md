# Blue Horizon independent acceptance matrix (pilot)

| Case | Title | Independent status | Evidence |
|---|---|---|---|
| BH-01 | Three independent Runtime processes | Passed | Runtime PIDs: 4424, 4429, 4432 |
| BH-02 | Three independent HydRust hosts | Passed | HydRust PIDs: 4480, 4473, 4477; commands: 1752, 1748, 1772 |
| BH-03 | Shared simulation clock | Passed | frames=91 lastT=90 sim=90 |
| BH-04 | Vehicle identity isolation | Passed | node ids: bh-mavera, bh-demirag, bh-derun |
| BH-05 | Telemetry mixing prevention | Passed | each frame names three distinct vehicle ids with distinct poses |
| BH-06 | Mission transfer | Passed | candidate=True survey=True verify=True tasks=8 events=67 |
| BH-07 | Observation source validation | Passed | truthReads0=True estimateApart=True sourcesOk=True observationsSeen=True |
| BH-08 | Communication delay | Passed | rfMean=103.9 msgMean=148.8 |
| BH-09 | Packet loss | Passed | lost=61 delivered=286 |
| BH-10 | Vehicle disconnect | Passed | lostEvent=True outageEvent=True events=event:orion-rf-outage-mavera / lost:bh-mavera / reconnected:bh-mavera |
| BH-11 | Vehicle reconnect | Passed | mavera lost then reconnected after the radio outage |
| BH-12 | Mission ownership change | Passed | handover observed after owner loss |
| BH-13 | Operation with a missing vehicle | Passed | sim=90 othersOnline=True derunOffline=True lost=True |
| BH-14 | Minimum distance between vehicles | Passed | independentMinSeparationM=50.00 recorded=47.84 collisions=0 |
| BH-15 | Joint mission success | Passed | independent=MissionCompleted station=MissionCompleted fleetsim=MissionCompleted correct=10/10 failed= sim=3244.05 |
| BH-16 | Record and replay consistency | Passed | independent Stopped/Stopped fleetsimEvaluateExit=0 |
| BH-17 | Repeatability | Passed | distances A=192.1,25.5,60 B=192.1,25.5,60 sim 40/40 |
| BH-18 | Process shutdown | Passed | all Runtime and HydRust PIDs exited |
| BH-19 | Accelerated simulation | Passed | sim=90s wall=9.5s rtf=9.47 |
| BH-20 | Correct classification of an unfinished operation | Passed | independent=Stopped station=Running fleetsim=Stopped sim=25 incomplete=True |

Full mission independent verdict: MissionCompleted, 10/10 sites, seed 1, commit 76eb5d692d5d794e3d92e7c14729b7087f151bf8.
Station Outcome and FleetSim TerminalStatus were recorded and were not used as the gate.
