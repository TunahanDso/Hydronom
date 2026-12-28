using System;
using System.Collections.Generic;
using System.Linq;
using Hydronom.Contracts;

namespace Hydronom.Runtime.Commissioning;

public enum TargetResolutionStatus
{
    Resolved,
    NotFound,
    AmbiguousTarget,
    IncompleteOrInvalidManifest
}

public sealed record TargetCatalogEntry(
    string BoardId,
    string Revision,
    string McuFamily,
    string BootloaderProtocol,
    long FlashBytes,
    long RamBytes,
    long ClockHz,
    IReadOnlyList<string> Drivers,
    IReadOnlyDictionary<string, string> PinFunctions,
    IReadOnlyDictionary<string, double> ResourceBudget,
    TargetSupportLevel SupportLevel,
    bool HasRecoveryPath);

public sealed record TargetResolutionResult(
    TargetResolutionStatus Status,
    TargetCatalogEntry? Entry,
    bool CanGenerateWritePlan,
    IReadOnlyList<string> ValidationIssues);

/// <summary>
/// HYD-AC-02: Brand-agnostic, versioned hardware &amp; target catalog.
/// Resolves distinct board revisions independently even when sharing the same MCU family.
/// Rejects missing memory maps, pin function conflicts, or ambiguous targets (never emits a write plan).
/// </summary>
public sealed class HardwareTargetCatalog
{
    private readonly List<TargetCatalogEntry> _entries = new();

    public IReadOnlyList<TargetCatalogEntry> Entries => _entries;

