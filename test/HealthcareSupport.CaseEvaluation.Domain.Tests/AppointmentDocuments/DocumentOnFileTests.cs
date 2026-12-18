using System;
using System.Linq;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// The one "on file" rule for the Panel QME strike list and the AME joint declaration (2026-12-17).
/// Every <see cref="DocumentStatus"/> is walked, so a new status cannot fall into a group by accident.
/// </summary>
public class DocumentOnFileTests
{
    [Theory]
    [InlineData(DocumentStatus.Uploaded, true)]
    [InlineData(DocumentStatus.Accepted, true)]
    [InlineData(DocumentStatus.Pending, true)]
    [InlineData(DocumentStatus.Scanning, true)]
    [InlineData(DocumentStatus.Rejected, false)]
    [InlineData(DocumentStatus.Quarantined, false)]
    [InlineData(DocumentStatus.UploadLost, false)]
    public void A_status_is_on_file_unless_rejected_blocked_or_lost(DocumentStatus status, bool onFile)
    {
        DocumentOnFile.IsOnFile(Row(status)).ShouldBe(onFile);
    }

    [Fact]
    public void Every_status_has_a_decided_answer_and_the_query_form_agrees_with_it()
    {
        var decided = new[]
        {
            DocumentStatus.Uploaded, DocumentStatus.Accepted, DocumentStatus.Pending, DocumentStatus.Scanning,
            DocumentStatus.Rejected, DocumentStatus.Quarantined, DocumentStatus.UploadLost,
        };
        Enum.GetValues<DocumentStatus>().OrderBy(s => s).ShouldBe(decided.OrderBy(s => s),
            "a new DocumentStatus needs a decision here: is a document in it on file?");

        var rows = decided.Select(Row).ToList();
        var byQuery = rows.AsQueryable().Where(DocumentOnFile.Predicate).Select(r => r.Status).ToList();
        byQuery.ShouldBe(rows.Where(DocumentOnFile.IsOnFile).Select(r => r.Status).ToList());
    }

    private static AppointmentDocument Row(DocumentStatus status) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "TEST-doc", "TEST-doc.pdf",
            blobName: "TEST-blob", contentType: "application/pdf", fileSize: 10, uploadedByUserId: Guid.NewGuid())
        {
            Status = status,
        };
}
