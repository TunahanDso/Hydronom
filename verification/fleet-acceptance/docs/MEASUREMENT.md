# Endurance measurement notes

The old Runtime soak (`RuntimeOnly_UninterruptedSoakMeasurement`) kept one work-time sample per tick, treated `GC.GetTotalAllocatedBytes` as a headline number, and did not separate idle ticks from an armed mission.

This agent:

- keeps a fixed histogram and a 512-sample ring, not one entry per tick
- records heap / RSS samples and slopes; cumulative allocation is reported as not used for memory
- splits active mission time, idle time, and post-mission idle after vehicles stop
- writes `not_measured` when a field is absent (queue depth, render performance)
- records commit, seed and configuration for every run
- keeps failed runs

Supported wall durations: 900, 1800, 3600, 10800, 28800, 86400 seconds.
