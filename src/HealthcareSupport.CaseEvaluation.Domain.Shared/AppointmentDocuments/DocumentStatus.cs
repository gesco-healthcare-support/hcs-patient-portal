namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Per-document review state. Mirrors OLD's DocumentStatuses enum verbatim
/// for strict parity (Phase 1.7, 2026-05-01):
///   Uploaded=1 / Accepted=2 / Rejected=3 / Pending=4
/// OLD also has Deleted=5; NEW uses ABP's <c>ISoftDelete</c> filter for that
/// concern (acceptable framework deviation; row removal semantics match).
///
/// Internal users' uploads land directly as Accepted.
/// External users' uploads land as Uploaded pending office review.
/// Pending is the "queued, awaiting upload" state used when the office
/// auto-creates package-document rows on appointment approval.
/// Intake Staff / Staff Supervisor / IT Admin accept (-> Accepted) or
/// reject (-> Rejected with RejectionReason).
///
/// <para>2026-12-17, large uploads: the malware scan moved off the request into a background
/// queue, which needs three more states. The column is an int, so adding them is no schema
/// change, and the existing numbers never move.</para>
/// <list type="bullet">
///   <item><see cref="Scanning"/>: the file is held outside storage while the virus check runs.</item>
///   <item><see cref="Quarantined"/>: the check found a virus, or could not check the whole file.</item>
///   <item><see cref="UploadLost"/>: the held file was lost before its check finished (a disk fault).</item>
/// </list>
/// <para>None of the three can be downloaded, accepted or rejected, and none is ever sent to the
/// Case Tracker (<c>DocumentEntryMapper.IsFetchable</c> requires <see cref="Accepted"/>).</para>
/// </summary>
public enum DocumentStatus
{
    Uploaded = 1,
    Accepted = 2,
    Rejected = 3,
    Pending = 4,

    /// <summary>"Checking for viruses": received, held outside storage, scan queued or running.</summary>
    Scanning = 5,

    /// <summary>"Blocked": a virus was found, or the file was too complex to check fully. Its bytes never reach storage.</summary>
    Quarantined = 6,

    /// <summary>"Please upload again": the held file was lost before its check finished. Not a virus finding.</summary>
    UploadLost = 7,
}
