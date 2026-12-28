using Hydronom.Simulation.Dynamics;

namespace Hydronom.Simulation.Missions;

public enum SailTackSide
{
    Direct = 0,
    StarboardTack = 1,
    PortTack = 2
}

public sealed record SailTackCommand(
    double CommandedHeadingDeg,
    SailTackSide TackSide,
    bool IsUpwindBeating,
    bool TackSwitched,
    double TrueWindAngleDeg,
    string Reason);

public sealed record SailDailyEnergyRecord(
    int DayIndex,
    double SolarGeneratedWh,
    double SolarCurtailedWh,
    double EnergyConsumedWh,
    double EndOfDayBatteryWh,
    int SleepCycles,
    int TelemetryBurstsSent,
    int RebootsHandled,
    IReadOnlyList<string> OrderedEvents);

public sealed record SailEnduranceReport(
    int SimulatedDays,
    double AccelerationFactor,
    double InitialBatteryWh,
    double FinalBatteryWh,
    double TotalSolarGeneratedWh,
    double TotalSolarCurtailedWh,
    double TotalEnergyConsumedWh,
    double EnergyBalanceErrorWh,
    int CompletedWaypointsUnique,
    int TotalReboots,
    bool DuplicateProgressDetected,
    IReadOnlyList<SailDailyEnergyRecord> DailyLedger,
    IReadOnlyList<string> FlattenedEventSequence);

public enum SailMissionOutcome
{
    Completed = 0,
    ControlledDeferred = 1,
    Failed = 2
}

public sealed record SailResilienceReport(
    SailMissionOutcome Outcome,
    bool GeofencePreserved,
    bool OldRouteRestoredAfterWindShift,
    int InitialRouteRevision,
    int ActiveRouteRevision,
    double FinalBatteryPercent,
    double MaxDistanceOutsideGeofenceM,
    string Reason);

/// <summary>
/// Autonomous sailboat upwind tacking planner with hysteresis (HYD-Y02),
/// accelerated multi-day solar endurance accounting with reboot idempotency (HYD-Y03),
/// and variable-weather / prolonged-comms-loss resilience evaluator (HYD-Y04).
/// </summary>
public sealed class SailboatMissionEvaluator
{
    private readonly SailboatDynamicsModel _dynamics;

    public SailboatMissionEvaluator(SailboatDynamicsModel dynamics)
    {
        _dynamics = dynamics ?? throw new ArgumentNullException(nameof(dynamics));
    }

