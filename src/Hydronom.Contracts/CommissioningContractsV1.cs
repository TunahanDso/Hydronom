using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace Hydronom.Contracts;

/// <summary>
/// Epistemic source classification for all V2.2 Autonomous Commissioning records.
/// Hardware-reported, user-declared, measured, estimated, and unknown data MUST NEVER be conflated.
/// </summary>
public enum EvidenceProvenanceKind : byte
{
    HardwareReported = 1,
    UserDeclared = 2,
    Measured = 3,
    Estimated = 4,
    Unknown = 5
}

public enum CommissioningPhase
{
    Discovery = 0,
    Binding = 1,
    ProvisioningPlan = 2,
    VerifiedLink = 3,
    PassiveMeasurement = 4,
    ExperimentProposal = 5,
    AuthorizedExperiment = 6,
    Evaluation = 7,
    ShadowModel = 8,
    ReleaseDecision = 9,
    Aborted = 10,
    Completed = 11
}

public enum TargetSupportLevel
{
    Unsupported = 0,
    Experimental = 1,
    Supported = 2,
    VerifiedReference = 3
}

public enum ComponentHealthCodeV1 : byte
{
    Unknown = 0,
    Healthy = 1,
    Degraded = 2,
    Faulted = 3,
    NoResponse = 4
}

public enum MotorPresenceEvidenceV1
{
    NotApplicable = 0,
    UnverifiedChannelOnly = 1,
    ConfirmedByCurrentOrMotion = 2,
    UnknownSilent = 3
}

public sealed record CommissioningTransitionRecordV1(
    int SchemaVersion,
    string SessionId,
    string CorrelationId,
    string RequestDigestSha256,
    CommissioningPhase FromPhase,
    CommissioningPhase ToPhase,
    string ReasonCode,
    DateTimeOffset UtcTimestamp,
    double MonotonicSeconds,
    double? SimTimeSeconds,
    string TimeDomain,
    string VehicleId,
    string BoardId,
    string ProfileDigestSha256,
    string FirmwareDigestSha256);

public sealed record DeviceManifestV1(
    int SchemaVersion,
    string BoardId,
    string Revision,
    string McuFamily,
    string FirmwareDigestSha256,
    string BootMode,
    long FlashBytes,
    long RamBytes,
    IReadOnlyList<string> Capabilities,
    IReadOnlyDictionary<string, string> PinFunctions,
    IReadOnlyDictionary<string, double> ResourceLimits,
    TargetSupportLevel SupportLevel);

public sealed record ComponentEvidenceV1(
    int SchemaVersion,
    string ComponentId,
    string Kind,
    string Bus,
    string Address,
    string? FrameId,
    string Unit,
    DateTimeOffset ObservedAtUtc,
    EvidenceProvenanceKind Provenance,
    double? Uncertainty,
    double? ValidMin,
    double? ValidMax,
    ComponentHealthCodeV1 Health,
    MotorPresenceEvidenceV1 MotorEvidence,
    string? UnknownReason = null,
    Vector3SiV1? MountingPositionM = null,
    Vector3SiV1? MountingAxisDirection = null);

public sealed record ExperimentPlanV1(
    int SchemaVersion,
    string SessionId,
    string ExperimentId,
    string VehicleId,
    string ProfileHashSha256,
    string ModelHashSha256,
    string Objective,
    IReadOnlyList<string> Prerequisites,
    double MaxDurationSeconds,
    double MaxEnergyWh,
    DateTimeOffset ExpiresAtUtc,
    IReadOnlyList<string> StopReasons,
    double ExpectedInformationGain);

public sealed record ExperimentResultV1(
    int SchemaVersion,
    string CorrelationId,
    string ExperimentId,
    DateTimeOffset? AcceptedAtUtc,
    DateTimeOffset? AppliedAtUtc,
    IReadOnlyList<string> MeasurementRefs,
    string TimeDomain,
    string? VetoReason,
    double ActualDurationSeconds,
    double ActualEnergyWh,
    bool MotionPhysicallyObserved);

public sealed record ParameterEstimateV1(
    int SchemaVersion,
    string ParameterName,
    double? Value,
    double? LowerBound,
    double? UpperBound,
    string Unit,
    string Method,
    string DataDigestSha256,
    bool Identifiable,
    string ValidOperatingEnvelope,
    EvidenceProvenanceKind Provenance,
    string? UnidentifiableReason = null);

