using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs;
using HealthcareSupport.CaseEvaluation.AppointmentDocumentTypes;
using HealthcareSupport.CaseEvaluation.Appointments;
using HealthcareSupport.CaseEvaluation.BlobContainers;
using HealthcareSupport.CaseEvaluation.Documents;
using HealthcareSupport.CaseEvaluation.Integration.CaseTracker.Handlers;
using HealthcareSupport.CaseEvaluation.Localization;
using HealthcareSupport.CaseEvaluation.Notifications.Events;
using HealthcareSupport.CaseEvaluation.PackageDetails;
using HealthcareSupport.CaseEvaluation.Permissions;
using HealthcareSupport.CaseEvaluation.PhiAccess;
using HealthcareSupport.CaseEvaluation.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Volo.Abp;
using Volo.Abp.Application.Services;
using Volo.Abp.Authorization;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.ChangeTracking;
using Volo.Abp.Domain.Entities;
using Volo.Abp.Domain.Entities.Events;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EventBus.Local;
using Volo.Abp.Identity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Uow;
using Volo.Abp.Users;
using Volo.Abp.Validation;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

[RemoteService(IsEnabled = false)]
[Authorize]
public class AppointmentDocumentsAppService : CaseEvaluationAppService, IAppointmentDocumentsAppService
{
    /// <summary>
    /// BUG-025 (2026-05-21) -- per-document upload cap. The AppService check
    /// fires AFTER the request body is buffered, so Kestrel
    /// <c>Limits.MaxRequestBodySize</c> and <c>FormOptions.MultipartBodyLengthLimit</c>
    /// are configured in <c>CaseEvaluationHttpApiHostModule</c> at 12 MB to give
    /// this localized check room to fire with a friendly message rather than the
    /// raw framework 413. AF7 (2026-06-05): aliases
    /// <see cref="AppointmentDocumentConsts.MaxFileSizeBytes"/> (10 MB) so the
    /// AppService, the Domain manager, and the Angular client share one source
    /// of truth. Kept as a <c>const</c> so the BUG-025 size tests can reference
    /// it in a const context.
    /// </summary>
    public const long MaxFileSizeBytes = AppointmentDocumentConsts.MaxFileSizeBytes;

    private readonly IRepository<AppointmentDocument, Guid> _documentRepository;
    private readonly IRepository<AppointmentPacket, Guid> _packetRepository;
    private readonly IRepository<Appointment, Guid> _appointmentRepository;
    private readonly IAppointmentDocumentTypeRepository _documentTypeRepository;
    private readonly IPackageDetailRepository _packageDetailRepository;
    private readonly IRepository<Document, Guid> _masterDocumentRepository;
    private readonly AppointmentDocumentManager _documentManager;
    private readonly IBlobContainer<AppointmentDocumentsContainer> _blobContainer;
    private readonly ICurrentTenant _currentTenant;
    private readonly IBackgroundJobManager _backgroundJobManager;
    private readonly IAuthorizationService _authorizationService;
    private readonly ILocalEventBus _localEventBus;
    private readonly IdentityUserManager _userManager;
    private readonly IUnitOfWorkManager _unitOfWorkManager;
    // Issue #114 (2026-05-13) -- per-appointment access gate. Without it
    // any same-tenant external party with AppointmentDocuments.Default
    // could list / download documents on an appointment they were not a
    // party to (only the IMultiTenant filter applied, which scopes by
    // tenant, not by appointment-membership).
    private readonly AppointmentReadAccessGuard _readAccessGuard;
    private readonly AppointmentChangedHandler _caseTrackerRePush;

    public AppointmentDocumentsAppService(
        IRepository<AppointmentDocument, Guid> documentRepository,
        IRepository<AppointmentPacket, Guid> packetRepository,
        IRepository<Appointment, Guid> appointmentRepository,
        IAppointmentDocumentTypeRepository documentTypeRepository,
        IPackageDetailRepository packageDetailRepository,
        IRepository<Document, Guid> masterDocumentRepository,
        AppointmentDocumentManager documentManager,
        IBlobContainer<AppointmentDocumentsContainer> blobContainer,
        ICurrentTenant currentTenant,
        IBackgroundJobManager backgroundJobManager,
        IAuthorizationService authorizationService,
        ILocalEventBus localEventBus,
        IdentityUserManager userManager,
        IUnitOfWorkManager unitOfWorkManager,
        AppointmentReadAccessGuard readAccessGuard,
        AppointmentChangedHandler caseTrackerRePush)
    {
        _documentRepository = documentRepository;
        _appointmentRepository = appointmentRepository;
        _documentTypeRepository = documentTypeRepository;
        _packageDetailRepository = packageDetailRepository;
        _masterDocumentRepository = masterDocumentRepository;
        _documentManager = documentManager;
        _packetRepository = packetRepository;
        _blobContainer = blobContainer;
        _currentTenant = currentTenant;
        _backgroundJobManager = backgroundJobManager;
        _authorizationService = authorizationService;
        _localEventBus = localEventBus;
        _userManager = userManager;
        _unitOfWorkManager = unitOfWorkManager;
        _readAccessGuard = readAccessGuard;
        _caseTrackerRePush = caseTrackerRePush;
    }

