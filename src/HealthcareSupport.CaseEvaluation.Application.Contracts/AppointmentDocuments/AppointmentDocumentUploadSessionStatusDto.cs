using System;
using System.Collections.Generic;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>Where an upload stands, for resuming it after a dropped connection or a page reload.</summary>
public class AppointmentDocumentUploadSessionStatusDto
{
    public Guid SessionId { get; set; }

    public UploadSessionStatus Status { get; set; }

    public string FileName { get; set; } = string.Empty;

    public long FileSize { get; set; }

    public int ChunkSize { get; set; }

    public int TotalChunks { get; set; }

    /// <summary>Indexes of the chunks that have arrived.</summary>
    public List<int> ReceivedChunks { get; set; } = new();

    /// <summary>Indexes of the chunks still to send: the client sends exactly these.</summary>
    public List<int> MissingChunks { get; set; } = new();
}
