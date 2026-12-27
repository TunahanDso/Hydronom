using System;
using System.Collections.Generic;

namespace Hydronom.Core.Control
{
    /// <summary>
    /// Canonical execution modes for the Hydronom ecosystem (Master Roadmap V2 §04).
    /// A single Runtime process runs in exactly one execution mode per session.
    /// </summary>
    public enum HydronomExecutionMode
    {
        /// <summary>Truth is explicit and labelled; C# reference marine allocation adapter executes in-process.</summary>
        ReferenceSil = 0,

        /// <summary>Decision and control consume estimated state only; virtual comparison adapter executes.</summary>
        EstimatedSil = 1,

        /// <summary>Decision and control consume estimated state only; real HydRust Host executes over HydroLink.</summary>
        IntegratedSil = 2,

        /// <summary>Recorded event playback; actuation output is strictly disabled.</summary>
        Replay = 3,

        /// <summary>Shadow evaluation on copied observations; recommendations are logged only, output disabled.</summary>
        Shadow = 4,

        /// <summary>Hardware-in-the-loop bench with explicitly authorized HydRust target.</summary>
        Hil = 5,

        /// <summary>Physical vehicle field execution with authorized local HydRust target.</summary>
        Field = 6
    }

    /// <summary>
    /// Classification of the sole permitted actuation writer for a vehicle session.
    /// </summary>
    public enum ActuationWriterKind
    {
        None = 0,
        CSharpReferenceSimAdapter = 1,
        VirtualComparisonAdapter = 2,
        HydroLinkHydRustHost = 3,
        HydRustPhysicalTarget = 4
    }

    /// <summary>
    /// Immutable boundary policy governing state source, writer kind, and physical I/O authority for a mode.
    /// </summary>
    public sealed record ExecutionModePolicy(
        HydronomExecutionMode Mode,
        bool AllowsActuationOutput,
        bool AllowsPhysicalIo,
        bool AllowsTruthAsDecisionInput,
        ActuationWriterKind PermittedWriterKind,
        string Description);

    /// <summary>
    /// Authoritative Hydronom / HydroLink / HydRust execution boundary rules (HYD-B01).
    /// Enforces that:
    /// - No Sim, Replay, or Shadow mode can ever access physical I/O.
    /// - The C# ActuatorManager is strictly confined to ReferenceSil simulation.
    /// - Replay and Shadow modes cannot attach any actuation writer.
    /// - Hil and Field physical actuation belong exclusively to HydRust targets, never C# Runtime.
    /// </summary>
    public static class ExecutionBoundaryPolicy
    {
        private static readonly IReadOnlyDictionary<HydronomExecutionMode, ExecutionModePolicy> Policies =
            new Dictionary<HydronomExecutionMode, ExecutionModePolicy>
            {
                [HydronomExecutionMode.ReferenceSil] = new(
                    Mode: HydronomExecutionMode.ReferenceSil,
                    AllowsActuationOutput: true,
                    AllowsPhysicalIo: false,
                    AllowsTruthAsDecisionInput: true,
                    PermittedWriterKind: ActuationWriterKind.CSharpReferenceSimAdapter,
                    Description: "Reference SIL: labelled simulation truth with C# reference marine allocation adapter; zero physical I/O."),

                [HydronomExecutionMode.EstimatedSil] = new(
                    Mode: HydronomExecutionMode.EstimatedSil,
                    AllowsActuationOutput: true,
                    AllowsPhysicalIo: false,
                    AllowsTruthAsDecisionInput: false,
                    PermittedWriterKind: ActuationWriterKind.VirtualComparisonAdapter,
                    Description: "Estimated SIL: estimated state only with virtual comparison adapter; zero physical I/O."),

                [HydronomExecutionMode.IntegratedSil] = new(
                    Mode: HydronomExecutionMode.IntegratedSil,
                    AllowsActuationOutput: true,
                    AllowsPhysicalIo: false,
                    AllowsTruthAsDecisionInput: false,
                    PermittedWriterKind: ActuationWriterKind.HydroLinkHydRustHost,
                    Description: "Integrated SIL: estimated state only; execution through HydroLink and HydRust Host; zero physical I/O."),

                [HydronomExecutionMode.Replay] = new(
                    Mode: HydronomExecutionMode.Replay,
                    AllowsActuationOutput: false,
                    AllowsPhysicalIo: false,
                    AllowsTruthAsDecisionInput: false,
                    PermittedWriterKind: ActuationWriterKind.None,
                    Description: "Replay: recorded event playback with actuation output strictly disabled."),

                [HydronomExecutionMode.Shadow] = new(
                    Mode: HydronomExecutionMode.Shadow,
                    AllowsActuationOutput: false,
                    AllowsPhysicalIo: false,
                    AllowsTruthAsDecisionInput: false,
                    PermittedWriterKind: ActuationWriterKind.None,
                    Description: "Shadow: candidate observation evaluation with actuation output strictly disabled."),

                [HydronomExecutionMode.Hil] = new(
                    Mode: HydronomExecutionMode.Hil,
                    AllowsActuationOutput: true,
                    AllowsPhysicalIo: true,
                    AllowsTruthAsDecisionInput: false,
                    PermittedWriterKind: ActuationWriterKind.HydRustPhysicalTarget,
                    Description: "HIL: authorized HydRust bench target only; C# Runtime has zero direct physical I/O."),

                [HydronomExecutionMode.Field] = new(
                    Mode: HydronomExecutionMode.Field,
                    AllowsActuationOutput: true,
                    AllowsPhysicalIo: true,
                    AllowsTruthAsDecisionInput: false,
                    PermittedWriterKind: ActuationWriterKind.HydRustPhysicalTarget,
                    Description: "Field: authorized local HydRust target only; C# Runtime has zero direct physical I/O.")
            };

        public static ExecutionModePolicy GetPolicy(HydronomExecutionMode mode)
        {
            if (!Policies.TryGetValue(mode, out var policy))
                throw new ArgumentOutOfRangeException(nameof(mode), $"Unsupported Hydronom execution mode '{mode}'.");
            return policy;
        }

        public static void ValidateWriterRegistration(
            HydronomExecutionMode mode,
            ActuationWriterKind writerKind,
            bool accessesPhysicalIo)
        {
            var policy = GetPolicy(mode);

            if (!policy.AllowsActuationOutput)
            {
                throw new InvalidOperationException(
                    $"EXECUTION_BOUNDARY_VIOLATION: Execution mode '{mode}' forbids actuation writers (attempted '{writerKind}').");
            }

            if (accessesPhysicalIo && !policy.AllowsPhysicalIo)
            {
                throw new InvalidOperationException(
                    $"EXECUTION_BOUNDARY_VIOLATION: Physical I/O writer '{writerKind}' is strictly forbidden in execution mode '{mode}'.");
            }

            if (writerKind != policy.PermittedWriterKind)
            {
                throw new InvalidOperationException(
                    $"EXECUTION_BOUNDARY_VIOLATION: Writer kind '{writerKind}' is not permitted in execution mode '{mode}' (expected '{policy.PermittedWriterKind}').");
            }

            if (writerKind == ActuationWriterKind.CSharpReferenceSimAdapter && accessesPhysicalIo)
            {
                throw new InvalidOperationException(
                    "EXECUTION_BOUNDARY_VIOLATION: CSharpReferenceSimAdapter may never access physical I/O.");
            }
        }
    }
}