    /// <summary>
    /// 2026-05-13 -- Blob save + UoW-rollback compensating delete.
    /// Saves the blob to the configured container, then registers a
    /// compensating delete on the current UnitOfWork's Failed event so
    /// any subsequent entity-insert / -update / UoW-commit failure
    /// triggers a best-effort blob cleanup. Required because once the
    /// blob provider is MinIO (out-of-band from EF), the blob save no
    /// longer shares the EF transaction the way DB-BLOB does, so a
    /// failing entity write would otherwise leave an orphan object.
    /// </summary>
    private async Task SaveBlobWithRollbackAsync(string blobName, Stream content)
    {
        await _blobContainer.SaveAsync(blobName, content, overrideExisting: false);

        var uow = _unitOfWorkManager.Current;
        if (uow == null)
        {
            return;
        }
        uow.Failed += (_, _) =>
        {
            // Best-effort, sync-only: the Failed event is sync. Do not
            // rethrow, so the cleanup never masks the original failure.
            // The entity row is the source of truth; a delete that fails
            // here leaves an orphaned object, and the warning is the only
            // record of which one.
            try
            {
                _blobContainer.DeleteAsync(blobName).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Logger.LogWarning(
                    ex,
                    "AppointmentDocumentsAppService: compensating delete of blob {BlobName} failed after the unit of work rolled back; the object is orphaned.",
                    blobName);
            }
        };
    }

    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Default)]
    public virtual async Task<List<AppointmentDocumentDto>> GetListByAppointmentAsync(Guid appointmentId)
    {
        if (appointmentId == Guid.Empty)
        {
            throw new UserFriendlyException(L["The {0} field is required.", "AppointmentId"]);
        }
        await _readAccessGuard.EnsureCanReadAsync(appointmentId);
        var queryable = await _documentRepository.GetQueryableAsync();
        var rows = queryable
            .Where(x => x.AppointmentId == appointmentId)
            .OrderByDescending(x => x.CreationTime)
            .ToList();
        return ObjectMapper.Map<List<AppointmentDocument>, List<AppointmentDocumentDto>>(rows);
    }

    /// <summary>
    /// G-03-03 (PR2): document-type options for the document picker. Returns
    /// active, non-system categories scoped to the appointment's own type (plus
    /// the "applies to all types" rows); the reserved "Generated Packet" system
    /// row is excluded. The per-appointment read-access guard still applies.
    ///
    /// 2026-06-09 fix: gated by AppointmentDocuments.Default (a read), NOT
    /// .Create. The appointment Review page loads these options on open, so a
    /// reviewer tier must be able to read them -- Intake Staff had .Default +
    /// .Approve but not .Create at the time (.Create was granted in 2026-10), so the
    /// old .Create gate 403'd the Review page for Intake Staff. Every role granted .Create
    /// also has .Default, so no uploader loses access. Returns only label names.
    /// </summary>
    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Default)]
    public virtual async Task<List<LookupDto<Guid>>> GetDocumentTypeOptionsAsync(Guid appointmentId)
    {
        if (appointmentId == Guid.Empty)
        {
            throw new UserFriendlyException(L["The {0} field is required.", "AppointmentId"]);
        }
        var appointment = await _appointmentRepository.GetAsync(appointmentId);
        await _readAccessGuard.EnsureCanReadAsync(appointment);

        var appointmentTypeId = appointment.AppointmentTypeId;
        var queryable = await _documentTypeRepository.GetQueryableAsync();
        var query = queryable
            .Where(t => t.IsActive
                        && !t.IsSystem
                        && (t.AppliesToAll || t.AppointmentTypes.Any(j => j.AppointmentTypeId == appointmentTypeId)))
            .OrderBy(t => t.Name)
            .Select(t => new LookupDto<Guid> { Id = t.Id, DisplayName = t.Name });
        return await AsyncExecuter.ToListAsync(query);
    }

    /// <summary>
    /// I15 (2026-06-08): document-type options for the BOOKING form, where no
    /// appointment exists yet. Same catalog as <see cref="GetDocumentTypeOptionsAsync"/>
    /// but keyed by appointment type directly (active, non-system rows scoped to
    /// the type + the "applies to all types" rows). Gated by AppointmentDocuments.Default
    /// (a read) -- it returns label names, no appointment-specific data. 2026-06-09:
    /// relaxed from .Create so a Intake Staff booker (has .Default, not .Create) gets
    /// a populated picker; every role with .Create also has .Default.
    /// </summary>
    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Default)]
    public virtual async Task<List<LookupDto<Guid>>> GetDocumentTypeOptionsByAppointmentTypeAsync(Guid appointmentTypeId)
    {
        var queryable = await _documentTypeRepository.GetQueryableAsync();
        var query = queryable
            .Where(t => t.IsActive
                        && !t.IsSystem
                        && (t.AppliesToAll || t.AppointmentTypes.Any(j => j.AppointmentTypeId == appointmentTypeId)))
            .OrderBy(t => t.Name)
            .Select(t => new LookupDto<Guid> { Id = t.Id, DisplayName = t.Name });
        return await AsyncExecuter.ToListAsync(query);
    }

    /// <summary>
    /// G-03 (PR3): required documents for this appointment not yet Accepted, each
    /// with its current state, for the missing-required-documents indicator.
    /// "Required" = the active package template(s) for the appointment's type
    /// (union), mirroring PackageDocumentQueueHandler's resolution; a requirement
    /// is satisfied only when an uploaded document links back by SourceDocumentId
    /// AND is Accepted. Same gate as the document list (Default + per-appointment
    /// read-access guard) so any party to the appointment sees what is outstanding.
    /// </summary>
    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Default)]
    public virtual async Task<MissingRequiredDocumentsResultDto> GetMissingRequiredDocumentsAsync(Guid appointmentId)
    {
        if (appointmentId == Guid.Empty)
        {
            throw new UserFriendlyException(L["The {0} field is required.", "AppointmentId"]);
        }
        var appointment = await _appointmentRepository.GetAsync(appointmentId);
        await _readAccessGuard.EnsureCanReadAsync(appointment);

        // Required = active Documents linked (active) to the active PackageDetail(s)
        // for this appointment's type. Unions multiple active packages, matching
        // PackageDocumentQueueHandler's tolerance.
        var packageQueryable = await _packageDetailRepository.GetQueryableAsync();
        var requiredDocumentIds = await AsyncExecuter.ToListAsync(
            packageQueryable
                .Where(p => p.IsActive && p.AppointmentTypeId == appointment.AppointmentTypeId)
                .SelectMany(p => p.DocumentPackages)
                .Where(dp => dp.IsActive)
                .Select(dp => dp.DocumentId)
                .Distinct());

        if (requiredDocumentIds.Count == 0)
        {
            return new MissingRequiredDocumentsResultDto();
        }

        var masterQueryable = await _masterDocumentRepository.GetQueryableAsync();
        var required = await AsyncExecuter.ToListAsync(
            masterQueryable
                .Where(d => requiredDocumentIds.Contains(d.Id) && d.IsActive)
                .OrderBy(d => d.Name)
                .Select(d => new { d.Id, d.Name }));

        var documentQueryable = await _documentRepository.GetQueryableAsync();
        var existing = await AsyncExecuter.ToListAsync(
            documentQueryable
                .Where(x => x.AppointmentId == appointmentId)
                .Select(x => new { x.SourceDocumentId, x.Status }));

        var missing = RequiredDocumentEvaluator.Evaluate(
            required.Select(r => (r.Id, r.Name)),
            existing.Select(e => (e.SourceDocumentId, e.Status)));

        return new MissingRequiredDocumentsResultDto
        {
            RequiredCount = required.Count,
            Missing = missing
                .Select(m => new MissingRequiredDocumentDto
                {
                    DocumentId = m.DocumentId,
                    Name = m.Name,
                    State = m.State,
                })
                .ToList(),
        };
    }

    // [DisableEntityChangeTracking] (2026-11-13): an upload only ever ADDS rows (the document, its outbox and
    // in-app notice rows). Entities it merely reads, the appointment above all, must not be change-tracked:
    // ABP bumps the concurrency stamp of any tracked entity it sees as touched, so two uploads to one
    // appointment at the same moment made the second fail with a 409 and the booker resubmitted the request.
    // Not tracking the appointment also stops ABP's navigation-change event for it, which is what used to
    // re-push the intake (its payload lists the documents) to the Case Tracker, so the method re-pushes
    // explicitly after the insert, the way AppointmentPartiesAppService does.
    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Create)]
    [UnitOfWork]
    [DisableValidation]
    [DisableEntityChangeTracking]
    public virtual async Task<AppointmentDocumentDto> UploadStreamAsync(
        Guid appointmentId,
        string documentName,
        string fileName,
        string? contentType,
        long fileSize,
        Stream content,
        Guid? appointmentDocumentTypeId = null,
        string? otherDocumentTypeName = null,
        bool isPanelStrikeList = false)
    {
        if (appointmentId == Guid.Empty)
        {
            throw new UserFriendlyException(L["The {0} field is required.", "AppointmentId"]);
        }
        if (string.IsNullOrWhiteSpace(documentName))
        {
            documentName = string.IsNullOrWhiteSpace(fileName) ? "Unnamed document" : fileName;
        }
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new UserFriendlyException("File name is required.");
        }
        if (content == null || fileSize <= 0)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.AppointmentDocumentFileEmpty);
        }
        EnsureFileSizeWithinLimit(fileSize);

        // Issue #114 (2026-05-13): gate before any blob save so the
        // user can't trigger a write at all if they're not a party.
        await _readAccessGuard.EnsureCanReadAsync(appointmentId);

        // G-03-03 (PR2): validate the document-type selection server-side
        // before any blob write (fail fast). Returns the trimmed values to
        // persist.
        var (resolvedTypeId, resolvedOtherName) =
            await ResolveDocumentTypeSelectionAsync(appointmentDocumentTypeId, otherDocumentTypeName);

        // W2-11: magic-byte validation BEFORE any blob save. Browser-supplied
        // ContentType + extension are trivially spoofable; the file header
        // is part of the file itself. Limited to PDF/JPG/PNG to match the
        // packet merge path's supported formats.
        EnsureValidFileFormat(content, fileName);

        var tenantSegment = _currentTenant.Id?.ToString("N") ?? "host";
        var blobName = $"{tenantSegment}/{appointmentId:N}/{Guid.NewGuid():N}";
        await SaveBlobWithRollbackAsync(blobName, content);

        // W2-11: internal staff uploads land directly as Approved (matches
        // OLD's vInternalUser pre-set behaviour); external user uploads land
        // as Uploaded pending office review.
        var initialStatus = await IsInternalActorAsync()
            ? DocumentStatus.Accepted
            : DocumentStatus.Uploaded;

        var entity = await _documentManager.CreateAsync(
            tenantId: _currentTenant.Id,
            appointmentId: appointmentId,
            documentName: documentName.Trim(),
            fileName: fileName.Trim(),
            blobName: blobName,
            contentType: contentType,
            fileSize: fileSize,
            uploadedByUserId: CurrentUser.Id ?? Guid.Empty,
            appointmentDocumentTypeId: resolvedTypeId,
            otherDocumentTypeName: resolvedOtherName);

        // Phase 14: this generic upload path is the ad-hoc / general
        // document path (OLD's AppointmentNewDocuments table). NEW
        // unifies via the IsAdHoc flag (Phase 1.6). Package + JDF
        // uploads use the dedicated methods below.
        entity.IsAdHoc = true;
        // AF6 (2026-06-05) + I16 (2026-06-08): tag the panel strike list so staff
        // can identify it and the PQME approval gate can find it. Set when EITHER
        // the client flagged it OR the document was uploaded under the
        // "Panel Strike List" category -- so the label drives the flag on both the
        // booking form and the post-booking view-page upload.
        var isStrikeListByLabel = false;
        if (resolvedTypeId.HasValue)
        {
            var resolvedType = await _documentTypeRepository.FindAsync(resolvedTypeId.Value);
            isStrikeListByLabel = resolvedType != null
                && string.Equals(
                    resolvedType.Name,
                    AppointmentDocumentTypeConsts.PanelStrikeListName,
                    StringComparison.OrdinalIgnoreCase);
        }
        entity.IsPanelStrikeList = isPanelStrikeList || isStrikeListByLabel;
        entity.Status = initialStatus;
        if (initialStatus == DocumentStatus.Accepted)
        {
            entity.ResponsibleUserId = CurrentUser.Id;
        }
        await _documentRepository.UpdateAsync(entity);

        // The re-push matters for a STAFF upload (see RePushIntakeAsync). A party upload lands Uploaded,
        // which the intake does not list (only accepted documents are sent); this method does not track
        // the appointment, so the content is unchanged and the content-keyed enqueue collapses onto the
        // existing intake row. That document goes out as a document update when staff accept it.
        await RePushIntakeAsync(appointmentId);

        await _localEventBus.PublishAsync(new AppointmentDocumentUploadedEto
        {
            AppointmentId = appointmentId,
            AppointmentDocumentId = entity.Id,
            TenantId = _currentTenant.Id,
            IsAdHoc = true,
            IsJointDeclaration = false,
            UploadedByUserId = CurrentUser.Id,
            OccurredAt = DateTime.UtcNow,
        });

        return ObjectMapper.Map<AppointmentDocument, AppointmentDocumentDto>(entity);
    }

    /// <summary>
    /// Phase 14 (2026-05-04) -- package-document upload. Updates an
    /// existing Pending row (created by
    /// <c>PackageDocumentQueueHandler</c>) with the user-supplied
    /// file. Mirrors OLD <c>AppointmentDocumentDomain.Update</c> at
    /// <c>P:\PatientPortalOld\PatientAppointment.Domain\AppointmentRequestModule\AppointmentDocumentDomain.cs</c>:109-182.
    /// Gates via <see cref="DocumentUploadGate.EnsureAppointmentApprovedAndNotPastDueDate"/>
    /// + <see cref="DocumentUploadGate.EnsureNotImmutable"/>.
    /// Internal users (any caller with the
    /// <c>AppointmentDocuments.Approve</c> permission) auto-Accept;
    /// external users land as Uploaded.
    /// </summary>
    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Create)]
    [UnitOfWork]
    [DisableValidation]
    public virtual async Task<AppointmentDocumentDto> UploadPackageDocumentAsync(
        Guid documentId,
        string fileName,
        string? contentType,
        long fileSize,
        Stream content)
    {
        var document = await _documentRepository.GetAsync(documentId);
        var appointment = await _appointmentRepository.GetAsync(document.AppointmentId);

        // Issue #114 (2026-05-13): gate via the already-loaded appointment.
        await _readAccessGuard.EnsureCanReadAsync(appointment);

        var isInternal = await IsInternalActorAsync();
        DocumentUploadGate.EnsurePackageRow(document);
        DocumentUploadGate.EnsureAppointmentApprovedAndNotPastDueDate(appointment);
        DocumentUploadGate.EnsureNotImmutable(document, isInternal);

        await OverwriteUploadedFileAsync(document, fileName, contentType, fileSize, content, isInternal);
        if (isInternal)
        {
            // A staff file lands Accepted. See RePushIntakeAsync.
            await RePushIntakeAsync(appointment.Id);
        }

        await _localEventBus.PublishAsync(new AppointmentDocumentUploadedEto
        {
            AppointmentId = appointment.Id,
            AppointmentDocumentId = document.Id,
            TenantId = _currentTenant.Id,
            IsAdHoc = false,
            IsJointDeclaration = false,
            UploadedByUserId = CurrentUser.Id,
            OccurredAt = DateTime.UtcNow,
        });

        return ObjectMapper.Map<AppointmentDocument, AppointmentDocumentDto>(document);
    }

    /// <summary>
    /// 2026-10-14 -- "Upload replacement" on a REJECTED document, of any kind (ad-hoc upload,
    /// package document or joint declaration). Replaces the file IN PLACE, as OLD did
    /// (parity-v2 E6): the same row keeps its identity and its link to a required document,
    /// the rejection is cleared, and the file it replaces is kept and recorded as an
    /// <see cref="AppointmentDocumentVersion"/> (seven-year retention). Before this, the only
    /// way to fix a rejected document in the UI was a NEW upload: no version row, the rejected
    /// row stayed Rejected, and a required document never counted as received.
    ///
    /// <para>Same guards as every authenticated upload: the per-appointment read guard, the
    /// appointment-status and due-date gate, and the upload scanner inside the store. A party's
    /// replacement lands Uploaded for review; a staff replacement lands Accepted, as every
    /// staff upload does.</para>
    /// </summary>
    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Create)]
    [UnitOfWork]
    [DisableValidation]
    public virtual async Task<AppointmentDocumentDto> ReplaceRejectedDocumentAsync(
        Guid documentId,
        string fileName,
        string? contentType,
        long fileSize,
        Stream content)
    {
        var document = await _documentRepository.GetAsync(documentId);
        var appointment = await _appointmentRepository.GetAsync(document.AppointmentId);
        await _readAccessGuard.EnsureCanReadAsync(appointment);

        DocumentUploadGate.EnsureRejected(document);
        DocumentUploadGate.EnsureAppointmentApprovedAndNotPastDueDate(appointment);
        var isInternal = await IsInternalActorAsync();

        await OverwriteUploadedFileAsync(document, fileName, contentType, fileSize, content, isInternal);
        if (isInternal)
        {
            // A staff replacement lands Accepted. The Case Tracker was sent a removal when this file
            // was rejected, so this intake is what brings the document back. See RePushIntakeAsync.
            await RePushIntakeAsync(appointment.Id);
        }

        await _localEventBus.PublishAsync(new AppointmentDocumentUploadedEto
        {
            AppointmentId = appointment.Id,
            AppointmentDocumentId = document.Id,
            TenantId = _currentTenant.Id,
            IsAdHoc = document.IsAdHoc,
            IsJointDeclaration = document.IsJointDeclaration,
            UploadedByUserId = CurrentUser.Id,
            OccurredAt = DateTime.UtcNow,
        });

        return ObjectMapper.Map<AppointmentDocument, AppointmentDocumentDto>(document);
    }

    /// <summary>
    /// Phase 14 (2026-05-04) -- AME Joint Declaration Form upload.
    /// Creates a new <c>AppointmentDocument</c> row with
    /// <c>IsJointDeclaration = true</c>. Gates: appointment Approved +
    /// not past DueDate; AppointmentType is AME (or future AME-REVAL);
    /// caller is the booking attorney. Mirrors OLD
    /// <c>AppointmentJointDeclarationDomain</c>.
    /// </summary>
    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Create)]
    [UnitOfWork]
    [DisableValidation]
    public virtual async Task<AppointmentDocumentDto> UploadJointDeclarationAsync(
        Guid appointmentId,
        string documentName,
        string fileName,
        string? contentType,
        long fileSize,
        Stream content)
    {
        if (appointmentId == Guid.Empty)
        {
            throw new UserFriendlyException(L["The {0} field is required.", "AppointmentId"]);
        }
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new UserFriendlyException("File name is required.");
        }
        if (content == null || fileSize <= 0)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.AppointmentDocumentFileEmpty);
        }
        EnsureFileSizeWithinLimit(fileSize);

        var appointment = await _appointmentRepository.GetAsync(appointmentId);

        // Issue #114 (2026-05-13): gate via the loaded appointment. The
        // existing EnsureCreatorIsAttorney below is a separate domain rule
        // (only the booking attorney may upload JDF); the read-access gate
        // is the broader "are you a party to this appointment" check.
        await _readAccessGuard.EnsureCanReadAsync(appointment);

        DocumentUploadGate.EnsureAppointmentApprovedAndNotPastDueDate(appointment);
        DocumentUploadGate.EnsureAme(appointment.AppointmentTypeId);

        var roleNames = await ResolveCurrentUserRoleNamesAsync();
        DocumentUploadGate.EnsureCreatorIsAttorney(appointment, CurrentUser.Id, roleNames);

        EnsureValidFileFormat(content, fileName);

        var tenantSegment = _currentTenant.Id?.ToString("N") ?? "host";
        var blobName = $"{tenantSegment}/{appointmentId:N}/{Guid.NewGuid():N}";
        await SaveBlobWithRollbackAsync(blobName, content);

        var entity = await _documentManager.CreateAsync(
            tenantId: _currentTenant.Id,
            appointmentId: appointmentId,
            documentName: string.IsNullOrWhiteSpace(documentName)
                ? "Joint Declaration Form"
                : documentName.Trim(),
            fileName: fileName.Trim(),
            blobName: blobName,
            contentType: contentType,
            fileSize: fileSize,
            uploadedByUserId: CurrentUser.Id ?? Guid.Empty);

        entity.IsJointDeclaration = true;
        entity.Status = DocumentStatus.Uploaded; // attorney uploader; never internal here
        await _documentRepository.UpdateAsync(entity);

        await _localEventBus.PublishAsync(new AppointmentDocumentUploadedEto
        {
            AppointmentId = appointmentId,
            AppointmentDocumentId = entity.Id,
            TenantId = _currentTenant.Id,
            IsAdHoc = false,
            IsJointDeclaration = true,
            UploadedByUserId = CurrentUser.Id,
            OccurredAt = DateTime.UtcNow,
        });

        return ObjectMapper.Map<AppointmentDocument, AppointmentDocumentDto>(entity);
    }

    /// <summary>
    /// Phase 14 (2026-05-04) -- anonymous upload via per-document
    /// verification code (the link emailed to the patient at staff
    /// approval time). Mirrors OLD <c>AppointmentDocumentDomain.GetValidation</c>
    /// at <c>AppointmentDocumentDomain.cs</c>:64-75. Same upload-gate
    /// semantics as <c>UploadPackageDocumentAsync</c> but with no
    /// authenticated <c>CurrentUser</c>; the verification-code match
    /// IS the authorization. Rate-limited at the HTTP layer (Phase 10
    /// fixed-window limiter, partitioned by code).
    /// </summary>
    [AllowAnonymous]
    [UnitOfWork]
    [DisableValidation]
    public virtual async Task<AppointmentDocumentDto> UploadByVerificationCodeAsync(
        Guid documentId,
        Guid verificationCode,
        string fileName,
        string? contentType,
        long fileSize,
        Stream content)
    {
        var document = await _documentRepository.FindAsync(documentId);
        DocumentUploadGate.EnsureVerificationCodeMatches(document!, verificationCode);
        var appointment = await _appointmentRepository.GetAsync(document!.AppointmentId);
        DocumentUploadGate.EnsureAppointmentApprovedAndNotPastDueDate(appointment);
        // Same gate the authenticated upload applies. EnsureVerificationCodeMatches already refuses
        // an Accepted row; this keeps the immutability rule in one named place on both paths.
        DocumentUploadGate.EnsureNotImmutable(document, isInternalUser: false);

        // Anonymous = external by definition; never internal. Like every replace path, this keeps
        // the previous file and records it (see OverwriteUploadedFileAsync).
        await OverwriteUploadedFileAsync(
            document, fileName, contentType, fileSize, content, isInternalUser: false);

        await _localEventBus.PublishAsync(new AppointmentDocumentUploadedEto
        {
            AppointmentId = appointment.Id,
            AppointmentDocumentId = document.Id,
            TenantId = _currentTenant.Id,
            IsAdHoc = false,
            IsJointDeclaration = document.IsJointDeclaration,
            UploadedByUserId = null, // anonymous
            OccurredAt = DateTime.UtcNow,
        });

        return ObjectMapper.Map<AppointmentDocument, AppointmentDocumentDto>(document);
    }

    /// <summary>
    /// Queues the appointment's Case Tracker intake, whose payload lists the accepted documents.
    ///
    /// <para>A STAFF file lands Accepted and raises no accept event (that event belongs to the review
    /// step, and its other listeners send "document accepted" mail), so this intake is the only way the
    /// Case Tracker hears of it. Do not rely on ABP's navigation event for the document row: the
    /// upload path disables change tracking, and with tracking on it is an option, not a contract.
    /// The appointment-changed handler applies the publish rules and the packet settle gate, and the
    /// content-keyed enqueue collapses a rebuild that changed nothing.</para>
    ///
    /// <para>Saves first: the handler's reads must see the document as just written.</para>
    /// </summary>
    private async Task RePushIntakeAsync(Guid appointmentId)
    {
        await CurrentUnitOfWork!.SaveChangesAsync();
        var appointment = await _appointmentRepository.FindAsync(appointmentId);
        if (appointment != null)
        {
            await _caseTrackerRePush.HandleEventAsync(new EntityUpdatedEventData<Appointment>(appointment));
        }
    }

    /// <summary>
    /// Shared file-upload + entity-update path for package-doc and
    /// verification-code upload paths. Saves the blob, records the file it
    /// replaces, overwrites the document's file metadata, sets status
    /// (Uploaded for external, Accepted for internal), clears
    /// <see cref="AppointmentDocument.RejectionReason"/> (re-upload after
    /// rejection wipes the prior reason; the version row keeps it).
    ///
    /// <para>THE REPLACED FILE IS NEVER DELETED (2026-10-12). Documents are kept
    /// seven years, and the Case Tracker may already hold the old object key
    /// (see DeleteAsync, Part 2 2026-07-28). The signed-in package path used to
    /// delete it, and did so BEFORE the unit of work committed: when the commit
    /// then failed, the compensating delete removed the new file too and the
    /// rolled-back row still named the old one, which was gone -- a failed
    /// upload could destroy the only copy. Keeping the file and writing an
    /// <see cref="AppointmentDocumentVersion"/> in the same unit of work closes
    /// both: a failed commit rolls the record back and removes only the new file.</para>
    ///
    /// <para>ORDER IS LOAD-BEARING: store first, then record and reassign. The
    /// upload scanner refuses inside the store, and when it does nothing below
    /// runs -- no version row, and no document row naming a file that was never
    /// stored.</para>
    /// </summary>
    private async Task OverwriteUploadedFileAsync(
        AppointmentDocument document,
        string fileName,
        string? contentType,
        long fileSize,
        Stream content,
        bool isInternalUser)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new UserFriendlyException("File name is required.");
        }
        if (content == null || fileSize <= 0)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.AppointmentDocumentFileEmpty);
        }
        EnsureFileSizeWithinLimit(fileSize);

        EnsureValidFileFormat(content, fileName);

        var tenantSegment = _currentTenant.Id?.ToString("N") ?? "host";
        var newBlobName = $"{tenantSegment}/{document.AppointmentId:N}/{Guid.NewGuid():N}";
        await SaveBlobWithRollbackAsync(newBlobName, content);

        // Reads the document's CURRENT file fields, so it must run before they are overwritten.
        // A queued row's placeholder is not a file and records nothing.
        await _documentManager.RecordReplacedFileAsync(document, CurrentUser.Id);

        document.BlobName = newBlobName;
        document.FileName = fileName.Trim();
        document.ContentType = contentType;
        document.FileSize = fileSize;
        document.UploadedByUserId = CurrentUser.Id ?? Guid.Empty;
        document.RejectionReason = null;
        document.RejectedByUserId = null;
        document.Status = isInternalUser ? DocumentStatus.Accepted : DocumentStatus.Uploaded;
        if (isInternalUser)
        {
            document.ResponsibleUserId = CurrentUser.Id;
            document.VerificationCode = null;
        }
        await _documentRepository.UpdateAsync(document);
    }

    private async Task<IReadOnlyCollection<string>> ResolveCurrentUserRoleNamesAsync()
    {
        if (!CurrentUser.Id.HasValue)
        {
            return Array.Empty<string>();
        }
        var user = await _userManager.GetByIdAsync(CurrentUser.Id.Value);
        if (user == null)
        {
            return Array.Empty<string>();
        }
        var names = await _userManager.GetRolesAsync(user);
        return names.ToArray();
    }

    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Default)]
    public virtual async Task<DownloadResult> DownloadAsync(Guid id)
    {
        var entity = await _documentRepository.FindAsync(id);
        if (entity == null)
        {
            throw new EntityNotFoundException(typeof(AppointmentDocument), id);
        }
        // Issue #114 (2026-05-13): gate by the document's parent
        // appointment so an external party can only download files on
        // appointments they are a party to.
        await _readAccessGuard.EnsureCanReadAsync(entity.AppointmentId);
        // 2026-10-14: a queued placeholder has no file. Refuse it BEFORE recording, or the access
        // log holds a download that never happened (the open below would fail).
        if (string.Equals(entity.BlobName, AppointmentDocumentConsts.PendingUploadPlaceholder, StringComparison.Ordinal))
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.DocumentNotUploadedYet);
        }
        // Recorded before the file is opened, so a failed log write leaves no open stream behind.
        await PhiAccessRecorder.RecordAsync(PhiAccessAction.DocumentDownloaded,
            new PhiAccessTarget(null, entity.AppointmentId, entity.Id));
        var stream = await _blobContainer.GetAsync(entity.BlobName);
        if (stream == null)
        {
            throw new UserFriendlyException("Document file is missing from storage.");
        }
        return new DownloadResult
        {
            Content = stream,
            FileName = entity.FileName,
            ContentType = entity.ContentType ?? "application/octet-stream",
        };
    }

    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Delete)]
    [UnitOfWork]
    public virtual async Task DeleteAsync(Guid id)
    {
        var entity = await _documentRepository.FindAsync(id);
        if (entity == null)
        {
            return;
        }
        // Issue #114 (2026-05-13): gate before deleting. Delete is
        // permission-restricted (only IT Admin holds it today and is
        // internal so passes by default), but defense-in-depth keeps the
        // surface consistent if the permission ever leaks to an external
        // role.
        await _readAccessGuard.EnsureCanReadAsync(entity.AppointmentId);

        // Part 2 (2026-07-28): the MinIO object is deliberately RETAINED. It used to be deleted
        // here, but the portal now guarantees the Case Tracker that any object key it has been
        // handed stays fetchable -- an 18-month re-evaluation can still reference the file. ABP
        // only soft-deletes the row, so destroying the bytes was the one irreversible half of an
        // otherwise reversible operation. Deletions are rare and IT-Admin-only, so the storage
        // held is negligible; orphan cleanup stays a separate concern.
        var appointmentId = entity.AppointmentId;
        await _documentRepository.DeleteAsync(entity);

        await _localEventBus.PublishAsync(new AppointmentDocumentDeletedEto
        {
            AppointmentId = appointmentId,
            AppointmentDocumentId = id,
            TenantId = _currentTenant.Id,
            DeletedByUserId = CurrentUser.Id ?? Guid.Empty,
            OccurredAt = DateTime.UtcNow,
        });
    }

    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Approve)]
    [UnitOfWork]
    public virtual async Task<AppointmentDocumentDto> ApproveAsync(Guid id)
    {
        var entity = await _documentRepository.GetAsync(id);
        // Issue #114 (2026-05-13): Approve is internal-only via permission
        // and internal callers pass the gate unconditionally, but we
        // still call it so the surface is uniform.
        await _readAccessGuard.EnsureCanReadAsync(entity.AppointmentId);
        entity.Status = DocumentStatus.Accepted;
        // An accepted document is final for external parties; retire the emailed upload link.
        entity.VerificationCode = null;
        entity.RejectionReason = null;
        entity.RejectedByUserId = null;
        entity.ResponsibleUserId = CurrentUser.Id;
        await _documentRepository.UpdateAsync(entity);

        // Phase 14: publish Eto for the per-feature email handler
        // (Phase 14b) so the uploader gets the OLD-parity
        // PatientDocumentAccepted email.
        await _localEventBus.PublishAsync(new AppointmentDocumentAcceptedEto
        {
            AppointmentId = entity.AppointmentId,
            AppointmentDocumentId = entity.Id,
            TenantId = _currentTenant.Id,
            IsAdHoc = entity.IsAdHoc,
            IsJointDeclaration = entity.IsJointDeclaration,
            AcceptedByUserId = CurrentUser.Id ?? Guid.Empty,
            OccurredAt = DateTime.UtcNow,
        });

        return ObjectMapper.Map<AppointmentDocument, AppointmentDocumentDto>(entity);
    }

    [Authorize(CaseEvaluationPermissions.AppointmentDocuments.Approve)]
    [UnitOfWork]
    public virtual async Task<AppointmentDocumentDto> RejectAsync(Guid id, RejectDocumentInput input)
    {
        if (string.IsNullOrWhiteSpace(input?.Reason))
        {
            throw new UserFriendlyException("A rejection reason is required.");
        }
        var entity = await _documentRepository.GetAsync(id);
        // Issue #114 (2026-05-13): see ApproveAsync — internal-only via
        // permission, gate kept for uniformity.
        await _readAccessGuard.EnsureCanReadAsync(entity.AppointmentId);
        entity.Status = DocumentStatus.Rejected;
        entity.RejectionReason = input.Reason.Trim();
        entity.RejectedByUserId = CurrentUser.Id;
        entity.ResponsibleUserId = CurrentUser.Id;
        await _documentRepository.UpdateAsync(entity);

        await _localEventBus.PublishAsync(new AppointmentDocumentRejectedEto
        {
            AppointmentId = entity.AppointmentId,
            AppointmentDocumentId = entity.Id,
            TenantId = _currentTenant.Id,
            IsAdHoc = entity.IsAdHoc,
            IsJointDeclaration = entity.IsJointDeclaration,
            RejectionNotes = entity.RejectionReason ?? string.Empty,
            RejectedByUserId = CurrentUser.Id ?? Guid.Empty,
            OccurredAt = DateTime.UtcNow,
        });

        return ObjectMapper.Map<AppointmentDocument, AppointmentDocumentDto>(entity);
    }

    [Authorize]
    public virtual async Task<List<PatientPortalDocumentDto>> GetCombinedForAppointmentAsync(Guid appointmentId)
    {
        if (appointmentId == Guid.Empty)
        {
            throw new UserFriendlyException(L["The {0} field is required.", "AppointmentId"]);
        }
        // Issue #114 (2026-05-13): gate so external parties see the
        // combined view only for appointments they belong to.
        await _readAccessGuard.EnsureCanReadAsync(appointmentId);

        // Uploaded documents.
        var docQ = await _documentRepository.GetQueryableAsync();
        var uploads = docQ
            .Where(x => x.AppointmentId == appointmentId)
            .ToList();

        // Generated Patient packet (only when reached the Generated state).
        var packetQ = await _packetRepository.GetQueryableAsync();
        var packets = packetQ
            .Where(x => x.AppointmentId == appointmentId
                        && x.Kind == PacketKind.Patient
                        && x.Status == PacketGenerationStatus.Generated)
            .ToList();

        var combined = new List<PatientPortalDocumentDto>(uploads.Count + packets.Count);

        foreach (var u in uploads)
        {
            combined.Add(new PatientPortalDocumentDto
            {
                Id = u.Id,
                Source = PatientPortalDocumentSource.Uploaded,
                FileName = u.FileName ?? string.Empty,
                ContentType = u.ContentType ?? string.Empty,
                CreatedAt = u.CreationTime,
                PacketKind = null,
                UploadStatus = u.Status,
            });
        }

        foreach (var p in packets)
        {
            combined.Add(new PatientPortalDocumentDto
            {
                Id = p.Id,
                Source = PatientPortalDocumentSource.GeneratedPacket,
                FileName = p.BlobName.Split('/')[^1],
                // Part 2 (2026-07-28): packets have rendered as PDF since 2026-06-10, so the
                // hardcoded DOCX type was wrong for every current row. Derived from the blob (as
                // AppointmentPacketsAppService.DownloadByKindAsync already does) so legacy DOCX
                // rows still report correctly.
                ContentType = p.BlobName.EndsWith(".docx", StringComparison.OrdinalIgnoreCase)
                    ? "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
                    : "application/pdf",
                CreatedAt = p.GeneratedAt,
                PacketKind = p.Kind,
                UploadStatus = null,
            });
        }

        return combined.OrderByDescending(x => x.CreatedAt).ToList();
    }

    [Authorize(CaseEvaluationPermissions.AppointmentPackets.Regenerate)]
    public virtual async Task RegeneratePacketAsync(Guid appointmentId)
    {
        if (appointmentId == Guid.Empty)
        {
            throw new UserFriendlyException(L["The {0} field is required.", "AppointmentId"]);
        }
        // Issue #114 (2026-05-13): Regenerate is IT-Admin permission and
        // they pass the gate unconditionally; keep the call for uniformity.
        await _readAccessGuard.EnsureCanReadAsync(appointmentId);
        await _backgroundJobManager.EnqueueAsync(new GenerateAppointmentPacketArgs
        {
            AppointmentId = appointmentId,
            TenantId = _currentTenant.Id,
        });
    }

    private async Task<bool> IsInternalActorAsync()
    {
        return await _authorizationService.IsGrantedAsync(CaseEvaluationPermissions.AppointmentDocuments.Approve);
    }

    /// <summary>
    /// G-03-03 (PR2): validate + normalize the uploader's document-type
    /// selection. A type id and an "Other" free-text label are mutually
    /// exclusive; a supplied type id must resolve to an active, non-system
    /// category in the current tenant (the FindAsync IMultiTenant filter
    /// rejects ids from other tenants). Returns the (type id, trimmed Other
    /// label) to persist on the document.
    /// </summary>
    private async Task<(Guid? typeId, string? otherName)> ResolveDocumentTypeSelectionAsync(
        Guid? appointmentDocumentTypeId,
        string? otherDocumentTypeName)
    {
        var otherName = string.IsNullOrWhiteSpace(otherDocumentTypeName)
            ? null
            : otherDocumentTypeName.Trim();

        if (appointmentDocumentTypeId.HasValue && otherName != null)
        {
            throw new UserFriendlyException("Choose either a document type or \"Other\", not both.");
        }
        if (otherName != null && otherName.Length > AppointmentDocumentConsts.OtherDocumentTypeNameMaxLength)
        {
            throw new UserFriendlyException(
                $"The custom document type label must be {AppointmentDocumentConsts.OtherDocumentTypeNameMaxLength} characters or fewer.");
        }
        if (appointmentDocumentTypeId.HasValue)
        {
            var type = await _documentTypeRepository.FindAsync(appointmentDocumentTypeId.Value);
            if (type == null || !type.IsActive || type.IsSystem)
            {
                throw new UserFriendlyException("The selected document type is not available.");
            }
        }

        return (appointmentDocumentTypeId, otherName);
    }

    /// <summary>
    /// BUG-025 (2026-05-21) -- enforce the per-document upload size cap.
    /// Throws <see cref="BusinessException"/> carrying
    /// <see cref="CaseEvaluationDomainErrorCodes.AppointmentDocumentFileTooLarge"/>
    /// as the code plus <c>MaxBytes</c> + <c>ActualBytes</c> data so the SPA
    /// can branch programmatically.
    ///
    /// <para>2026-09-14: this used to describe a <c>localizer</c> parameter
    /// resolving <c>AppointmentDocument:FileTooLarge</c>. THERE IS NO SUCH
    /// PARAMETER on this signature, and the field it named was injected and
    /// read nowhere (S4487) -- the second instance of the same superseded
    /// design, alongside ExternalSignupAppService. The error CODE is what the
    /// SPA sees, and ABP localizes it from the message files, so this method
    /// needs no localizer at all.</para>
    /// Mapped to HTTP 413 Payload Too Large by
    /// <c>CaseEvaluationHttpApiHostModule</c>'s
    /// <c>AbpExceptionHttpStatusCodeOptions</c>.
    /// </summary>
    public static void EnsureFileSizeWithinLimit(long fileSize)
    {
        if (fileSize > MaxFileSizeBytes)
        {
            throw new BusinessException(CaseEvaluationDomainErrorCodes.AppointmentDocumentFileTooLarge)
                .WithData("MaxBytes", MaxFileSizeBytes)
                .WithData("ActualBytes", fileSize);
        }
    }

    /// <summary>
    /// Item G (2026-08-22) -- Word is allowed as <c>.docx</c> ONLY.
    ///
    /// <para><c>.docm</c> is macro-enabled by definition and <c>.doc</c> is the legacy OLE compound
    /// binary with the worst macro and parser history, so neither is on the list. A valid
    /// <c>.docx</c> cannot carry a VBA project and remain a valid <c>.docx</c>.</para>
    /// </summary>
    private static readonly string[] AllowedExtensions = { ".pdf", ".jpg", ".jpeg", ".png", ".docx" };

    private static void EnsureValidFileFormat(Stream stream, string fileName)
    {
        var extension = Path.GetExtension(fileName).ToLowerInvariant();
        if (!AllowedExtensions.Contains(extension))
        {
            throw new UserFriendlyException(
                "Only PDF, Word (.docx) and image formats (JPG, PNG) are accepted.",
                code: CaseEvaluationDomainErrorCodes.AppointmentDocumentInvalidFileFormat);
        }

        if (!stream.CanSeek)
        {
            return;
        }

        var magic = new byte[8];
        stream.Seek(0, SeekOrigin.Begin);
        var read = stream.Read(magic, 0, magic.Length);
        stream.Seek(0, SeekOrigin.Begin);

        if (read < 4)
        {
            throw new UserFriendlyException(
                "File is empty or corrupted.",
                code: CaseEvaluationDomainErrorCodes.AppointmentDocumentFileEmpty);
        }

        bool isPdf = magic[0] == 0x25 && magic[1] == 0x50 && magic[2] == 0x44 && magic[3] == 0x46;
        bool isJpeg = magic[0] == 0xFF && magic[1] == 0xD8 && magic[2] == 0xFF;
        bool isPng = magic[0] == 0x89 && magic[1] == 0x50 && magic[2] == 0x4E && magic[3] == 0x47;

        // OOXML is a ZIP container, so the header is PK\x03\x04 -- identical to any other archive.
        // Four bytes therefore prove nothing here, which is exactly why .docx gets a container check
        // instead of a magic-byte check.
        bool isZip = magic[0] == 0x50 && magic[1] == 0x4B && magic[2] == 0x03 && magic[3] == 0x04;

        if (extension == ".docx")
        {
            if (!isZip)
            {
                throw new UserFriendlyException(
                    "That file is not a valid Word document.",
                    code: CaseEvaluationDomainErrorCodes.AppointmentDocumentInvalidFileFormat);
            }
            EnsureValidDocxContainer(stream);
            return;
        }

        if (!(isPdf || isJpeg || isPng))
        {
            throw new UserFriendlyException(
                "File format is not supported. Please upload a valid PDF, Word or image file.",
                code: CaseEvaluationDomainErrorCodes.AppointmentDocumentInvalidFileFormat);
        }
    }

    /// <summary>
    /// Item G (2026-08-22) -- maps <see cref="DocxContainerValidator"/>'s verdict onto the message
    /// the uploader sees. The rule itself lives in that class so it can be tested without ABP DI.
    /// </summary>
    private static void EnsureValidDocxContainer(Stream stream)
    {
        var verdict = DocxContainerValidator.Inspect(stream);
        if (verdict == DocxContainerVerdict.Valid)
        {
            return;
        }

        var message = verdict switch
        {
            DocxContainerVerdict.MacroEnabled =>
                "That Word document contains macros and was not accepted. Save it as a .docx without macros and try again.",
            DocxContainerVerdict.TooManyEntries =>
                "That Word document has an unusual internal structure and was not accepted.",
            DocxContainerVerdict.TooLarge =>
                "That Word document expands to an unreasonable size and was not accepted.",
            _ => "That file is not a valid Word document.",
        };

        throw new UserFriendlyException(
            message,
            code: CaseEvaluationDomainErrorCodes.AppointmentDocumentInvalidFileFormat);
    }
}