    public IReadOnlyList<string> ValidateEntry(TargetCatalogEntry entry)
    {
        var issues = new List<string>();
        if (string.IsNullOrWhiteSpace(entry.BoardId)) issues.Add("MISSING_BOARD_ID");
        if (string.IsNullOrWhiteSpace(entry.Revision)) issues.Add("MISSING_BOARD_REVISION");
        if (string.IsNullOrWhiteSpace(entry.McuFamily)) issues.Add("MISSING_MCU_FAMILY");
        if (string.IsNullOrWhiteSpace(entry.BootloaderProtocol)) issues.Add("MISSING_BOOTLOADER_PROTOCOL");
        if (entry.FlashBytes <= 0) issues.Add("MISSING_OR_INVALID_FLASH_MEMORY_MAP");
        if (entry.RamBytes <= 0) issues.Add("MISSING_OR_INVALID_RAM_MEMORY_MAP");
        if (entry.ClockHz <= 0) issues.Add("INVALID_CLOCK_HZ");
        if (entry.PinFunctions is null || entry.PinFunctions.Count == 0)
        {
            issues.Add("MISSING_PIN_FUNCTIONS");
        }
        else
        {
            // Detect duplicate logical pin functions bound to conflicting physical pins or empty assignments
            foreach (var kv in entry.PinFunctions)
            {
                if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
                    issues.Add($"INVALID_PIN_MAPPING:{kv.Key}");
            }
            var duplicateFunctions = entry.PinFunctions
                .GroupBy(kv => kv.Value.Trim(), StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToArray();
            foreach (string dup in duplicateFunctions)
                issues.Add($"CONFLICTING_PIN_FUNCTION:{dup}");
        }

        return issues;
    }

    public bool TryRegister(TargetCatalogEntry entry, out IReadOnlyList<string> issues)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var list = ValidateEntry(entry).ToList();
        if (_entries.Any(e =>
            string.Equals(e.BoardId, entry.BoardId, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.Revision, entry.Revision, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add($"DUPLICATE_BOARD_REVISION:{entry.BoardId}@{entry.Revision}");
        }

        issues = list;
        if (list.Count > 0) return false;
        _entries.Add(entry);
        return true;
    }

    /// <summary>
    /// Resolves a target strictly by BoardId + Revision. Lookup by MCU alone is rejected when multiple
    /// distinct boards share the same MCU family!
    /// </summary>
    public TargetResolutionResult Resolve(string? boardId, string? revision, string? mcuFamily = null)
    {
        if (!string.IsNullOrWhiteSpace(boardId) && !string.IsNullOrWhiteSpace(revision))
        {
            var matches = _entries.Where(e =>
                string.Equals(e.BoardId, boardId.Trim(), StringComparison.OrdinalIgnoreCase) &&
                string.Equals(e.Revision, revision.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            if (matches.Count == 1)
            {
                var found = matches[0];
                var issues = ValidateEntry(found);
                bool canWrite = issues.Count == 0 && found.SupportLevel != TargetSupportLevel.Unsupported;
                return new TargetResolutionResult(
                    issues.Count == 0 ? TargetResolutionStatus.Resolved : TargetResolutionStatus.IncompleteOrInvalidManifest,
                    found,
                    canWrite,
                    issues);
            }

            if (matches.Count > 1)
            {
                return new TargetResolutionResult(
                    TargetResolutionStatus.AmbiguousTarget, null, false, new[] { "MULTIPLE_MATCHING_REVISIONS" });
            }

            return new TargetResolutionResult(
                TargetResolutionStatus.NotFound, null, false, new[] { $"UNKNOWN_BOARD_REVISION:{boardId}@{revision}" });
        }

        // If only MCU family was provided without exact BoardId + Revision, refuse write plan if ambiguous!
        if (!string.IsNullOrWhiteSpace(mcuFamily))
        {
            var mcuMatches = _entries.Where(e =>
                string.Equals(e.McuFamily, mcuFamily.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (mcuMatches.Count > 1)
            {
                return new TargetResolutionResult(
                    TargetResolutionStatus.AmbiguousTarget,
                    null,
                    CanGenerateWritePlan: false,
                    new[] { $"AMBIGUOUS_MCU_FAMILY:{mcuFamily} matches {mcuMatches.Count} distinct boards." });
            }
        }

        return new TargetResolutionResult(
            TargetResolutionStatus.AmbiguousTarget,
            null,
            CanGenerateWritePlan: false,
            new[] { "BOARD_ID_AND_REVISION_REQUIRED_FOR_WRITE_PLAN" });
    }

    public static HardwareTargetCatalog CreateDefaultCatalog()
    {
        var catalog = new HardwareTargetCatalog();
        catalog.TryRegister(new TargetCatalogEntry(
            BoardId: "ref-stm32h7-dev",
            Revision: "revA",
            McuFamily: "STM32H743",
            BootloaderProtocol: "DFU_V1",
            FlashBytes: 2 * 1024 * 1024,
            RamBytes: 1024 * 1024,
            ClockHz: 480_000_000,
            Drivers: new[] { "i2c", "spi", "canfd", "pwm", "uart" },
            PinFunctions: new Dictionary<string, string>
            {
                ["PB6"] = "I2C1_SCL",
                ["PB7"] = "I2C1_SDA",
                ["PA8"] = "TIM1_CH1_PWM",
                ["PA9"] = "TIM1_CH2_PWM"
            },
            ResourceBudget: new Dictionary<string, double> { ["maxStepUs"] = 2000, ["maxChannels"] = 8 },
            SupportLevel: TargetSupportLevel.VerifiedReference,
            HasRecoveryPath: true), out _);

        catalog.TryRegister(new TargetCatalogEntry(
            BoardId: "ref-stm32h7-carrier",
            Revision: "revB",
            McuFamily: "STM32H743",
            BootloaderProtocol: "SWD_BOOT_V1",
            FlashBytes: 2 * 1024 * 1024,
            RamBytes: 1024 * 1024,
            ClockHz: 480_000_000,
            Drivers: new[] { "i2c", "canfd", "pwm", "uart" },
            PinFunctions: new Dictionary<string, string>
            {
                ["PB8"] = "I2C1_SCL",
                ["PB9"] = "I2C1_SDA",
                ["PE9"] = "TIM1_CH1_PWM",
                ["PE11"] = "TIM1_CH2_PWM"
            },
            ResourceBudget: new Dictionary<string, double> { ["maxStepUs"] = 2000, ["maxChannels"] = 8 },
            SupportLevel: TargetSupportLevel.Supported,
            HasRecoveryPath: true), out _);

        catalog.TryRegister(new TargetCatalogEntry(
            BoardId: "virtual-hydrust-sil",
            Revision: "v1",
            McuFamily: "HOST_VIRTUAL_SIL",
            BootloaderProtocol: "VIRTUAL_BOOT_V1",
            FlashBytes: 4 * 1024 * 1024,
            RamBytes: 2 * 1024 * 1024,
            ClockHz: 1_000_000_000,
            Drivers: new[] { "virtual_imu", "virtual_gnss", "virtual_depth", "virtual_pwm", "hr2_stdio" },
            PinFunctions: new Dictionary<string, string>
            {
                ["VCH0"] = "VIRTUAL_ACT_0",
                ["VCH1"] = "VIRTUAL_ACT_1"
            },
            ResourceBudget: new Dictionary<string, double> { ["maxStepUs"] = 2000, ["maxChannels"] = 8 },
            SupportLevel: TargetSupportLevel.VerifiedReference,
            HasRecoveryPath: true), out _);

        return catalog;
    }
}
