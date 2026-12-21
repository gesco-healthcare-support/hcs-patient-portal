using System;
using System.Collections.Generic;
using JetBrains.Annotations;
using Volo.Abp;
using Volo.Abp.Auditing;
using Volo.Abp.Domain.Entities;
using Volo.Abp.MultiTenancy;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// One chunked, resumable upload in progress (release 2, large uploads): a file of up to 2 GB that
/// arrives as 8 MiB chunks, straight onto the staging volume, never through api memory.
///
/// <para>WHAT IT CARRIES. Everything the upload needs at the end, decided and checked when the session
/// was CREATED (permission, party access, upload gate, extension, declared size, document name and type,
/// replace target), so the chunk requests do no per-document work and the last request cannot discover a
/// problem the first one could have reported.</para>
///
/// <para>THE FILE. It lives in the staging store as <see cref="StagedFileId"/>, created empty when the
/// session opens and written at offset. When the session completes the same file is handed to the virus-check
/// queue (<c>DocumentScanQueue.StageHeldFileAsync</c>); nothing is copied. The document row exists only
/// after complete, so a half-sent upload is never visible as a document.</para>
///
/// <para>WHO OWNS IT. A signed-in session belongs to <see cref="CreatedByUserId"/>; the emailed-link
/// (anonymous) session has no user and belongs to whoever holds the verification code of
/// <see cref="TargetDocumentId"/>, re-checked on every request. <see cref="ClientIp"/> is kept only to
/// count open anonymous sessions per address.</para>
/// </summary>
public class AppointmentDocumentUploadSession : Entity<Guid>, IMultiTenant, IHasCreationTime
{
    public virtual Guid? TenantId { get; protected set; }

    public virtual Guid AppointmentId { get; protected set; }

    /// <summary>The signed-in creator; null for the anonymous emailed-link upload.</summary>
    public virtual Guid? CreatedByUserId { get; protected set; }

    /// <summary>True for the emailed-link upload, which is identified by the document's verification code, not a user.</summary>
    public virtual bool IsAnonymous { get; protected set; }

    /// <summary>The address an anonymous session was opened from; null for a signed-in session.</summary>
    public virtual string? ClientIp { get; protected set; }

    /// <summary>
    /// The existing document this upload replaces (a rejected document, or the document behind an emailed
    /// link); null when the upload creates a new document at complete.
    /// </summary>
    public virtual Guid? TargetDocumentId { get; protected set; }

    [NotNull]
    public virtual string FileName { get; protected set; } = null!;

    /// <summary>Lower-case, with the dot, as <c>UploadFileTypes.ExtensionOf</c> reads it.</summary>
    [NotNull]
    public virtual string Extension { get; protected set; } = null!;

    public virtual long DeclaredSize { get; protected set; }

    /// <summary>For a new document: the name it is created with. Empty for a replacement.</summary>
    public virtual string? DocumentName { get; protected set; }

    public virtual Guid? AppointmentDocumentTypeId { get; protected set; }

    public virtual string? OtherDocumentTypeName { get; protected set; }

    public virtual bool IsPanelStrikeList { get; protected set; }

    public virtual int ChunkSize { get; protected set; }

    public virtual int TotalChunks { get; protected set; }

    /// <summary>One bit per chunk, bit 0 of byte 0 is chunk 0. Never longer than <see cref="UploadSessionConsts.ReceivedMapMaxBytes"/>.</summary>
    [NotNull]
    public virtual byte[] ReceivedChunkMap { get; protected set; } = Array.Empty<byte>();

    /// <summary>Id of the held file in the staging store. Never a path.</summary>
    [NotNull]
    public virtual string StagedFileId { get; protected set; } = null!;

    public virtual UploadSessionStatus Status { get; protected set; } = UploadSessionStatus.Open;

    /// <summary>
    /// The document this upload became (the new one, or the replaced one), set at complete. A second complete of the
    /// same session returns this document instead of making another.
    /// </summary>
    public virtual Guid? CompletedDocumentId { get; protected set; }

    public virtual DateTime CreationTime { get; protected set; }

    public virtual DateTime LastActivityAt { get; protected set; }

    /// <summary>The hard end of the session, 7 days after it opened, however active it is.</summary>
    public virtual DateTime ExpiresAt { get; protected set; }

    protected AppointmentDocumentUploadSession()
    {
    }

