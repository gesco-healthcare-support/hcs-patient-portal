using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments.Jobs;
using HealthcareSupport.CaseEvaluation.Appointments;
using HealthcareSupport.CaseEvaluation.BlobContainers;
using HealthcareSupport.CaseEvaluation.Enums;
using HealthcareSupport.CaseEvaluation.Security;
using HealthcareSupport.CaseEvaluation.TestData;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Volo.Abp.BackgroundJobs;
using Volo.Abp.BlobStoring;
using Volo.Abp.Domain.Repositories;
using Volo.Abp.EventBus.Local;
using Volo.Abp.Modularity;
using Volo.Abp.MultiTenancy;
using Volo.Abp.Security.Claims;
using Xunit;
using static HealthcareSupport.CaseEvaluation.AppointmentDocuments.UploadFileSamples;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// 2026-12-18 -- the widened upload allow-list through the REAL service, on every path that takes a
/// file: what is accepted, which content type is stored (the type's own, never the browser's), the
/// plain-words refusal the uploader reads, and that the 10 MB cap still holds for every type.
/// The rule itself is pinned type by type in <see cref="UploadFileTypesTests"/>; this class proves
/// the service is wired to it.
/// </summary>
/// <remarks>All file bytes are synthetic and built in memory.</remarks>
public abstract class AppointmentDocumentsUploadTypesTests<TStartupModule>
    : CaseEvaluationApplicationTestBase<TStartupModule>
    where TStartupModule : IAbpModule
{
    private static readonly Guid StaffUserId = new("7d3f1e2a-0000-4000-9000-000000000002");
    private static readonly Guid AppointmentId = AppointmentsTestData.Appointment1Id;

    private IBlobContainer<AppointmentDocumentsContainer> _blobs = null!;
    private IBlobContainer<AppointmentPacketsContainer> _packetBlobs = null!;
    private IBackgroundJobManager _jobs = null!;
    private ILocalEventBus _events = null!;

    private readonly IAppointmentDocumentsAppService _documents;
    private readonly IRepository<AppointmentDocument, Guid> _documentRepository;
    private readonly ICurrentTenant _currentTenant;
    private readonly ICurrentPrincipalAccessor _principal;

    protected AppointmentDocumentsUploadTypesTests()
    {
        _documents = GetRequiredService<IAppointmentDocumentsAppService>();
        _documentRepository = GetRequiredService<IRepository<AppointmentDocument, Guid>>();
        _currentTenant = GetRequiredService<ICurrentTenant>();
        _principal = GetRequiredService<ICurrentPrincipalAccessor>();
    }

    protected override void AfterAddApplication(IServiceCollection services)
    {
        _blobs = Substitute.For<IBlobContainer<AppointmentDocumentsContainer>>();
        _packetBlobs = Substitute.For<IBlobContainer<AppointmentPacketsContainer>>();
        _jobs = Substitute.For<IBackgroundJobManager>();
        _events = Substitute.For<ILocalEventBus>();
        services.Replace(ServiceDescriptor.Singleton<IBlobContainer<AppointmentDocumentsContainer>>(_blobs));
        services.Replace(ServiceDescriptor.Singleton<IBlobContainer<AppointmentPacketsContainer>>(_packetBlobs));
        services.Replace(ServiceDescriptor.Singleton<IBackgroundJobManager>(_jobs));
        services.Replace(ServiceDescriptor.Singleton<ILocalEventBus>(_events));
        services.Replace(ServiceDescriptor.Singleton<IUploadScanner>(new CleanScanner()));
    }

    private sealed class CleanScanner : IUploadScanner
    {
        public async Task<UploadScanResult> ScanAsync(Stream content, CancellationToken cancellationToken = default)
        {
            await content.CopyToAsync(Stream.Null, cancellationToken);
            return UploadScanResult.Clean;
        }
    }

    private async Task AsStaff(Func<Task> body)
    {
        using (_currentTenant.Change(TenantsTestData.TenantARef))
        using (WithCurrentUser.Run(_principal, StaffUserId, new[] { "Staff Supervisor" }))
        {
            await body();
        }
    }

    private async Task RunWaitingChecksAsync()
    {
        var processor = GetRequiredService<DocumentScanProcessor>();
        var scans = GetRequiredService<IRepository<AppointmentDocumentScan, Guid>>();
        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            var waiting = await WithUnitOfWorkAsync(async () =>
                (await scans.GetListAsync(s => s.State == DocumentScanState.Queued))
                    .OrderBy(s => s.CreationTime).Select(s => s.Id).ToList());
            foreach (var scanId in waiting)
            {
                await processor.ProcessAsync(scanId);
            }
        }
    }

    private async Task<AppointmentDocument> ReloadAsync(Guid id)
    {
        using (_currentTenant.Change(TenantsTestData.TenantARef))
        {
            return await WithUnitOfWorkAsync(() => _documentRepository.GetAsync(id));
        }
    }

    private Task<AppointmentDocumentDto> Upload(
        Stream content, string fileName, string? browserContentType = "application/octet-stream", long? size = null) =>
        _documents.UploadStreamAsync(
            AppointmentId, "Synthetic upload", fileName, browserContentType, size ?? content.Length, content);

    private List<string> SavedBlobNames() =>
        _blobs.ReceivedCalls()
            .Where(c => c.GetMethodInfo().Name == nameof(IBlobContainer.SaveAsync))
            .Select(c => (string)c.GetArguments()[0]!)
            .ToList();

    private async Task RefusedAsync(Stream content, string fileName, string expectedMessage)
    {
        var ex = await Should.ThrowAsync<UserFriendlyException>(() => Upload(content, fileName));
        ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.AppointmentDocumentInvalidFileFormat);
        ex.Message.ShouldBe(expectedMessage);
    }

    // ------------------------------------------------------------------ accepted

    [Theory]
    [InlineData("a.pdf", "application/pdf")]
    [InlineData("a.jpg", "image/jpeg")]
    [InlineData("a.png", "image/png")]
    [InlineData("a.tif", "image/tiff")]
    [InlineData("a.heic", "image/heic")]
    [InlineData("a.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("a.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("a.doc", "application/msword")]
    [InlineData("a.txt", "text/plain")]
    public async Task Each_allowed_type_is_accepted_and_stored_under_its_own_content_type(string fileName, string expected)
    {
        var content = fileName switch
        {
            "a.pdf" => SamplePdf(),
            "a.jpg" => Jpeg(),
            "a.png" => Png(),
            "a.tif" => TiffLittle(),
            "a.heic" => Heic(),
            "a.docx" => Docx(),
            "a.xlsx" => Xlsx(),
            "a.doc" => WordCfb(),
            _ => Utf8("Synthetic note.\n"),
        };

        AppointmentDocumentDto result = null!;
        // The browser said "application/octet-stream" (or would say anything at all): never believed.
        await AsStaff(async () => result = await Upload(content, fileName));
        await RunWaitingChecksAsync();

        var stored = await ReloadAsync(result.Id);
        stored.ContentType.ShouldBe(expected);
        stored.Status.ShouldBe(DocumentStatus.Accepted);
        SavedBlobNames().ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_notepad_unicode_text_file_is_accepted_and_stored_as_plain_text()
    {
        AppointmentDocumentDto result = null!;
        await AsStaff(async () =>
            result = await Upload(Utf16("Synthetic note, caf\u00E9.\r\nSecond line.\r\n"), "notes.txt"));
        await RunWaitingChecksAsync();

        var stored = await ReloadAsync(result.Id);
        stored.ContentType.ShouldBe("text/plain");
        stored.Status.ShouldBe(DocumentStatus.Accepted);
    }

    [Fact]
    public async Task A_windows_1252_text_file_is_accepted_and_stored_as_plain_text()
    {
        AppointmentDocumentDto result = null!;
        await AsStaff(async () => result = await Upload(Latin1("caf\u00E9 r\u00E9sum\u00E9, plain note.\r\n"), "notes.txt"));
        await RunWaitingChecksAsync();

        (await ReloadAsync(result.Id)).ContentType.ShouldBe("text/plain");
    }

    [Fact]
    public async Task A_text_file_in_an_encoding_we_cannot_read_is_told_to_save_it_as_utf8()
    {
        const string advice =
            "This text file uses an encoding we can't read. Please save it as UTF-8 "
            + "(in Notepad: File > Save as > Encoding: UTF-8) and upload it again.";

        await AsStaff(async () =>
        {
            await RefusedAsync(Utf16("utf16 without a byte-order mark", bom: false), "notes.txt", advice);
            await RefusedAsync(Bytes(0xFF, 0xFE, 0x61, 0x00, 0x00, 0xD8, 0x62, 0x00), "notes.txt", advice);
            await RefusedAsync(
                Bytes(0xFF, 0xFE, 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00),
                "notes.txt",
                "This file isn't really a text file. Please check the file and upload it again.");
        });

        SavedBlobNames().ShouldBeEmpty();
    }

    [Fact]
    public async Task The_browsers_content_type_is_replaced_even_when_it_is_null_or_a_lie()
    {
        AppointmentDocumentDto viaNull = null!, viaLie = null!;
        await AsStaff(async () =>
        {
            viaNull = await Upload(SamplePdf(), "a.pdf", browserContentType: null);
            viaLie = await Upload(Jpeg(), "b.jpg", browserContentType: "text/html");
        });

        (await ReloadAsync(viaNull.Id)).ContentType.ShouldBe("application/pdf");
        (await ReloadAsync(viaLie.Id)).ContentType.ShouldBe("image/jpeg");
    }

    // ------------------------------------------------------------------ refused, in plain words

    [Fact]
    public async Task A_refused_file_tells_the_uploader_what_to_do_and_stores_nothing()
    {
        await AsStaff(async () =>
        {
            await RefusedAsync(
                SamplePdf(), "program.exe",
                "This file type isn't accepted (.exe). Please upload a PDF, Word, Excel, text or image file.");
            await RefusedAsync(
                SamplePdf(), "report",
                "This file has no file extension, so we can't tell what kind of file it is. "
                + "Please upload a PDF, Word, Excel, text or image file.");
            await RefusedAsync(
                Zip(("a.txt", "x")), "files.zip",
                ".zip files aren't accepted. Please upload the files inside it one by one.");
            await RefusedAsync(
                ExcelCfb(), "old.xls",
                "Older Excel files (.xls) aren't accepted. Please save it as .xlsx and upload again.");
            await RefusedAsync(
                Ascii("not really a pdf"), "x.pdf",
                "This file isn't really a PDF file. Please check the file and upload it again.");
            await RefusedAsync(
                Zip(("a.txt", "x")), "x.docx",
                "This file isn't really a Word file. Please check the file and upload it again.");
            await RefusedAsync(
                ExcelCfb(), "x.doc",
                "This file isn't really a Word file. Please check the file and upload it again.");
            await RefusedAsync(
                Bytes(0x61, 0x00, 0x62, 0x63), "x.txt",
                "This file isn't really a text file. Please check the file and upload it again.");
            await RefusedAsync(
                Docx(WordMacroType, "word/vbaProject.bin"), "x.docx",
                "That Word document contains macros and was not accepted. Save it as a .docx without macros and try again.");
            await RefusedAsync(
                Xlsx(ExcelMacroType, "xl/vbaProject.bin"), "x.xlsx",
                "That Excel workbook contains macros and was not accepted. Save it as an .xlsx without macros and try again.");
        });

        SavedBlobNames().ShouldBeEmpty();
    }

    [Fact]
    public async Task A_double_extension_is_judged_by_its_last_segment_end_to_end()
    {
        await AsStaff(async () =>
        {
            await RefusedAsync(
                SamplePdf(), "report.pdf.exe",
                "This file type isn't accepted (.exe). Please upload a PDF, Word, Excel, text or image file.");
            (await Upload(SamplePdf(), "report.exe.pdf")).Status.ShouldBe(DocumentStatus.Scanning);
        });
    }

    [Fact]
    public async Task The_extension_shown_back_to_the_uploader_is_capped_and_free_of_control_characters()
    {
        await AsStaff(async () =>
        {
            var ex = await Should.ThrowAsync<UserFriendlyException>(() =>
                Upload(SamplePdf(), "x.a\u0001b" + new string('c', 40)));
            ex.Message.ShouldNotContain("\u0001");
            ex.Message.Length.ShouldBeLessThan(160);
        });
    }

    // ------------------------------------------------------------------ the 10 MB cap holds for every type

    [Theory]
    [InlineData("a.pdf")]
    [InlineData("a.jpg")]
    [InlineData("a.png")]
    [InlineData("a.tif")]
    [InlineData("a.heic")]
    [InlineData("a.docx")]
    [InlineData("a.xlsx")]
    [InlineData("a.doc")]
    [InlineData("a.txt")]
    public async Task One_byte_over_ten_megabytes_is_refused_for_every_type(string fileName)
    {
        var content = fileName switch
        {
            "a.pdf" => SamplePdf(),
            "a.jpg" => Jpeg(),
            "a.png" => Png(),
            "a.tif" => TiffLittle(),
            "a.heic" => Heic(),
            "a.docx" => Docx(),
            "a.xlsx" => Xlsx(),
            "a.doc" => WordCfb(),
            _ => Utf8("Synthetic note.\n"),
        };

        await AsStaff(async () =>
        {
            var ex = await Should.ThrowAsync<BusinessException>(() =>
                Upload(content, fileName, size: AppointmentDocumentConsts.MaxFileSizeBytes + 1));
            ex.Code.ShouldBe(CaseEvaluationDomainErrorCodes.AppointmentDocumentFileTooLarge);
        });

        SavedBlobNames().ShouldBeEmpty();
    }

    [Fact]
    public async Task Exactly_ten_megabytes_is_still_accepted()
    {
        await AsStaff(async () =>
            (await Upload(SamplePdf(), "a.pdf", size: AppointmentDocumentConsts.MaxFileSizeBytes)).Status
                .ShouldBe(DocumentStatus.Scanning));
    }

    [Fact]
    public void The_two_gigabyte_ceiling_is_declared_but_the_cap_is_unchanged()
    {
        AppointmentDocumentConsts.MaxFileSizeBytes.ShouldBe(10L * 1024 * 1024);
        AppointmentDocumentConsts.UploadCeilingBytes.ShouldBe(2_000_000_000L);
    }

    // ------------------------------------------------------------------ the other upload paths

    [Fact]
    public async Task A_package_upload_takes_an_excel_workbook_and_refuses_a_zip()
    {
        AppointmentDocument document = null!;
        await AsStaff(async () =>
        {
            document = await InsertDocumentAsync();
            await Should.ThrowAsync<UserFriendlyException>(() =>
                _documents.UploadPackageDocumentAsync(document.Id, "files.zip", "application/zip", 20, Zip(("a", "x"))));
            await _documents.UploadPackageDocumentAsync(
                document.Id, "sheet.xlsx", "application/octet-stream", 20, Xlsx());
        });

        await RunWaitingChecksAsync();
        var final = await ReloadAsync(document.Id);
        final.FileName.ShouldBe("sheet.xlsx");
        final.ContentType.ShouldBe("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
    }

    [Fact]
    public async Task Replacing_a_rejected_document_uses_the_same_check()
    {
        AppointmentDocument document = null!;
        await AsStaff(async () =>
        {
            document = await InsertDocumentAsync(d =>
            {
                d.IsAdHoc = true;
                d.Status = DocumentStatus.Rejected;
                d.RejectionReason = "Unreadable scan";
            });
            await Should.ThrowAsync<UserFriendlyException>(() =>
                _documents.ReplaceRejectedDocumentAsync(document.Id, "x.exe", "application/pdf", 20, SamplePdf()));
            await _documents.ReplaceRejectedDocumentAsync(document.Id, "scan.tiff", "image/jpeg", 20, TiffBig());
        });

        await RunWaitingChecksAsync();
        var final = await ReloadAsync(document.Id);
        final.FileName.ShouldBe("scan.tiff");
        final.ContentType.ShouldBe("image/tiff");
    }

    private Task<AppointmentDocument> InsertDocumentAsync(Action<AppointmentDocument>? shape = null) =>
        WithUnitOfWorkAsync(async () =>
        {
            var document = new AppointmentDocument(
                Guid.NewGuid(), TenantsTestData.TenantARef, AppointmentId,
                "Synthetic intake", "synthetic-intake.pdf", "office-a/old-blob", "application/pdf", 10, StaffUserId);
            shape?.Invoke(document);
            return await _documentRepository.InsertAsync(document, autoSave: true);
        });
}