public sealed record ModelDecisionV1(
    int SchemaVersion,
    string BaseModelHashSha256,
    string CandidateModelHashSha256,
    IReadOnlyList<string> ValidationRunIds,
    IReadOnlyDictionary<string, double> MetricDiff,
    string Authority,
    string Decision,
    string RollbackModelHashSha256,
    DateTimeOffset DecidedAtUtc);

/// <summary>
/// HYD-AC-05: Binary HR/2 capability page mirroring <c>hydrust_core::capability_page::CapabilityPage</c> byte-for-byte.
/// </summary>
public readonly record struct HydroLinkCapabilityComponentEntryV2(
    ushort ComponentId,
    byte KindCode,
    byte BusCode,
    EvidenceProvenanceKind Provenance,
    ComponentHealthCodeV1 Health,
    byte UnitCode,
    byte AxisMask,
    ushort RateHzX10,
    ushort PermissionMask,
    uint Flags,
    uint Reserved)
{
    public const int WireLength = 20;

    public int Encode(Span<byte> dest)
    {
        if (dest.Length < WireLength || ComponentId == 0)
            throw new ArgumentException("Invalid capability entry or destination span.");
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(0, 2), ComponentId);
        dest[2] = KindCode;
        dest[3] = BusCode;
        dest[4] = (byte)Provenance;
        dest[5] = (byte)Health;
        dest[6] = UnitCode;
        dest[7] = AxisMask;
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(8, 2), RateHzX10);
        BinaryPrimitives.WriteUInt16LittleEndian(dest.Slice(10, 2), PermissionMask);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(12, 4), Flags);
        BinaryPrimitives.WriteUInt32LittleEndian(dest.Slice(16, 4), Reserved);
        return WireLength;
    }

    public static bool TryDecode(ReadOnlySpan<byte> src, out HydroLinkCapabilityComponentEntryV2 entry)
    {
        entry = default;
        if (src.Length < WireLength) return false;
        ushort id = BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(0, 2));
        if (id == 0) return false;
        byte prov = src[4];
        byte health = src[5];
        if (prov < 1 || prov > 5 || health > 4) return false;
        entry = new HydroLinkCapabilityComponentEntryV2(
            ComponentId: id,
            KindCode: src[2],
            BusCode: src[3],
            Provenance: (EvidenceProvenanceKind)prov,
            Health: (ComponentHealthCodeV1)health,
            UnitCode: src[6],
            AxisMask: src[7],
            RateHzX10: BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(8, 2)),
            PermissionMask: BinaryPrimitives.ReadUInt16LittleEndian(src.Slice(10, 2)),
            Flags: BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(12, 4)),
            Reserved: BinaryPrimitives.ReadUInt32LittleEndian(src.Slice(16, 4)));
        return true;
    }
}

public sealed record HydroLinkCapabilityPageV2(
    byte SchemaVersion,
    byte PageIndex,
    byte TotalPages,
    ulong SupportedFeaturesMask,
    ulong ReadyFeaturesMask,
    IReadOnlyList<HydroLinkCapabilityComponentEntryV2> Entries)
{
    public const byte CurrentSchemaVersion = 1;
    public const int MaxPages = 8;
    public const int MaxEntriesPerPage = 4;
    public const int HeaderWireLength = 20;
    public const int MaxWireLength = HeaderWireLength + MaxEntriesPerPage * HydroLinkCapabilityComponentEntryV2.WireLength;

    public bool IsValid()
    {
        if (SchemaVersion != CurrentSchemaVersion) return false;
        if (TotalPages == 0 || TotalPages > MaxPages || PageIndex >= TotalPages) return false;
        if (Entries is null || Entries.Count > MaxEntriesPerPage) return false;
        if ((ReadyFeaturesMask & ~SupportedFeaturesMask) != 0) return false;
        return Entries.All(e => e.ComponentId != 0);
    }

    public int Encode(Span<byte> dest)
    {
        if (!IsValid())
            throw new InvalidOperationException("Cannot encode invalid HydroLinkCapabilityPageV2.");
        int totalLen = HeaderWireLength + Entries.Count * HydroLinkCapabilityComponentEntryV2.WireLength;
        if (dest.Length < totalLen)
            throw new ArgumentException("Destination buffer too small.", nameof(dest));

        dest[0] = SchemaVersion;
        dest[1] = PageIndex;
        dest[2] = TotalPages;
        dest[3] = (byte)Entries.Count;
        BinaryPrimitives.WriteUInt64LittleEndian(dest.Slice(4, 8), SupportedFeaturesMask);
        BinaryPrimitives.WriteUInt64LittleEndian(dest.Slice(12, 8), ReadyFeaturesMask);
        for (int i = 0; i < Entries.Count; i++)
        {
            Entries[i].Encode(dest.Slice(HeaderWireLength + i * HydroLinkCapabilityComponentEntryV2.WireLength, HydroLinkCapabilityComponentEntryV2.WireLength));
        }
        return totalLen;
    }

    public static bool TryDecode(ReadOnlySpan<byte> src, out HydroLinkCapabilityPageV2? page)
    {
        page = null;
        if (src.Length < HeaderWireLength || src.Length > MaxWireLength) return false;
        byte schema = src[0];
        byte pageIndex = src[1];
        byte totalPages = src[2];
        byte count = src[3];
        int expectedLen = HeaderWireLength + count * HydroLinkCapabilityComponentEntryV2.WireLength;
        if (count > MaxEntriesPerPage || src.Length != expectedLen) return false;

        ulong supported = BinaryPrimitives.ReadUInt64LittleEndian(src.Slice(4, 8));
        ulong ready = BinaryPrimitives.ReadUInt64LittleEndian(src.Slice(12, 8));
        var entries = new HydroLinkCapabilityComponentEntryV2[count];
        for (int i = 0; i < count; i++)
        {
            if (!HydroLinkCapabilityComponentEntryV2.TryDecode(
                src.Slice(HeaderWireLength + i * HydroLinkCapabilityComponentEntryV2.WireLength, HydroLinkCapabilityComponentEntryV2.WireLength),
                out entries[i]))
            {
                return false;
            }
        }

        var candidate = new HydroLinkCapabilityPageV2(schema, pageIndex, totalPages, supported, ready, entries);
        if (!candidate.IsValid()) return false;
        page = candidate;
        return true;
    }
}