    public AppointmentDocumentUploadSession(
        Guid id,
        Guid? tenantId,
        Guid appointmentId,
        Guid? createdByUserId,
        bool isAnonymous,
        string? clientIp,
        Guid? targetDocumentId,
        string fileName,
        string extension,
        long declaredSize,
        string? documentName,
        Guid? appointmentDocumentTypeId,
        string? otherDocumentTypeName,
        bool isPanelStrikeList,
        string stagedFileId,
        DateTime now)
        : base(id)
    {
        if (declaredSize <= 0 || declaredSize > UploadSessionConsts.CeilingBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(declaredSize), declaredSize, "A session declares 1 byte up to the ceiling.");
        }

        TenantId = tenantId;
        AppointmentId = appointmentId;
        CreatedByUserId = createdByUserId;
        IsAnonymous = isAnonymous;
        ClientIp = clientIp is { Length: > UploadSessionConsts.ClientIpMaxLength }
            ? clientIp[..UploadSessionConsts.ClientIpMaxLength]
            : clientIp;
        TargetDocumentId = targetDocumentId;
        FileName = Check.NotNullOrWhiteSpace(fileName, nameof(fileName), AppointmentDocumentConsts.FileNameMaxLength);
        Extension = Check.NotNullOrWhiteSpace(extension, nameof(extension), 16);
        DeclaredSize = declaredSize;
        DocumentName = documentName;
        AppointmentDocumentTypeId = appointmentDocumentTypeId;
        OtherDocumentTypeName = otherDocumentTypeName;
        IsPanelStrikeList = isPanelStrikeList;
        ChunkSize = UploadSessionConsts.ChunkSizeBytes;
        TotalChunks = UploadSessionConsts.TotalChunks(declaredSize);
        ReceivedChunkMap = new byte[(TotalChunks + 7) / 8];
        StagedFileId = Check.NotNullOrWhiteSpace(stagedFileId, nameof(stagedFileId), DocumentScanConsts.StagedFileIdMaxLength);
        CreationTime = now;
        LastActivityAt = now;
        ExpiresAt = now + UploadSessionConsts.AbsoluteLife;
    }

    public virtual int ReceivedCount
    {
        get
        {
            var count = 0;
            for (var i = 0; i < TotalChunks; i++)
            {
                if (IsChunkReceived(i))
                {
                    count++;
                }
            }

            return count;
        }
    }

    public virtual bool IsChunkReceived(int index) =>
        index >= 0 && index < TotalChunks && (ReceivedChunkMap[index >> 3] & (1 << (index & 7))) != 0;

    /// <summary>Records chunk <paramref name="index"/> as received. Sending it again is harmless.</summary>
    public virtual void MarkChunkReceived(int index, DateTime now)
    {
        if (index < 0 || index >= TotalChunks)
        {
            throw new ArgumentOutOfRangeException(nameof(index), index, "No such chunk.");
        }

        // A new array, not an in-place edit, so EF sees the property as changed.
        var map = (byte[])ReceivedChunkMap.Clone();
        map[index >> 3] |= (byte)(1 << (index & 7));
        ReceivedChunkMap = map;
        LastActivityAt = now;
    }

    public virtual IReadOnlyList<int> ReceivedChunks()
    {
        var list = new List<int>();
        for (var i = 0; i < TotalChunks; i++)
        {
            if (IsChunkReceived(i))
            {
                list.Add(i);
            }
        }

        return list;
    }

    public virtual IReadOnlyList<int> MissingChunks()
    {
        var list = new List<int>();
        for (var i = 0; i < TotalChunks; i++)
        {
            if (!IsChunkReceived(i))
            {
                list.Add(i);
            }
        }

        return list;
    }

    public virtual bool IsComplete => ReceivedCount == TotalChunks;

    public virtual void Touch(DateTime now) => LastActivityAt = now;

    /// <summary>
    /// True once the session has been idle for <see cref="UploadSessionConsts.IdleExpiry"/> or has reached its
    /// absolute end. The comparisons are strict at the boundary on purpose: a session exactly 48 hours idle is expired.
    /// </summary>
    public virtual bool IsPastItsTime(DateTime now) =>
        now >= ExpiresAt || now - LastActivityAt >= UploadSessionConsts.IdleExpiry;

    public virtual void MarkCompleted(DateTime now, Guid documentId)
    {
        Finish(UploadSessionStatus.Completed, now);
        CompletedDocumentId = documentId;
    }

    public virtual void MarkAborted(DateTime now) => Finish(UploadSessionStatus.Aborted, now);

    public virtual void MarkExpired(DateTime now) => Finish(UploadSessionStatus.Expired, now);

    private void Finish(UploadSessionStatus status, DateTime now)
    {
        if (Status != UploadSessionStatus.Open)
        {
            throw new InvalidOperationException($"Upload session {Id} is already {Status}.");
        }

        Status = status;
        LastActivityAt = now;
    }
}