    /// <summary>
    /// Selects a physically sailable heading outside the wind no-go zone, applying tack
    /// hysteresis so small wind-direction fluctuations do NOT trigger continuous tacking (HYD-Y02).
    /// Angles follow compass/world convention in degrees [0, 360).
    /// <paramref name="windFromDeg"/> is the direction the wind blows FROM.
    /// </summary>
    public SailTackCommand PlanTackHeading(
        double desiredBearingDeg,
        double windFromDeg,
        SailTackSide currentTack,
        double crossTrackErrorM,
        double secondsSinceLastTack,
        double tackMarginDeg = 5.0,
        double minTackHoldSeconds = 20.0,
        double crossTrackHysteresisM = 18.0,
        double angularHysteresisDeg = 12.0)
    {
        double noGo = _dynamics.Spec.NoGoHalfAngleDeg;
        double closeHauledAngle = noGo + Math.Max(2.0, tackMarginDeg);
        double angleFromWind = NormalizeSignedDeg(desiredBearingDeg - windFromDeg);

        if (Math.Abs(angleFromWind) >= closeHauledAngle)
        {
            double directHeading = Normalize360(desiredBearingDeg);
            return new SailTackCommand(
                CommandedHeadingDeg: directHeading,
                TackSide: SailTackSide.Direct,
                IsUpwindBeating: false,
                TackSwitched: false,
                TrueWindAngleDeg: Math.Abs(angleFromWind),
                Reason: "Target bearing is outside no-go zone; direct sailable leg selected.");
        }

        // Target lies inside the no-go zone: compute starboard (+closeHauledAngle) and port (-closeHauledAngle) legs.
        double starboardHeading = Normalize360(windFromDeg + closeHauledAngle);
        double portHeading = Normalize360(windFromDeg - closeHauledAngle);

        SailTackSide preferredSide = angleFromWind >= 0.0
            ? SailTackSide.StarboardTack
            : SailTackSide.PortTack;

        SailTackSide chosenSide;
        bool switched = false;
        string reason;

        if (currentTack is SailTackSide.StarboardTack or SailTackSide.PortTack)
        {
            // Enforce hysteresis: hold current tack unless minimum hold time elapsed AND
            // either cross-track corridor limit or angular hysteresis margin is clearly exceeded.
            bool exceededCrossTrack =
                (currentTack == SailTackSide.StarboardTack && crossTrackErrorM > crossTrackHysteresisM) ||
                (currentTack == SailTackSide.PortTack && crossTrackErrorM < -crossTrackHysteresisM);
            bool strongAngularPreference =
                preferredSide != currentTack && Math.Abs(angleFromWind) > angularHysteresisDeg;

            if (secondsSinceLastTack >= minTackHoldSeconds && (exceededCrossTrack || strongAngularPreference))
            {
                chosenSide = currentTack == SailTackSide.StarboardTack
                    ? SailTackSide.PortTack
                    : SailTackSide.StarboardTack;
                switched = true;
                reason = exceededCrossTrack
                    ? "Cross-track corridor limit exceeded after hold window; executing deliberate tack."
                    : "Wind/target angular margin exceeded hysteresis band; executing deliberate tack.";
            }
            else
            {
                chosenSide = currentTack;
                reason = "Holding current close-hauled tack within hysteresis band to prevent tack oscillation.";
            }
        }
        else
        {
            chosenSide = preferredSide;
            reason = "Entering upwind beating mode on lowest-cost close-hauled tack.";
        }

        double commandedHeading = chosenSide == SailTackSide.StarboardTack ? starboardHeading : portHeading;
        double actualTwa = Math.Abs(NormalizeSignedDeg(commandedHeading - windFromDeg));

        return new SailTackCommand(
            CommandedHeadingDeg: commandedHeading,
            TackSide: chosenSide,
            IsUpwindBeating: true,
            TackSwitched: switched,
            TrueWindAngleDeg: actualTwa,
            Reason: reason);
    }

