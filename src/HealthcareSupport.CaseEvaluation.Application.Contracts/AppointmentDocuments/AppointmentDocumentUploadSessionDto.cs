using System;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>What the client needs to start sending chunks.</summary>
public class AppointmentDocumentUploadSessionDto
{
    public Guid SessionId { get; set; }

    /// <summary>Every chunk is this many bytes, except the last, which is the remainder.</summary>
    public int ChunkSize { get; set; }

    public int TotalChunks { get; set; }
}
