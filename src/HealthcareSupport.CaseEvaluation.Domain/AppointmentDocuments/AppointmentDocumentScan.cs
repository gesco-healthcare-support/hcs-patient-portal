using System;
using JetBrains.Annotations;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// One queued virus check of an uploaded file (2026-12-17, large uploads).
///
/// <para>WHY IT EXISTS. The scan used to run inside the upload request, before the file was
/// stored. That held the request for the whole scan, refused the upload outright whenever the
/// scanner was busy or restarting, and could not scale to large files. The request now holds the
/// file in the staging store, records this row, and returns. A background job scans the held file
/// and only a clean file reaches storage.</para>
///
/// <para>It carries the NEW file's details rather than writing them onto the document at once.
/// For a replacement, the document keeps its previous file until this check comes back clean, so a
/// blocked or lost replacement never leaves the row pointing at a file that was never stored.</para>
///
/// <para>The upload event's flags (<see cref="IsAdHoc"/>, <see cref="IsJointDeclaration"/>) are
/// copied here because the "document uploaded" notices are now sent when the check comes back
/// clean, not when the bytes arrive: nobody is told about a file they cannot open yet.</para>
/// </summary>
public class AppointmentDocumentScan : Entity<Guid>, IMultiTenant, IHasCreationTime
{
    public virtual Guid? TenantId { get; protected set; }

    public virtual Guid AppointmentDocumentId { get; protected set; }

    public virtual Guid AppointmentId { get; protected set; }

    /// <summary>Id of the held file in the staging store. Never a path.</summary>
    [NotNull]
    public virtual string StagedFileId { get; protected set; } = null!;

    /// <summary>The storage key the file gets once clean.</summary>
    [NotNull]
    public virtual string TargetBlobName { get; protected set; } = null!;

    [NotNull]
    public virtual string FileName { get; protected set; } = null!;

    public virtual string? ContentType { get; protected set; }

    public virtual long FileSize { get; protected set; }

    /// <summary>The uploader; null for the anonymous emailed-link upload.</summary>
    public virtual Guid? UploadedByUserId { get; protected set; }

    /// <summary>What the document becomes when clean: Accepted for a staff upload, Uploaded otherwise.</summary>
    public virtual DocumentStatus StatusWhenClean { get; protected set; }

    /// <summary>True when the file replaces the one the document already carries.</summary>
    public virtual bool IsReplacement { get; protected set; }

    /// <summary>
    /// For a replacement: the status of the STORED file the document names when this upload arrives,
    /// for its version record once the check is clean. The document shows Scanning (or Quarantined, or
    /// UploadLost) meanwhile, so its own status no longer says it. Null when the document names no
    /// stored file: a placeholder, or a first upload that never passed its check, which has no version.
    /// </summary>
    public virtual DocumentStatus? ReplacedFileStatus { get; protected set; }

    public virtual bool IsAdHoc { get; protected set; }

    public virtual bool IsJointDeclaration { get; protected set; }

    public virtual DocumentScanState State { get; protected set; } = DocumentScanState.Queued;

    /// <summary>The signature clamd named, for an Infected or TooComplex result.</summary>
    public virtual string? Signature { get; protected set; }

    public virtual int Attempts { get; protected set; }

    public virtual DateTime? LastAttemptAt { get; protected set; }

    /// <summary>
    /// Attempts in which clamd was reached but gave no verdict in time. Grows the next attempt's budget, and at
    /// <see cref="DocumentScanConsts.MaxScanTimeouts"/> the file is quarantined as too complex to check. An attempt
    /// that could not reach clamd at all is not counted.
    /// </summary>
    public virtual int ScanTimeouts { get; protected set; }

    public virtual DateTime? CompletedAt { get; protected set; }

    /// <summary>When the "still checking after an hour" technical alert went out, so it goes out once.</summary>
    public virtual DateTime? StuckAlertedAt { get; protected set; }

    public virtual DateTime CreationTime { get; protected set; }

    protected AppointmentDocumentScan()
    {
    }

    public AppointmentDocumentScan(
        Guid id,
        Guid? tenantId,
        Guid appointmentDocumentId,
        Guid appointmentId,
        string stagedFileId,
        string targetBlobName,
        string fileName,
        string? contentType,
        long fileSize,
        Guid? uploadedByUserId,
        DocumentStatus statusWhenClean,
        bool isReplacement,
        bool isAdHoc,
        bool isJointDeclaration,
        DocumentStatus? replacedFileStatus = null)
        : base(id)
    {
        if (statusWhenClean != DocumentStatus.Accepted && statusWhenClean != DocumentStatus.Uploaded)
        {
            throw new ArgumentOutOfRangeException(nameof(statusWhenClean), statusWhenClean,
                "A clean file becomes Accepted (staff) or Uploaded (for review).");
        }

        TenantId = tenantId;
        AppointmentDocumentId = appointmentDocumentId;
        AppointmentId = appointmentId;
        StagedFileId = Check.NotNullOrWhiteSpace(stagedFileId, nameof(stagedFileId), DocumentScanConsts.StagedFileIdMaxLength);
        TargetBlobName = Check.NotNullOrWhiteSpace(targetBlobName, nameof(targetBlobName), AppointmentDocumentConsts.BlobNameMaxLength);
        FileName = Check.NotNullOrWhiteSpace(fileName, nameof(fileName), AppointmentDocumentConsts.FileNameMaxLength);
        ContentType = contentType;
        FileSize = fileSize;
        UploadedByUserId = uploadedByUserId;
        StatusWhenClean = statusWhenClean;
        IsReplacement = isReplacement;
        IsAdHoc = isAdHoc;
        IsJointDeclaration = isJointDeclaration;
        ReplacedFileStatus = isReplacement ? replacedFileStatus : null;
    }

    public bool IsFinished => State != DocumentScanState.Queued;

    public void RecordAttempt(DateTime at)
    {
        Attempts++;
        LastAttemptAt = at;
    }

    /// <summary>Counts an attempt that ran out of time; true when the file has now used every attempt it gets.</summary>
    public bool RecordScanTimeout()
    {
        ScanTimeouts++;
        return ScanTimeouts >= DocumentScanConsts.MaxScanTimeouts;
    }

    public void MarkClean(DateTime at) => Finish(DocumentScanState.Clean, null, at);

    public void MarkInfected(string signature, DateTime at) =>
        Finish(DocumentScanState.Infected, Truncate(signature), at);

    public void MarkTooComplex(string signature, DateTime at) =>
        Finish(DocumentScanState.TooComplex, Truncate(signature), at);

    public void MarkLost(DateTime at) => Finish(DocumentScanState.Lost, null, at);

    public void MarkSuperseded(DateTime at) => Finish(DocumentScanState.Superseded, null, at);

    public void MarkStuckAlerted(DateTime at) => StuckAlertedAt = at;

    private void Finish(DocumentScanState state, string? signature, DateTime at)
    {
        if (IsFinished)
        {
            throw new InvalidOperationException($"Scan {Id} already finished as {State}.");
        }

        State = state;
        Signature = signature;
        CompletedAt = at;
    }

    private static string? Truncate(string? value) =>
        value is { Length: > DocumentScanConsts.SignatureMaxLength }
            ? value[..DocumentScanConsts.SignatureMaxLength]
            : value;
}
