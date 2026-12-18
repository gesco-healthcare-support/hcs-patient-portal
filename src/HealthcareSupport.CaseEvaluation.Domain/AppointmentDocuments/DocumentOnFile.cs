using System;
using System.Linq.Expressions;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// When a document counts as "on file" for a rule that needs one: the Panel QME strike list before
/// approval, and the AME joint declaration for its overdue flag and its reminder (2026-12-17).
/// </summary>
/// <remarks>
/// <para>NOT on file: <see cref="DocumentStatus.Rejected"/> (staff turned it down),
/// <see cref="DocumentStatus.Quarantined"/> (the virus check blocked it) and
/// <see cref="DocumentStatus.UploadLost"/> (the held file was lost before its check). None of them is a
/// file anyone can use, so counting one would suppress the overdue flag or the reminder, or approve a
/// Panel QME on a strike list that does not exist, and nobody would be told it is missing.</para>
/// <para>ON file, every other status, including <see cref="DocumentStatus.Scanning"/>: a file still
/// being checked has arrived. Staff booking a Panel QME upload the strike list and approve right after,
/// before the check finishes. If the check later blocks the file, the uploader and the office are
/// emailed and staff upload a replacement.</para>
/// <para>ONE rule for every such place, so they cannot drift apart. It is an expression so EF can
/// translate it inside each query.</para>
/// </remarks>
public static class DocumentOnFile
{
    /// <summary>True for a document whose file counts as on file. Translatable by EF.</summary>
    public static Expression<Func<AppointmentDocument, bool>> Predicate { get; } = d =>
        d.Status != DocumentStatus.Rejected
        && d.Status != DocumentStatus.Quarantined
        && d.Status != DocumentStatus.UploadLost;

    private static readonly Func<AppointmentDocument, bool> Compiled = Predicate.Compile();

    /// <summary>The same rule for a document already in memory.</summary>
    public static bool IsOnFile(AppointmentDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Compiled(document);
    }
}
