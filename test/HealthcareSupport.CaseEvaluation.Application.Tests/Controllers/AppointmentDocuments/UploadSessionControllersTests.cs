using System;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using HealthcareSupport.CaseEvaluation.AppointmentDocuments;
using HealthcareSupport.CaseEvaluation.Uploads;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using Shouldly;
using Volo.Abp;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.Controllers.AppointmentDocuments;

/// <summary>
/// The chunked-upload controllers (release 2). They are thin, but not pass-throughs: the chunk action hands over the
/// request stream and its length, the anonymous create hands over the caller's address, and the two creates add
/// <c>Retry-After</c> when (and only when) the answer is a wait.
/// </summary>
public class UploadSessionControllersTests
{
    private static readonly Guid AppointmentId = new("6c2e1d2f-0000-4000-9000-000000000001");
    private static readonly Guid SessionId = new("6c2e1d2f-0000-4000-9000-000000000002");
    private static readonly Guid DocumentId = new("6c2e1d2f-0000-4000-9000-000000000003");
    private static readonly Guid Code = new("6c2e1d2f-0000-4000-9000-000000000004");

    private readonly IDocumentUploadSessionsAppService _service = Substitute.For<IDocumentUploadSessionsAppService>();

    private static DefaultHttpContext Http(byte[]? body = null)
    {
        var http = new DefaultHttpContext();
        http.Request.Body = new MemoryStream(body ?? Array.Empty<byte>());
        http.Request.ContentLength = body?.Length;
        http.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.9");
        return http;
    }

    private DocumentUploadSessionsController Signed(DefaultHttpContext http) =>
        new(_service) { ControllerContext = new ControllerContext { HttpContext = http } };

    private PublicDocumentUploadSessionsController Public(DefaultHttpContext http) =>
        new(_service) { ControllerContext = new ControllerContext { HttpContext = http } };

    [Fact]
    public async Task Signed_in_actions_hand_their_arguments_to_the_service_and_return_its_results()
    {
        var input = new AppointmentDocumentUploadSessionCreateDto { FileName = "TEST-a.pdf", FileSize = 5 };
        var created = new AppointmentDocumentUploadSessionDto();
        var status = new AppointmentDocumentUploadSessionStatusDto();
        var document = new AppointmentDocumentDto();
        _service.CreateUploadSessionAsync(AppointmentId, input).Returns(created);
        _service.GetUploadSessionAsync(AppointmentId, SessionId).Returns(status);
        _service.CompleteUploadSessionAsync(AppointmentId, SessionId).Returns(document);
        var controller = Signed(Http());

        (await controller.CreateAsync(AppointmentId, input)).ShouldBeSameAs(created);
        (await controller.GetAsync(AppointmentId, SessionId)).ShouldBeSameAs(status);
        (await controller.CompleteAsync(AppointmentId, SessionId)).ShouldBeSameAs(document);
        await controller.AbortAsync(AppointmentId, SessionId);
        await _service.Received(1).AbortUploadSessionAsync(AppointmentId, SessionId);
    }

    [Fact]
    public async Task The_chunk_action_hands_the_service_the_request_stream_itself_and_its_length()
    {
        var http = Http(new byte[1234]);
        var controller = Signed(http);

        await controller.UploadChunkAsync(AppointmentId, SessionId, 7);

        await _service.Received(1).UploadChunkAsync(AppointmentId, SessionId, 7, http.Request.Body, 1234);
    }

    [Fact]
    public async Task The_anonymous_chunk_action_does_the_same_with_the_code()
    {
        var http = Http(new byte[99]);

        await Public(http).UploadChunkAsync(DocumentId, Code, SessionId, 2);

        await _service.Received(1).UploadChunkByVerificationCodeAsync(DocumentId, Code, SessionId, 2, http.Request.Body, 99);
    }

    [Fact]
    public async Task The_anonymous_actions_pass_the_code_and_the_session_and_create_passes_the_callers_address()
    {
        var input = new AppointmentDocumentUploadSessionCreateDto { FileName = "TEST-a.pdf", FileSize = 5 };
        var created = new AppointmentDocumentUploadSessionDto();
        var status = new AppointmentDocumentUploadSessionStatusDto();
        var document = new AppointmentDocumentDto();
        _service.CreateUploadSessionByVerificationCodeAsync(DocumentId, Code, "203.0.113.9", input).Returns(created);
        _service.GetUploadSessionByVerificationCodeAsync(DocumentId, Code, SessionId).Returns(status);
        _service.CompleteUploadSessionByVerificationCodeAsync(DocumentId, Code, SessionId).Returns(document);
        var controller = Public(Http());

        (await controller.CreateAsync(DocumentId, Code, input)).ShouldBeSameAs(created);
        (await controller.GetAsync(DocumentId, Code, SessionId)).ShouldBeSameAs(status);
        (await controller.CompleteAsync(DocumentId, Code, SessionId)).ShouldBeSameAs(document);
        await controller.AbortAsync(DocumentId, Code, SessionId);
        await _service.Received(1).AbortUploadSessionByVerificationCodeAsync(DocumentId, Code, SessionId);
    }

    [Theory]
    [InlineData(CaseEvaluationDomainErrorCodes.UploadsTooManyOpenForUser)]
    [InlineData(CaseEvaluationDomainErrorCodes.UploadsStagingQuotaReached)]
    [InlineData(CaseEvaluationDomainErrorCodes.UploadsDiskSpaceLow)]
    public async Task A_refusal_to_wait_carries_Retry_After_on_both_creates(string code)
    {
        _service.CreateUploadSessionAsync(Arg.Any<Guid>(), Arg.Any<AppointmentDocumentUploadSessionCreateDto>())
            .Returns<AppointmentDocumentUploadSessionDto>(_ => throw new BusinessException(code));
        _service.CreateUploadSessionByVerificationCodeAsync(Arg.Any<Guid>(), Arg.Any<Guid>(), Arg.Any<string?>(), Arg.Any<AppointmentDocumentUploadSessionCreateDto>())
            .Returns<AppointmentDocumentUploadSessionDto>(_ => throw new BusinessException(code));
        var input = new AppointmentDocumentUploadSessionCreateDto();

        var signedHttp = Http();
        await Should.ThrowAsync<BusinessException>(() => Signed(signedHttp).CreateAsync(AppointmentId, input));
        signedHttp.Response.Headers.RetryAfter.ToString().ShouldBe("60");

        var publicHttp = Http();
        await Should.ThrowAsync<BusinessException>(() => Public(publicHttp).CreateAsync(DocumentId, Code, input));
        publicHttp.Response.Headers.RetryAfter.ToString().ShouldBe("60");
    }

    [Theory]
    [InlineData(CaseEvaluationDomainErrorCodes.UploadsLargeFilesNotEnabled)]
    [InlineData(CaseEvaluationDomainErrorCodes.UploadsFileTooLarge)]
    [InlineData(CaseEvaluationDomainErrorCodes.UploadsOfficeLimitExceeded)]
    public async Task Any_other_refusal_has_no_Retry_After(string code)
    {
        _service.CreateUploadSessionAsync(Arg.Any<Guid>(), Arg.Any<AppointmentDocumentUploadSessionCreateDto>())
            .Returns<AppointmentDocumentUploadSessionDto>(_ => throw new BusinessException(code));
        var http = Http();

        await Should.ThrowAsync<BusinessException>(() => Signed(http).CreateAsync(AppointmentId, new AppointmentDocumentUploadSessionCreateDto()));

        http.Response.Headers.ContainsKey("Retry-After").ShouldBeFalse();
    }
}
