namespace Hydronom.Contracts;

/// <summary>A measurement that the state estimate rests on.</summary>
/// <param name="Part">Which part of the state it gives: position, velocity, heading or turn.</param>
/// <param name="Mode">Measured, Derived, Held or Unavailable.</param>
public sealed record CausalObservationV1(string Part, string Mode, string? SampleId, string? SensorId, double? CapturedS);
public sealed record CausalStateV1(long? Revision, double? AtS, double X, double Y, double Z, double YawDeg, double SpeedMps, double PositionStdM);
/// <param name="LocalReason">Set while the vehicle acts on its own, for example ENERGY_RETURN.</param>
/// <param name="TwinRisk">What the twin foresaw, whether or not it was allowed to act on it.</param>
public sealed record CausalDecisionV1(string Activity, string? LocalReason, string? TwinRisk, double? TwinPace, bool TwinActs);
public sealed record CausalTaskV1(string? Id, long Revision, string? Leg);
public sealed record CausalGuidanceV1(string Mode, string Reason, double? TargetX, double? TargetY, double SpeedMps);
/// <summary>Force in N and moment in Nm, in the axes of the hull.</summary>
public sealed record CausalWrenchV1(double Fx, double Fy, double Fz, double Tx, double Ty, double Tz);
/// <param name="Shares">Share of its order that each drive is believed to give. Null when the vehicle does not estimate it.</param>
public sealed record CausalAllocationV1(long Command, bool Succeeded, double[] ThrustsN, int SaturatedMask, int UnreachableAxesMask, double ElapsedUs, double[]? Shares);
/// <summary>What the vehicle measured of its own motion since the trace that <paramref name="Of"/> names, as the answer to the orders in between.</summary>
public sealed record CausalMotionV1(string Of, double Seconds, double SpeedChangeMps, double YawChangeDeg, double MovedM);

/// <summary>
/// One pass through the chain from the sensors to the drives, with the identity and the time of each link. Everything in it is what the vehicle itself knew.
/// The whole chain runs within one step, so <see cref="AtS"/> is the time of all links that have no time of their own.
/// </summary>
public sealed record FleetCausalTraceV1(string Id, long Tick, double AtS, CausalObservationV1[] Observations, CausalStateV1? State, CausalDecisionV1 Decision, CausalTaskV1 Task,
    CausalGuidanceV1 Guidance, CausalWrenchV1 Request, CausalWrenchV1 Limited, string[] Limits, CausalAllocationV1? Allocation, CausalWrenchV1 Output, CausalMotionV1? Motion);
