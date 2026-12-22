using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.Permissions;
using HealthcareSupport.CaseEvaluation.Settings;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.Authorization;
using Volo.Abp.DependencyInjection;
using Volo.Abp.Domain.ChangeTracking;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.Settings;
using Volo.Abp.Uow;
using Volo.Abp.Validation;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Chunked, resumable upload of a document up to about 2 GB (release 2 of the large-uploads work).
///
/// <para>Kept in its own file of the same class as the single-request upload so it reuses that service's checks
/// (party access, upload gate, document-type resolution, the strike-list label, the type refusal texts) without
/// copying them. Nothing in the single-request methods was changed: the 10 MB route and its cap are exactly as they
/// were.</para>
///
/// <para>FLOW. <c>Create</c> makes every check once and opens a session with an empty held file in the staging store.
/// <c>UploadChunk</c> writes one 8 MiB chunk at its offset and records it in the session's bitmap. <c>Complete</c>
/// checks that every chunk arrived and the size is exact, type-checks the assembled file, and hands the SAME held
/// file to the virus-check queue: nothing is copied and no byte passes through api memory. The document row exists
/// only after complete.</para>
/// </summary>
[ExposeServices(typeof(IDocumentUploadSessionsAppService), IncludeDefaults = true)]
public partial class AppointmentDocumentsAppService : IDocumentUploadSessionsAppService
{
    private IRepository<AppointmentDocumentUploadSession, Guid> SessionRepository =>
        LazyServiceProvider.LazyGetRequiredService<IRepository<AppointmentDocumentUploadSession, Guid>>();

    private IUploadStagingStore StagingStore => LazyServiceProvider.LazyGetRequiredService<IUploadStagingStore>();

    private UploadSessionBackPressure BackPressure => LazyServiceProvider.LazyGetRequiredService<UploadSessionBackPressure>();

    private UploadSessionActivityGate ActivityGate => LazyServiceProvider.LazyGetRequiredService<UploadSessionActivityGate>();