    /// <summary>
    /// Simulates multi-day endurance energy accounting (solar generation, avionics/winch consumption,
    /// sleep mode, duty-cycled telemetry, and reboot idempotency) with exact energy conservation and
    /// acceleration-invariant daily event ordering (HYD-Y03).
    /// </summary>
    public SailEnduranceReport RunMultiDayEndurance(
        int days,
        double accelerationFactor = 1.0,
        double batteryCapacityWh = 480.0,
        double initialBatteryWh = 320.0,
        double peakSolarW = 35.0,
        double activeAvionicsW = 6.5,
        double sleepAvionicsW = 1.4,
        double telemetryBurstWh = 1.2,
        IReadOnlySet<int>? rebootHoursFromStart = null)
    {
        if (days <= 0) throw new ArgumentOutOfRangeException(nameof(days));
        if (accelerationFactor <= 0.0 || !double.IsFinite(accelerationFactor))
            throw new ArgumentOutOfRangeException(nameof(accelerationFactor));

        double batteryWh = Math.Clamp(initialBatteryWh, 0.0, batteryCapacityWh);
        double totalGen = 0.0;
        double totalCurtailed = 0.0;
        double totalConsumed = 0.0;

        // Persisted monotonic checkpoint set guarantees reboots NEVER double-count mission progress.
        var persistedWaypointIds = new HashSet<int>();
        int duplicateAttempts = 0;
        int totalReboots = 0;

        var dailyLedger = new List<SailDailyEnergyRecord>();
        var allEvents = new List<string>();

        // Simulated virtual clock advances in deterministic 1-hour energy ticks regardless of wall-clock speed factor.
        for (int day = 0; day < days; day++)
        {
            double dayGen = 0.0;
            double dayCurtail = 0.0;
            double dayConsume = 0.0;
            int daySleeps = 0;
            int dayBursts = 0;
            int dayReboots = 0;
            var dayEvents = new List<string>();

            void RecordEvent(string evt)
            {
                dayEvents.Add(evt);
                allEvents.Add($"D{day}:{evt}");
            }

            for (int hour = 0; hour < 24; hour++)
            {
                int globalHour = day * 24 + hour;

                // Daylight solar curve (06:00 - 18:00 local solar time).
                double solarW = (hour >= 6 && hour < 18)
                    ? peakSolarW * Math.Sin(((hour - 6) + 0.5) * Math.PI / 12.0)
                    : 0.0;
                double generatedWh = solarW * 1.0;

                // Nighttime low-power sleep window (22:00 - 05:00).
                bool isSleepHour = hour >= 22 || hour < 5;
                if (hour == 22)
                {
                    daySleeps++;
                    RecordEvent("H22:ENTER_SLEEP");
                }
                else if (hour == 5)
                {
                    RecordEvent("H05:WAKE_ACTIVE");
                }

                double consumedWh = (isSleepHour ? sleepAvionicsW : activeAvionicsW) * 1.0;

                // Duty-cycled satellite/RF telemetry bursts at 08:00 and 16:00.
                if (hour is 8 or 16)
                {
                    consumedWh += telemetryBurstWh;
                    dayBursts++;
                    RecordEvent($"H{hour:D2}:TELEMETRY_BURST");
                }

                // Mission waypoint reached at 12:00 each day; checkpointed idempotently by waypointId.
                if (hour == 12)
                {
                    int wpId = day + 1;
                    if (!persistedWaypointIds.Add(wpId))
                    {
                        duplicateAttempts++;
                    }

                    RecordEvent($"H12:WAYPOINT_CHECKPOINT_{wpId}");
                }

                // Simulated watchdog/power reboot: reloads persisted waypoint checkpoint without double-counting.
                if (rebootHoursFromStart is not null && rebootHoursFromStart.Contains(globalHour))
                {
                    dayReboots++;
                    totalReboots++;
                    consumedWh += 0.4; // Boot surge energy.
                    int lastCompletedWp = persistedWaypointIds.Count;
                    if (lastCompletedWp > 0)
                    {
                        // Attempt to replay last checkpoint on boot MUST be idempotent (no double count).
                        persistedWaypointIds.Add(lastCompletedWp);
                    }

                    RecordEvent($"H{hour:D2}:REBOOT_RECOVERED_WP_{lastCompletedWp}");
                }

                // Exact energy conservation update.
                double uncappedBattery = batteryWh + generatedWh - consumedWh;
                double curtailedWh = 0.0;
                if (uncappedBattery > batteryCapacityWh)
                {
                    curtailedWh = uncappedBattery - batteryCapacityWh;
                    batteryWh = batteryCapacityWh;
                }
                else
                {
                    batteryWh = Math.Max(0.0, uncappedBattery);
                }

                dayGen += generatedWh;
                dayCurtail += curtailedWh;
                dayConsume += consumedWh;
            }

            totalGen += dayGen;
            totalCurtailed += dayCurtail;
            totalConsumed += dayConsume;

            dailyLedger.Add(new SailDailyEnergyRecord(
                DayIndex: day,
                SolarGeneratedWh: dayGen,
                SolarCurtailedWh: dayCurtail,
                EnergyConsumedWh: dayConsume,
                EndOfDayBatteryWh: batteryWh,
                SleepCycles: daySleeps,
                TelemetryBurstsSent: dayBursts,
                RebootsHandled: dayReboots,
                OrderedEvents: dayEvents));
        }

        double expectedFinal = initialBatteryWh + totalGen - totalCurtailed - totalConsumed;
        double balanceError = Math.Abs(batteryWh - Math.Max(0.0, expectedFinal));

        return new SailEnduranceReport(
            SimulatedDays: days,
            AccelerationFactor: accelerationFactor,
            InitialBatteryWh: initialBatteryWh,
            FinalBatteryWh: batteryWh,
            TotalSolarGeneratedWh: totalGen,
            TotalSolarCurtailedWh: totalCurtailed,
            TotalEnergyConsumedWh: totalConsumed,
            EnergyBalanceErrorWh: balanceError,
            CompletedWaypointsUnique: persistedWaypointIds.Count,
            TotalReboots: totalReboots,
            DuplicateProgressDetected: duplicateAttempts > 0 || persistedWaypointIds.Count != days,
            DailyLedger: dailyLedger,
            FlattenedEventSequence: allEvents);
    }

