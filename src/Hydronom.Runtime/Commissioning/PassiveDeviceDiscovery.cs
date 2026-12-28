using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Contracts;

namespace Hydronom.Runtime.Commissioning;

public enum EndpointTransportKind { Usb, Serial, Network, Virtual }
public enum DeviceRuntimeMode { Unknown, Bootloader, HydRustRunning }

public enum DiscoveryMatchStatus
{
    RecognizedUnique,
    RecognizedMultiPathDeduplicated,
    AmbiguousTwinWithoutSerial,
    UnknownEndpointReadOnly,
    PermissionDenied
}

public sealed record RawEndpointObservation(
    string TransportPath,
    EndpointTransportKind TransportKind,
    bool PermissionGranted,
    DeviceRuntimeMode Mode,
    string? HardwareSerial,
    string? BoardId,
    string? BoardRevision,
    string? FirmwareDigestSha256,
    string? ErrorDetail = null);

public sealed record DiscoveredDeviceRecord(
    string StableIdentityKey,
    DiscoveryMatchStatus MatchStatus,
    DeviceRuntimeMode Mode,
    string? BoardId,
    string? BoardRevision,
    string? HardwareSerial,
    string? FirmwareDigestSha256,
    IReadOnlyList<string> ObservedPaths,
    bool AutomaticWritePermitted,
    TargetSupportLevel SupportLevel,
    string DiagnosticNote);

public interface IPassiveEndpointProbe
{
    IReadOnlyList<RawEndpointObservation> ScanReadOnly();
}

/// <summary>
/// HYD-AC-03: Passive, strictly read-only device discovery and stable identity matcher.
/// - Never grants write permission during passive scan.
/// - Never uses OS port names (COMx / /dev/ttyACMx) as persistent identity keys.
/// - Distinguishes Bootloader vs running HydRust endpoints.
/// - Deduplicates dual-path boards and explicitly flags serial-less twin boards as ambiguous.
/// </summary>
public sealed class PassiveDeviceDiscoveryService
{
    private readonly HardwareTargetCatalog _catalog;

    public PassiveDeviceDiscoveryService(HardwareTargetCatalog catalog)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    public IReadOnlyList<DiscoveredDeviceRecord> Discover(IEnumerable<RawEndpointObservation> observations)
    {
        ArgumentNullException.ThrowIfNull(observations);
        var list = observations.ToList();
        var results = new List<DiscoveredDeviceRecord>();

        // 1. Permission-denied endpoints reported honestly with zero write authority
        foreach (var denied in list.Where(o => !o.PermissionGranted))
        {
            results.Add(new DiscoveredDeviceRecord(
                StableIdentityKey: $"unreadable:{denied.TransportKind}:{denied.TransportPath}",
                MatchStatus: DiscoveryMatchStatus.PermissionDenied,
                Mode: DeviceRuntimeMode.Unknown,
                BoardId: null,
                BoardRevision: null,
                HardwareSerial: null,
                FirmwareDigestSha256: null,
                ObservedPaths: new[] { denied.TransportPath },
                AutomaticWritePermitted: false,
                SupportLevel: TargetSupportLevel.Unsupported,
                DiagnosticNote: denied.ErrorDetail ?? "ENDPOINT_PERMISSION_DENIED"));
        }

        var readable = list.Where(o => o.PermissionGranted).ToList();

        // 2. Group endpoints that carry a stable HardwareSerial (independent of OS port path!)
        var withSerial = readable
            .Where(o => !string.IsNullOrWhiteSpace(o.HardwareSerial))
            .GroupBy(o => o.HardwareSerial!.Trim(), StringComparer.OrdinalIgnoreCase);

        foreach (var group in withSerial)
        {
            var first = group.First();
            var paths = group.Select(g => g.TransportPath).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p).ToArray();
            var resolution = _catalog.Resolve(first.BoardId, first.BoardRevision);
            bool recognized = resolution.Status == TargetResolutionStatus.Resolved;

            var status = !recognized
                ? DiscoveryMatchStatus.UnknownEndpointReadOnly
                : (paths.Length > 1
                    ? DiscoveryMatchStatus.RecognizedMultiPathDeduplicated
                    : DiscoveryMatchStatus.RecognizedUnique);

            string stableKey = $"hwserial:{group.Key}|board:{first.BoardId ?? "unknown"}@{first.BoardRevision ?? "unknown"}";
            results.Add(new DiscoveredDeviceRecord(
                StableIdentityKey: stableKey,
                MatchStatus: status,
                Mode: first.Mode,
                BoardId: first.BoardId,
                BoardRevision: first.BoardRevision,
                HardwareSerial: group.Key,
                FirmwareDigestSha256: first.FirmwareDigestSha256,
                ObservedPaths: paths,
                AutomaticWritePermitted: false, // Passive scan NEVER creates write authority!
                SupportLevel: resolution.Entry?.SupportLevel ?? TargetSupportLevel.Unsupported,
                DiagnosticNote: paths.Length > 1
                    ? $"Deduplicated single physical board across {paths.Length} transport paths."
                    : (recognized ? "Recognized passive target (read-only)." : "Unknown target — automatic write forbidden.")));
        }