    // ------------------------------------------------------------------ signed-in

    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Create)]
    [UnitOfWork]
    public virtual async Task<AppointmentDocumentUploadSessionDto> CreateUploadSessionAsync(
        Guid appointmentId, AppointmentDocumentUploadSessionCreateDto input)
    {
        if (appointmentId == Guid.Empty)
        {
            throw new UserFriendlyException(L["The {0} field is required.", "AppointmentId"]);
        }
        Check.NotNull(input, nameof(input));
        var fileName = RequireFileName(input.FileName);
        var userId = CurrentUser.Id ?? throw new AbpAuthorizationException();

        // The same gates as the single-request upload (or replace), first, so a caller who may not upload here
        // learns nothing about the switch or the limits.
        await _readAccessGuard.EnsureCanReadAsync(appointmentId);
        if (input.ReplaceDocumentId.HasValue)
        {
            await EnsureCanReplaceAsync(appointmentId, input.ReplaceDocumentId.Value);
        }

        await EnsureLargeUploadsEnabledAsync();
        var extension = await EnsureNameAndSizeAcceptableAsync(fileName, input.FileSize);

        var (typeId, otherName) = input.ReplaceDocumentId.HasValue
            ? (null, null)
            : await ResolveDocumentTypeSelectionAsync(input.AppointmentDocumentTypeId, input.OtherDocumentTypeName);

        await BackPressure.EnsureRoomForUserAsync(userId, input.FileSize);

        return await OpenSessionAsync(
            appointmentId, userId, isAnonymous: false, clientIp: null, input.ReplaceDocumentId,
            fileName, extension, input.FileSize,
            string.IsNullOrWhiteSpace(input.DocumentName) ? fileName : input.DocumentName.Trim(),
            typeId, otherName, input.IsPanelStrikeList);
    }

    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Create)]
    [DisableValidation]
    public virtual async Task UploadChunkAsync(
        Guid appointmentId, Guid sessionId, int index, Stream content, long? contentLength = null)
    {
        var session = await LoadOwnedSessionAsync(appointmentId, sessionId);
        await StoreChunkAsync(session, index, content, contentLength);
    }

    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Create)]
    public virtual async Task<AppointmentDocumentUploadSessionStatusDto> GetUploadSessionAsync(Guid appointmentId, Guid sessionId)
    {
        var session = await LoadOwnedSessionAsync(appointmentId, sessionId);
        return ToStatusDto(session);
    }

    // [DisableEntityChangeTracking] for the same reason as UploadStreamAsync: the appointment it reads must not be
    // change-tracked, or ABP bumps its concurrency stamp and a second upload to the same appointment fails with a 409.
    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Create)]
    [UnitOfWork]
    [DisableValidation]
    [DisableEntityChangeTracking]
    public virtual async Task<AppointmentDocumentDto> CompleteUploadSessionAsync(Guid appointmentId, Guid sessionId)
    {
        var session = await LoadOwnedSessionAsync(appointmentId, sessionId);
        return await CompleteAsync(session, async () =>
        {
            // The caller may have lost access since the session opened, and a replace target may have changed.
            await _readAccessGuard.EnsureCanReadAsync(appointmentId);
            if (session.TargetDocumentId.HasValue)
            {
                await EnsureCanReplaceAsync(appointmentId, session.TargetDocumentId.Value);
            }
        });
    }

    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Create)]
    [UnitOfWork]
    public virtual async Task AbortUploadSessionAsync(Guid appointmentId, Guid sessionId)
    {
        var session = await LoadOwnedSessionAsync(appointmentId, sessionId);
        await AbortAsync(session);
    }

    // ------------------------------------------------------------------ emailed link (anonymous)

    [AllowAnonymous]
    [UnitOfWork]
    public virtual async Task<AppointmentDocumentUploadSessionDto> CreateUploadSessionByVerificationCodeAsync(
        Guid documentId, Guid verificationCode, string? clientIp, AppointmentDocumentUploadSessionCreateDto input)
    {
        Check.NotNull(input, nameof(input));
        var fileName = RequireFileName(input.FileName);

        // Resolved exactly as UploadByVerificationCodeAsync resolves it: the code IS the authorization, the
        // office comes from the host name, and the document must be open to an external upload.
        var document = await EnsureLinkMayUploadAsync(documentId, verificationCode);

        await EnsureLargeUploadsEnabledAsync();
        var extension = await EnsureNameAndSizeAcceptableAsync(fileName, input.FileSize);

        await BackPressure.EnsureRoomForLinkAsync(documentId, clientIp, input.FileSize);

        return await OpenSessionAsync(
            document.AppointmentId, createdByUserId: null, isAnonymous: true, clientIp, documentId,
            fileName, extension, input.FileSize, documentName: null, typeId: null, otherName: null, isPanelStrikeList: false);
    }

    [AllowAnonymous]
    [DisableValidation]
    public virtual async Task UploadChunkByVerificationCodeAsync(
        Guid documentId, Guid verificationCode, Guid sessionId, int index, Stream content, long? contentLength = null)
    {
        var session = await LoadLinkSessionAsync(documentId, verificationCode, sessionId);
        await StoreChunkAsync(session, index, content, contentLength);
    }

    [AllowAnonymous]
    public virtual async Task<AppointmentDocumentUploadSessionStatusDto> GetUploadSessionByVerificationCodeAsync(
        Guid documentId, Guid verificationCode, Guid sessionId)
    {
        var session = await LoadLinkSessionAsync(documentId, verificationCode, sessionId);
        return ToStatusDto(session);
    }

    [AllowAnonymous]
    [UnitOfWork]
    [DisableValidation]
    [DisableEntityChangeTracking]
    public virtual async Task<AppointmentDocumentDto> CompleteUploadSessionByVerificationCodeAsync(
        Guid documentId, Guid verificationCode, Guid sessionId)
    {
        var session = await LoadLinkSessionAsync(documentId, verificationCode, sessionId);
        return await CompleteAsync(session, () => EnsureLinkMayUploadAsync(documentId, verificationCode));
    }

    [AllowAnonymous]
    [UnitOfWork]
    public virtual async Task AbortUploadSessionByVerificationCodeAsync(Guid documentId, Guid verificationCode, Guid sessionId)
    {
        var session = await LoadLinkSessionAsync(documentId, verificationCode, sessionId);
        await AbortAsync(session);
    }

    // ------------------------------------------------------------------ create helpers

    private static string RequireFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new UserFriendlyException("File name is required.");
        }

        return fileName.Trim();
    }

    /// <summary>The "Large file uploads" switch of the office in scope. Off, or no row at all, means off.</summary>
    private async Task EnsureLargeUploadsEnabledAsync()
    {
        if (!await SettingProvider.IsTrueAsync(CaseEvaluationSettings.UploadsPolicy.LargeFilesEnabled))
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsLargeFilesNotEnabled);
        }
    }

    /// <summary>The office's ceiling for a chunked upload in bytes: its megabyte setting, never above the 2 GB code constant.</summary>
    private async Task<long> GetOfficeCeilingBytesAsync() =>
        UploadSessionConsts.EffectiveCeilingBytes(
            await SettingProvider.GetOrNullAsync(CaseEvaluationSettings.UploadsPolicy.LargeFilesMaxMegabytes));

    private static BusinessException OfficeLimit(long ceilingBytes) =>
        new BusinessException(CaseEvaluationDomainErrorCodes.UploadsOfficeLimitExceeded)
            .WithData("MaxMegabytes", ceilingBytes / (1024 * 1024))
            .WithData("MaxBytes", ceilingBytes);

    /// <summary>The extension must be on the allow-list and the declared size within 1 byte and the ceiling. Returns the extension.</summary>
    private async Task<string> EnsureNameAndSizeAcceptableAsync(string fileName, long declaredSize)
    {
        var verdict = UploadFileTypes.InspectName(fileName);
        UploadFormatCheck.Ensure(L, verdict);

        if (declaredSize <= 0)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.AppointmentDocumentFileEmpty);
        }
        if (declaredSize > UploadSessionConsts.CeilingBytes)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsFileTooLarge)
                .WithData("MaxBytes", UploadSessionConsts.CeilingBytes)
                .WithData("ActualBytes", declaredSize);
        }

        var officeCeiling = await GetOfficeCeilingBytesAsync();
        if (declaredSize > officeCeiling)
        {
            throw OfficeLimit(officeCeiling);
        }

        return verdict.Extension;
    }

    /// <summary>The same gates <c>ReplaceRejectedDocumentAsync</c> applies, for a document that belongs to this appointment.</summary>
    private async Task EnsureCanReplaceAsync(Guid appointmentId, Guid documentId)
    {
        var document = await _documentRepository.GetAsync(documentId);
        if (document.AppointmentId != appointmentId)
        {
            throw new EntityNotFoundException(typeof(AppointmentDocument), documentId);
        }

        var appointment = await _appointmentRepository.GetAsync(appointmentId);
        DocumentUploadGate.EnsureRejected(document);
        DocumentUploadGate.EnsureAppointmentApprovedAndNotPastDueDate(appointment);
    }

    /// <summary>The gates <c>UploadByVerificationCodeAsync</c> applies. Returns the document the link belongs to.</summary>
    private async Task<AppointmentDocument> EnsureLinkMayUploadAsync(Guid documentId, Guid verificationCode)
    {
        var document = await _documentRepository.FindAsync(documentId);
        DocumentUploadGate.EnsureVerificationCodeMatches(document!, verificationCode);
        var appointment = await _appointmentRepository.GetAsync(document!.AppointmentId);
        DocumentUploadGate.EnsureAppointmentApprovedAndNotPastDueDate(appointment);
        DocumentUploadGate.EnsureNotImmutable(document, isInternalUser: false);
        return document;
    }

    private async Task<AppointmentDocumentUploadSessionDto> OpenSessionAsync(
        Guid appointmentId,
        Guid? createdByUserId,
        bool isAnonymous,
        string? clientIp,
        Guid? targetDocumentId,
        string fileName,
        string extension,
        long fileSize,
        string? documentName,
        Guid? typeId,
        string? otherName,
        bool isPanelStrikeList)
    {
        var stagedFileId = await StagingStore.CreateReservedAsync();

        // If this request rolls back, the session row never existed, so nothing owns the empty file.
        if (CurrentUnitOfWork != null)
        {
            CurrentUnitOfWork.Failed += (_, _) => TryDeleteHeldFile(stagedFileId);
        }

        var session = new AppointmentDocumentUploadSession(
            GuidGenerator.Create(), _currentTenant.Id, appointmentId, createdByUserId, isAnonymous, clientIp,
            targetDocumentId, fileName, extension, fileSize, documentName, typeId, otherName, isPanelStrikeList,
            stagedFileId, Clock.Now);
        await SessionRepository.InsertAsync(session);
        Logger.LogInformation(
            "Chunked upload: session {SessionId} opened for appointment {AppointmentId} ({Bytes} bytes declared, {Anonymous}).",
            session.Id, appointmentId, fileSize, isAnonymous ? "emailed link" : "signed in");

        return new AppointmentDocumentUploadSessionDto
        {
            SessionId = session.Id,
            ChunkSize = session.ChunkSize,
            TotalChunks = session.TotalChunks,
        };
    }

    // ------------------------------------------------------------------ session lookup

    /// <summary>A signed-in session, for its creator only. Anyone else, or an unknown id, gets the same answer.</summary>
    private async Task<AppointmentDocumentUploadSession> LoadOwnedSessionAsync(Guid appointmentId, Guid sessionId)
    {
        var session = await SessionRepository.FindAsync(sessionId);
        if (session == null
            || session.IsAnonymous
            || session.AppointmentId != appointmentId
            || session.CreatedByUserId == null
            || session.CreatedByUserId != CurrentUser.Id)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsSessionNotFound);
        }

        // Every call, not only the first: being the creator is not enough if the caller has since lost access to
        // the appointment. Checked after ownership, so a stranger holding a known id is refused exactly as for an
        // unknown one.
        await _readAccessGuard.EnsureCanReadAsync(appointmentId);
        return session;
    }

    /// <summary>An emailed-link session, for whoever still holds the document's verification code.</summary>
    private async Task<AppointmentDocumentUploadSession> LoadLinkSessionAsync(Guid documentId, Guid verificationCode, Guid sessionId)
    {
        var document = await _documentRepository.FindAsync(documentId);
        DocumentUploadGate.EnsureVerificationCodeMatches(document!, verificationCode);

        var session = await SessionRepository.FindAsync(sessionId);
        if (session == null || !session.IsAnonymous || session.TargetDocumentId != documentId)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsSessionNotFound);
        }

        return session;
    }

    private void EnsureOpen(AppointmentDocumentUploadSession session)
    {
        if (session.Status != UploadSessionStatus.Open || session.IsPastItsTime(Clock.Now))
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsSessionNotOpen);
        }
    }

    private AppointmentDocumentUploadSessionStatusDto ToStatusDto(AppointmentDocumentUploadSession session)
    {
        // Open but past its time reads as Expired: the housekeeping job has not swept it yet, but a chunk would be refused.
        var status = session.Status == UploadSessionStatus.Open && session.IsPastItsTime(Clock.Now)
            ? UploadSessionStatus.Expired
            : session.Status;
        return new AppointmentDocumentUploadSessionStatusDto
        {
            SessionId = session.Id,
            Status = status,
            FileName = session.FileName,
            FileSize = session.DeclaredSize,
            ChunkSize = session.ChunkSize,
            TotalChunks = session.TotalChunks,
            ReceivedChunks = session.ReceivedChunks().ToList(),
            MissingChunks = session.MissingChunks().ToList(),
        };
    }

    // ------------------------------------------------------------------ chunks

    private async Task StoreChunkAsync(AppointmentDocumentUploadSession session, int index, Stream content, long? contentLength)
    {
        EnsureOpen(session);

        if (index < 0 || index >= session.TotalChunks)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsChunkInvalid);
        }

        // Every chunk is a full chunk except the last, which is the remainder. Checked from the declared length
        // before a byte is read when the client sent one, and from the bytes actually written either way.
        var expected = UploadSessionConsts.ExpectedChunkLength(session.DeclaredSize, index);
        if (contentLength.HasValue && contentLength.Value != expected)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsChunkInvalid);
        }

        // No chunk is written once the session is being completed: a byte that changed after the file was
        // type-checked and queued for its virus check would be a byte nobody checked.
        if (!ActivityGate.TryBeginChunk(session.Id, Clock.Now))
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsSessionNotOpen);
        }

        try
        {
            long written;
            try
            {
                written = await StagingStore.WriteAtAsync(
                    session.StagedFileId, (long)index * session.ChunkSize, content, expected);
            }
            catch (UploadChunkTooLongException)
            {
                throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsChunkInvalid);
            }

            if (written != expected)
            {
                throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsChunkInvalid);
            }

            if (index == 0)
            {
                await EnsureFirstChunkLooksRightAsync(session);
            }

            await RecordChunkAsync(session.Id, index);
        }
        finally
        {
            ActivityGate.EndChunk(session.Id);
        }
    }

    /// <summary>
    /// The first chunk holds the start of the file, so a program renamed to an allowed extension is refused as soon
    /// as it arrives rather than after 2 GB. A refusal aborts the session and removes the held file.
    /// </summary>
    private async Task EnsureFirstChunkLooksRightAsync(AppointmentDocumentUploadSession session)
    {
        UploadFileVerdict verdict;
        using (var held = StagingStore.OpenRead(session.StagedFileId))
        {
            if (held == null)
            {
                throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsSessionNotFound);
            }

            verdict = UploadFileTypes.InspectHead(held, session.FileName);
        }

        if (verdict.Outcome != UploadFileOutcome.Accepted)
        {
            await AbortAndDeleteInNewUnitOfWorkAsync(session);
            UploadFormatCheck.Ensure(L, verdict);
        }
    }

    /// <summary>
    /// Sets the chunk's bit in its OWN unit of work, under a per-session lock: two chunks of one file arrive
    /// together, and each would otherwise save a bitmap that lacks the other's bit.
    /// </summary>
    private async Task RecordChunkAsync(Guid sessionId, int index)
    {
        using (await ActivityGate.LockBitmapAsync(sessionId))
        using (var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true))
        {
            var fresh = await SessionRepository.GetAsync(sessionId);
            if (fresh.Status != UploadSessionStatus.Open)
            {
                throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsSessionNotOpen);
            }

            fresh.MarkChunkReceived(index, Clock.Now);
            await SessionRepository.UpdateAsync(fresh, autoSave: true);
            await uow.CompleteAsync();
        }
    }

    // ------------------------------------------------------------------ complete and abort

    private async Task<AppointmentDocumentDto> CompleteAsync(AppointmentDocumentUploadSession session, Func<Task> recheckAccess)
    {
        // Complete is idempotent: finishing an upload twice (a retry after a lost response) returns the document
        // the first call made, and creates no second document, scan row or held-file registration.
        if (session.Status == UploadSessionStatus.Completed && session.CompletedDocumentId.HasValue)
        {
            var existing = await _documentRepository.GetAsync(session.CompletedDocumentId.Value);
            return ObjectMapper.Map<AppointmentDocument, AppointmentDocumentDto>(existing);
        }

        EnsureOpen(session);

        // A chunk still arriving, or a second complete under way: try again in a moment.
        if (!ActivityGate.TryBeginComplete(session.Id, Clock.Now))
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsChunkStillArriving);
        }

        // Released if the request does not go through, so chunks and a retry are accepted again. Kept on success.
        if (CurrentUnitOfWork != null)
        {
            CurrentUnitOfWork.Failed += (_, _) => ActivityGate.AbandonComplete(session.Id);
        }

        try
        {
            await recheckAccess();
            return await CompleteAssembledFileAsync(session);
        }
        catch
        {
            ActivityGate.AbandonComplete(session.Id);
            throw;
        }
    }

    private async Task<AppointmentDocumentDto> CompleteAssembledFileAsync(AppointmentDocumentUploadSession session)
    {
        if (!session.IsComplete)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsIncomplete)
                .WithData("MissingChunks", session.MissingChunks().Count);
        }

        // The size is checked against the file itself, not only the bitmap: a bit says a chunk was received, the
        // length says what is on disk.
        var length = StagingStore.GetLength(session.StagedFileId);
        if (length == null)
        {
            await AbortAndDeleteInNewUnitOfWorkAsync(session);
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsSessionNotFound);
        }
        // The office's ceiling again, on the bytes actually held (the setting may have been lowered since the session opened).
        var officeCeiling = await GetOfficeCeilingBytesAsync();
        if (length.Value > officeCeiling)
        {
            throw OfficeLimit(officeCeiling);
        }
        if (length.Value != session.DeclaredSize || length.Value > UploadSessionConsts.CeilingBytes)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsSizeMismatch)
                .WithData("DeclaredBytes", session.DeclaredSize)
                .WithData("ActualBytes", length.Value);
        }

        UploadFileVerdict verdict;
        using (var held = StagingStore.OpenRead(session.StagedFileId))
        {
            verdict = UploadFileTypes.Inspect(held ?? throw new BusinessException(CaseEvaluationDomainErrorCodes.UploadsSessionNotFound), session.FileName);
        }

        if (verdict.Outcome != UploadFileOutcome.Accepted)
        {
            await AbortAndDeleteInNewUnitOfWorkAsync(session);
            UploadFormatCheck.Ensure(L, verdict);
        }

        var dto = session.TargetDocumentId.HasValue
            ? await StageReplacementAsync(session, verdict.ContentType)
            : await StageNewDocumentAsync(session, verdict.ContentType);

        session.MarkCompleted(Clock.Now, dto.Id);
        await SessionRepository.UpdateAsync(session);
        Logger.LogInformation(
            "Chunked upload: session {SessionId} completed as document {DocumentId} ({Bytes} bytes) for appointment {AppointmentId}.",
            session.Id, dto.Id, session.DeclaredSize, session.AppointmentId);
        return dto;
    }

    private string NewBlobName(Guid appointmentId) =>
        $"{_currentTenant.Id?.ToString("N") ?? "host"}/{appointmentId:N}/{Guid.NewGuid():N}";

    private async Task<AppointmentDocumentDto> StageNewDocumentAsync(AppointmentDocumentUploadSession session, string contentType)
    {
        var statusWhenClean = await IsInternalActorAsync() ? DocumentStatus.Accepted : DocumentStatus.Uploaded;
        var blobName = NewBlobName(session.AppointmentId);

        var entity = await _documentManager.CreateAsync(
            tenantId: _currentTenant.Id,
            appointmentId: session.AppointmentId,
            documentName: session.DocumentName ?? session.FileName,
            fileName: session.FileName,
            blobName: blobName,
            contentType: contentType,
            fileSize: session.DeclaredSize,
            uploadedByUserId: CurrentUser.Id ?? Guid.Empty,
            appointmentDocumentTypeId: session.AppointmentDocumentTypeId,
            otherDocumentTypeName: session.OtherDocumentTypeName,
            maxFileSizeBytes: UploadSessionConsts.CeilingBytes);

        // The ad-hoc document path, as UploadStreamAsync: the flags the virus check copies are set first.
        entity.IsAdHoc = true;
        entity.IsPanelStrikeList = session.IsPanelStrikeList || await IsPanelStrikeListTypeAsync(session.AppointmentDocumentTypeId);

        await _scanQueue.StageHeldFileAsync(
            entity, session.StagedFileId, blobName, session.FileName, contentType, session.DeclaredSize,
            CurrentUser.Id, statusWhenClean, isReplacement: false);
        await _documentRepository.UpdateAsync(entity);
        return ObjectMapper.Map<AppointmentDocument, AppointmentDocumentDto>(entity);
    }

    private async Task<AppointmentDocumentDto> StageReplacementAsync(AppointmentDocumentUploadSession session, string contentType)
    {
        var document = await _documentRepository.GetAsync(session.TargetDocumentId!.Value);
        var isInternal = !session.IsAnonymous && await IsInternalActorAsync();

        // The document keeps its current file until the check is clean (see OverwriteUploadedFileAsync).
        await _scanQueue.StageHeldFileAsync(
            document, session.StagedFileId, NewBlobName(document.AppointmentId), session.FileName, contentType,
            session.DeclaredSize, session.IsAnonymous ? null : CurrentUser.Id,
            isInternal ? DocumentStatus.Accepted : DocumentStatus.Uploaded, isReplacement: true);
        await _documentRepository.UpdateAsync(document);
        return ObjectMapper.Map<AppointmentDocument, AppointmentDocumentDto>(document);
    }

    private async Task AbortAsync(AppointmentDocumentUploadSession session)
    {
        if (session.Status != UploadSessionStatus.Open)
        {
            return;
        }

        session.MarkAborted(Clock.Now);
        await SessionRepository.UpdateAsync(session);
        Logger.LogInformation("Chunked upload: session {SessionId} cancelled.", session.Id);

        var heldFileId = session.StagedFileId;
        if (CurrentUnitOfWork == null)
        {
            TryDeleteHeldFile(heldFileId);
        }
        else
        {
            CurrentUnitOfWork.OnCompleted(() =>
            {
                TryDeleteHeldFile(heldFileId);
                return Task.CompletedTask;
            });
        }
    }

    /// <summary>
    /// Aborts the session and removes its file in a unit of work of its own, because the request that calls this
    /// goes on to throw the refusal, which would roll an abort in the same unit of work back.
    /// </summary>
    private async Task AbortAndDeleteInNewUnitOfWorkAsync(AppointmentDocumentUploadSession session)
    {
        using (var uow = UnitOfWorkManager.Begin(requiresNew: true, isTransactional: true))
        {
            var fresh = await SessionRepository.GetAsync(session.Id);
            if (fresh.Status == UploadSessionStatus.Open)
            {
                fresh.MarkAborted(Clock.Now);
                await SessionRepository.UpdateAsync(fresh, autoSave: true);
            }

            await uow.CompleteAsync();
        }

        TryDeleteHeldFile(session.StagedFileId);
    }

    private void TryDeleteHeldFile(string stagedFileId)
    {
        try
        {
            StagingStore.Delete(stagedFileId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UploadStagingUnavailableException)
        {
            // The orphan sweep removes it later; never mask the request's own outcome.
            Logger.LogWarning(ex, "Chunked upload: could not remove held file {StagedFileId}.", stagedFileId);
        }
    }
}