public enum CapabilityPageIngestResult
{
    AcceptedIncomplete,
    AcceptedComplete,
    DuplicateIgnored,
    RejectedConflictingPage,
    RejectedInvalidPage
}

public sealed class HydroLinkCapabilityPageAssemblerV2
{
    private byte _expectedTotalPages;
    private byte _receivedMask;
    private ulong _supportedMask;
    private ulong _readyMask;
    private readonly HydroLinkCapabilityPageV2?[] _pages = new HydroLinkCapabilityPageV2?[HydroLinkCapabilityPageV2.MaxPages];

    public bool IsComplete
    {
        get
        {
            if (_expectedTotalPages == 0) return false;
            byte fullMask = _expectedTotalPages == 8 ? (byte)0xFF : (byte)((1 << _expectedTotalPages) - 1);
            return (_receivedMask & fullMask) == fullMask;
        }
    }

    public ulong SupportedFeatures => _supportedMask;
    public ulong ReadyFeaturesForPeer(ulong peerKnownMask) => IsComplete ? (_readyMask & peerKnownMask) : 0UL;

    public IReadOnlyList<HydroLinkCapabilityComponentEntryV2> AllEntries =>
        IsComplete
            ? _pages.Where(p => p is not null).SelectMany(p => p!.Entries).ToArray()
            : Array.Empty<HydroLinkCapabilityComponentEntryV2>();

    public CapabilityPageIngestResult Ingest(HydroLinkCapabilityPageV2 page)
    {
        if (page is null || !page.IsValid())
            return CapabilityPageIngestResult.RejectedInvalidPage;

        if (_expectedTotalPages == 0)
        {
            _expectedTotalPages = page.TotalPages;
            _supportedMask = page.SupportedFeaturesMask;
            _readyMask = page.ReadyFeaturesMask;
        }
        else if (_expectedTotalPages != page.TotalPages ||
                 _supportedMask != page.SupportedFeaturesMask ||
                 _readyMask != page.ReadyFeaturesMask)
        {
            return CapabilityPageIngestResult.RejectedConflictingPage;
        }

        var existing = _pages[page.PageIndex];
        if (existing is not null)
        {
            bool same = existing.Entries.Count == page.Entries.Count &&
                        existing.Entries.SequenceEqual(page.Entries);
            return same
                ? CapabilityPageIngestResult.DuplicateIgnored
                : CapabilityPageIngestResult.RejectedConflictingPage;
        }

        _pages[page.PageIndex] = page;
        _receivedMask |= (byte)(1 << page.PageIndex);
        return IsComplete
            ? CapabilityPageIngestResult.AcceptedComplete
            : CapabilityPageIngestResult.AcceptedIncomplete;
    }
}