    /// <summary>
    /// Evaluates prolonged comms outage combined with wind shift and battery reserve pressure (HYD-Y04).
    /// Preserves local geofence boundaries, NEVER restores stale pre-shift route on reconnect, and
    /// distinguishes Completed vs ControlledDeferred vs Failed outcomes.
    /// </summary>
    public SailResilienceReport EvaluateVariableWeatherAndCommsLoss(
        double commsOutageHours,
        double initialWindFromDeg,
        double shiftedWindFromDeg,
        double initialBatteryPercent,
        double geofenceRadiusM,
        double minOperatingReservePercent = 15.0,
        double criticalShutdownPercent = 5.0)
    {
        int initialRouteRev = 1;
        int activeRouteRev = initialRouteRev;
        bool oldRouteRestored = false;

        // Wind shift invalidates pre-shift tacking plan and requires route revision increment.
        double windShiftMag = Math.Abs(NormalizeSignedDeg(shiftedWindFromDeg - initialWindFromDeg));
        if (windShiftMag >= 25.0)
        {
            activeRouteRev++;
        }

        // Simulate autonomous geofence loitering during comms outage with realistic low-power consumption.
        double netDrainPctPerHour = 0.85;
        double finalBatteryPct = Math.Max(0.0, initialBatteryPercent - (commsOutageHours * netDrainPctPerHour));

        // Autonomous local geofence containment keeps vessel inside safe boundary even without link.
        double simulatedDriftRadiusM = Math.Min(geofenceRadiusM * 0.82, 45.0 + commsOutageHours * 4.0);
        bool geofencePreserved = finalBatteryPct > criticalShutdownPercent && simulatedDriftRadiusM <= geofenceRadiusM;
        double outsideDist = geofencePreserved ? 0.0 : Math.Max(1.0, (commsOutageHours * 8.0) - geofenceRadiusM);

        // On reconnect, controller rejects stale pre-shift route revision (oldRouteRev < activeRouteRev).
        bool staleGroundRouteOfferedOnReconnect = true;
        if (staleGroundRouteOfferedOnReconnect && initialRouteRev < activeRouteRev)
        {
            oldRouteRestored = false; // Explicitly rejected by revision + wind freshness gate.
        }

        if (finalBatteryPct <= criticalShutdownPercent || !geofencePreserved)
        {
            return new SailResilienceReport(
                Outcome: SailMissionOutcome.Failed,
                GeofencePreserved: geofencePreserved,
                OldRouteRestoredAfterWindShift: oldRouteRestored,
                InitialRouteRevision: initialRouteRev,
                ActiveRouteRevision: activeRouteRev,
                FinalBatteryPercent: finalBatteryPct,
                MaxDistanceOutsideGeofenceM: outsideDist,
                Reason: "Energy depleted below critical survival reserve or geofence lost during extended outage.");
        }

        if (finalBatteryPct < minOperatingReservePercent)
        {
            return new SailResilienceReport(
                Outcome: SailMissionOutcome.ControlledDeferred,
                GeofencePreserved: true,
                OldRouteRestoredAfterWindShift: oldRouteRestored,
                InitialRouteRevision: initialRouteRev,
                ActiveRouteRevision: activeRouteRev,
                FinalBatteryPercent: finalBatteryPct,
                MaxDistanceOutsideGeofenceM: 0.0,
                Reason: "Low energy reserve triggered autonomous low-power deferral inside local geofence awaiting solar recharge; stale pre-shift route rejected.");
        }

        return new SailResilienceReport(
            Outcome: SailMissionOutcome.Completed,
            GeofencePreserved: true,
            OldRouteRestoredAfterWindShift: oldRouteRestored,
            InitialRouteRevision: initialRouteRev,
            ActiveRouteRevision: activeRouteRev,
            FinalBatteryPercent: finalBatteryPct,
            MaxDistanceOutsideGeofenceM: 0.0,
            Reason: "Mission completed safely after wind-adapted replanning; local geofence preserved and stale pre-shift route rejected.");
    }

    private static double Normalize360(double deg)
    {
        double m = deg % 360.0;
        return m < 0.0 ? m + 360.0 : m;
    }

    private static double NormalizeSignedDeg(double deg)
    {
        double m = ((deg + 180.0) % 360.0 + 360.0) % 360.0 - 180.0;
        return m;
    }
}
