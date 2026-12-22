using System;
using HealthcareSupport.CaseEvaluation.Controllers.AppointmentDocuments;
using Microsoft.AspNetCore.Http;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.HttpApiHost;

/// <summary>
/// What the host's per-code and per-address limiter counts on the emailed-link chunked upload (release 2),
/// driven with the controller's REAL route templates so moving a route, or loosening the predicate, fails here.
/// </summary>
/// <remarks>
/// A 2 GB file is 239 chunk requests, so those must not spend the 5-per-hour budget. Opening a session is the one
/// counted request per file; finishing it is not, or each big file would cost two of the five.
/// </remarks>
public class ChunkedUploadRateLimitRoutesTests
{
    private static readonly Guid DocumentId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Code = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid SessionId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static string Base() => "/" + UploadSessionRoutes.Anonymous
        .Replace("{documentId}", DocumentId.ToString())
        .Replace("{verificationCode}", Code.ToString());

    private static string Tail(string template) => template
        .Replace("{sessionId}", SessionId.ToString())
        .Replace("{index}", "7");

    private static DefaultHttpContext Request(string method, string path) =>
        new() { Request = { Method = method, Path = path } };

    [Fact]
    public void Opening_a_session_is_counted_against_the_code_and_address_budget()
    {
        CaseEvaluationHttpApiHostModule.IsDocumentUploadByCodePath(Request("POST", Base())).ShouldBeTrue();
    }

    [Fact]
    public void Chunk_PUTs_are_not_counted()
    {
        CaseEvaluationHttpApiHostModule.IsDocumentUploadByCodePath(
            Request("PUT", Base() + "/" + Tail(UploadSessionRoutes.Chunk))).ShouldBeFalse();
    }

    [Fact]
    public void Complete_is_not_counted()
    {
        CaseEvaluationHttpApiHostModule.IsDocumentUploadByCodePath(
            Request("POST", Base() + "/" + Tail(UploadSessionRoutes.Complete))).ShouldBeFalse();
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("DELETE")]
    public void Status_and_abort_are_not_counted(string method)
    {
        CaseEvaluationHttpApiHostModule.IsDocumentUploadByCodePath(
            Request(method, Base() + "/" + SessionId)).ShouldBeFalse();
    }

    [Fact]
    public void The_single_request_upload_by_code_is_still_counted()
    {
        var path = $"/api/public/appointment-documents/{DocumentId}/upload-by-code/{Code}";

        CaseEvaluationHttpApiHostModule.IsDocumentUploadByCodePath(Request("POST", path)).ShouldBeTrue();
    }

    [Fact]
    public void Opening_a_session_is_counted_in_the_codes_own_bucket()
    {
        CaseEvaluationHttpApiHostModule.ResolveDocumentUploadPartitionKey(Request("POST", Base()))
            .ShouldBe($"code:{Code}");
    }
}
