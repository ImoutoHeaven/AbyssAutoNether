#nullable enable

using System;
using System.Collections.Generic;

namespace AutoNether.Services;

// <summary>Selection-time route proof retained with the plan for audit and downstream binding.</summary>
internal sealed record NetherRouteSelectionEvidence
{
    public NetherRouteEncounterVector? SemanticVector { get; init; }
    public bool SemanticVectorKnown { get; init; }
    public string SemanticVectorUnknownReason { get; init; } = string.Empty;
    public NetherRouteSemanticTier SelectedSemanticTier { get; init; }
    public bool SafetyProjectionKnown { get; init; }
    public bool HardSafe { get; init; }
    public bool HpSafe { get; init; }
    public int TerminalWorstCaseErosion { get; init; }
    public int ProjectedErosionDelta { get; init; }
    public int ProjectedHpDelta { get; init; }
    public int ProcurementCommitmentCount { get; init; }
    public string TieBreakOrder { get; init; } = string.Empty;
    public IReadOnlyList<NetherRouteCandidateAudit> CandidateAudits { get; init; } =
        Array.Empty<NetherRouteCandidateAudit>();
}
