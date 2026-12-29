# ORION — Fleet Integration and Endurance Lab

Independent acceptance lab for Operation Blue Horizon. It drives the real `Hydronom.FleetSim`, `Hydronom.Runtime` (`--fleet-node`) and `hydrust-host` processes through their existing command-line interfaces. Production sources are not modified.

The lab lives only under `verification/fleet-acceptance/`. It is not part of `Hydronom.sln`.

## What it measures

Fleet acceptance runner with 20 cases:

1. Three independent Runtime processes  
2. Three independent HydRust hosts  
3. Shared simulation clock  
4. Vehicle identity isolation  
5. Telemetry mixing prevention  
6. Mission transfer  
7. Observation source validation  
8. Communication delay  
9. Packet loss  
10. Vehicle disconnect  
11. Vehicle reconnect  
12. Mission ownership change  
13. Operation with a missing vehicle  
14. Minimum distance between vehicles  
15. Joint mission success  
16. Record and replay consistency  
17. Repeatability  
18. Process shutdown  
19. Accelerated simulation  
20. Correct classification of an unfinished operation  

The verdict is independent of FleetSim `TerminalStatus` and of the station `OperationOutcome`. Those claims are recorded beside the result. A claimed `MissionCompleted` that the site table does not confirm is a false completion (ORION-002, ORION-009).

Endurance agent durations: 15 min, 30 min, 1 h, 3 h, 8 h, 24 h. Long runs are not started by this package. Use the PowerShell tools when an operator asks for them.

Metrics: active mission time, idle time, task completion count, simulation time, wall time, CPU, RAM, GC, IPC latency, queue depth, telemetry loss, render performance, process count, worker faults. Unmeasured values are `not_measured`, never zero. Time after the mission ends and the vehicles stop is idle, not active mission time. Per-tick lists are bounded. Cumulative allocated bytes are not treated as memory.

## Build and run

```powershell
pwsh verification/fleet-acceptance/scripts/Build-FleetAcceptance.ps1
pwsh verification/fleet-acceptance/scripts/Run-FleetAcceptanceTests.ps1
pwsh verification/fleet-acceptance/scripts/Run-Pilot.ps1
pwsh verification/fleet-acceptance/scripts/Run-FleetAcceptance.ps1
```

Long experiment, one command, operator-started:

```powershell
pwsh verification/fleet-acceptance/scripts/Run-Endurance.ps1 -Duration 15min
pwsh verification/fleet-acceptance/scripts/Run-Endurance.ps1 -Duration 8h
pwsh verification/fleet-acceptance/scripts/Run-Endurance.ps1 -Duration 24h
```

CLI:

```text
dotnet verification/fleet-acceptance/Hydronom.FleetAcceptance/bin/Release/net8.0/Hydronom.FleetAcceptance.dll accept --out <folder>
dotnet ... judge <record-folder>
dotnet ... endurance --duration pilot --seconds 45 --out <folder>
```

## Records

Every experiment writes commit SHA, seed and configuration. Failed runs stay in the work folder. Large `frames.jsonl` / `messages.jsonl` files are not committed.

## Dependencies

| Package | Version | License |
|---|---|---|
| Microsoft.NET.Test.Sdk | 17.11.1 | MIT |
| xunit | 2.9.2 | Apache-2.0 |
| xunit.runner.visualstudio | 2.8.2 | Apache-2.0 |

No paid services. No physical hardware.
