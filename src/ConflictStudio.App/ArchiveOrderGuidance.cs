using ConflictStudio.Core;

namespace ConflictStudio.App;

public static class ArchiveOrderGuidance
{
    public static string ActionLabel(ArchiveOrderEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (evidence.Kind != ArchiveOrderEvidenceKind.Unresolved)
        {
            if (evidence.UnlistedArchives.Length > 0) return "Review additions";
            return evidence.IgnoredEntries.Length > 0 && !evidence.PreserveInactiveArchives ? "Review cleanup" : "View load order";
        }
        if (evidence.IsRepairableLegacyOrder) return "Review repair draft";
        if (evidence.IncompleteArchiveLane != ArchiveOrderProblemLane.None) return "Show scan details";
        if (evidence.RedmodOrderUnreadable) return "Show repair steps";
        return evidence.ProblemLane switch
        {
            ArchiveOrderProblemLane.Redmod => "Show REDmod deployment steps",
            ArchiveOrderProblemLane.Combined => "Show repair steps",
            ArchiveOrderProblemLane.Legacy => "Show repair steps",
            _ => "Show scan details"
        };
    }

    internal static bool OpensPreparedOrder(ArchiveOrderEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        return evidence.IsRepairableLegacyOrder || evidence.Kind != ArchiveOrderEvidenceKind.Unresolved && (evidence.IgnoredEntries.Length > 0 && !evidence.PreserveInactiveArchives || evidence.UnlistedArchives.Length > 0);
    }

    internal static string BlockedTitle(ArchiveOrderEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (evidence.IncompleteArchiveLane != ArchiveOrderProblemLane.None) return "Archive scan input is incomplete";
        return evidence.ProblemLane switch
        {
            ArchiveOrderProblemLane.Legacy => "Legacy archive winners are blocked by one order problem",
            ArchiveOrderProblemLane.Redmod => "REDmod winners are blocked by one order problem",
            ArchiveOrderProblemLane.Combined => "Archive winners are blocked by two order problems",
            _ => "Archive order could not be verified"
        };
    }

    internal static string MaintenanceTitle(ArchiveOrderEvidence evidence)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        if (evidence.UnlistedArchives.Length > 0) return evidence.UnlistedArchives.Length == 1 ? "1 archive is not in your saved order" : $"{evidence.UnlistedArchives.Length} archives are not in your saved order";
        if (evidence.PreserveInactiveArchives) return "Order verified; inactive archive positions are kept";
        return "Order verified; inactive entries can be cleaned";
    }

    internal static string Summary(ArchiveOrderEvidence evidence, ModManagerKind managerKind)
        => Instruction(evidence, managerKind);

    public static string Instruction(ArchiveOrderEvidence evidence, ModManagerKind managerKind = ModManagerKind.Mo2)
        => ArchiveOrderRecovery.Instruction(evidence, managerKind);
}