        // 3. Endpoints without HardwareSerial: if >1 share same (BoardId, Revision) -> explicit twin ambiguity!
        var noSerial = readable
            .Where(o => string.IsNullOrWhiteSpace(o.HardwareSerial))
            .GroupBy(o => (Board: o.BoardId?.Trim() ?? "", Rev: o.BoardRevision?.Trim() ?? ""));

        foreach (var group in noSerial)
        {
            var items = group.ToList();
            if (items.Count > 1 && !string.IsNullOrWhiteSpace(group.Key.Board))
            {
                results.Add(new DiscoveredDeviceRecord(
                    StableIdentityKey: $"ambiguous-noserial:{group.Key.Board}@{group.Key.Rev}",
                    MatchStatus: DiscoveryMatchStatus.AmbiguousTwinWithoutSerial,
                    Mode: items[0].Mode,
                    BoardId: group.Key.Board,
                    BoardRevision: group.Key.Rev,
                    HardwareSerial: null,
                    FirmwareDigestSha256: items[0].FirmwareDigestSha256,
                    ObservedPaths: items.Select(i => i.TransportPath).OrderBy(p => p).ToArray(),
                    AutomaticWritePermitted: false,
                    SupportLevel: TargetSupportLevel.Unsupported,
                    DiagnosticNote: $"Ambiguous twin boards without unique hardware serial ({items.Count} paths); operator disambiguation required."));
            }
            else
            {
                foreach (var item in items)
                {
                    var resolution = _catalog.Resolve(item.BoardId, item.BoardRevision);
                    bool known = resolution.Status == TargetResolutionStatus.Resolved;
                    results.Add(new DiscoveredDeviceRecord(
                        StableIdentityKey: known
                            ? $"noserial:{item.BoardId}@{item.BoardRevision}:{item.FirmwareDigestSha256 ?? "unidentified"}"
                            : $"unknown:{item.TransportKind}:{item.TransportPath}",
                        MatchStatus: DiscoveryMatchStatus.UnknownEndpointReadOnly,
                        Mode: item.Mode,
                        BoardId: item.BoardId,
                        BoardRevision: item.BoardRevision,
                        HardwareSerial: null,
                        FirmwareDigestSha256: item.FirmwareDigestSha256,
                        ObservedPaths: new[] { item.TransportPath },
                        AutomaticWritePermitted: false,
                        SupportLevel: resolution.Entry?.SupportLevel ?? TargetSupportLevel.Unsupported,
                        DiagnosticNote: "Missing hardware serial or unrecognized board — read-only inspection only."));
                }
            }
        }

        return results;
    }
}
