using System.IO;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Item G (2026-08-22) -- what a <c>.docx</c> upload turned out to be.
/// </summary>
public enum DocxContainerVerdict
{
    /// <summary>A structurally valid WordprocessingML package with no VBA project.</summary>
    Valid = 0,

    /// <summary>Not a readable zip at all, whatever the extension or the PK header claimed.</summary>
    NotAZip = 1,

    /// <summary>Carries a <c>vbaProject.bin</c>. A macro-enabled file renamed to .docx lands here.</summary>
    MacroEnabled = 2,

    /// <summary>More entries than any real document has.</summary>
    TooManyEntries = 3,

    /// <summary>Declared uncompressed size beyond the ceiling.</summary>
    TooLarge = 4,

    /// <summary>A readable zip that is missing the parts every Word document must have.</summary>
    NotWordDocument = 5,
}

/// <summary>
/// Item G (2026-08-22) -- decides whether an uploaded <c>.docx</c> really is a Word document that
/// carries no macro.
///
/// <para>Extracted from <c>AppointmentDocumentsAppService</c> so the RULE is testable without
/// standing up ABP DI, which is the same shape items C and D settled on. 2026-12-18: the rule itself
/// now lives in <see cref="OoxmlContainerValidator"/>, shared with the <c>.xlsx</c> check; this class
/// stays as the Word entry point and keeps every limit and verdict it always had.</para>
/// </summary>
public static class DocxContainerValidator
{
    /// <summary>Beyond any real document; a Word file is typically well under 100 entries.</summary>
    public const int MaxEntries = OoxmlContainerValidator.MaxEntries;

    /// <summary>Ten times the 10 MB upload cap, so legitimate compressible documents pass.</summary>
    public const long MaxDeclaredBytes = OoxmlContainerValidator.MaxDeclaredBytes;

    /// <summary>
    /// Inspects the container and returns a verdict. Leaves <paramref name="stream"/> rewound to the
    /// start so the caller can go on to store the file.
    /// </summary>
    public static DocxContainerVerdict Inspect(Stream stream) =>
        OoxmlContainerValidator.Inspect(stream, OoxmlContainerValidator.Word) switch
        {
            OoxmlContainerVerdict.Valid => DocxContainerVerdict.Valid,
            OoxmlContainerVerdict.NotAZip => DocxContainerVerdict.NotAZip,
            OoxmlContainerVerdict.MacroEnabled => DocxContainerVerdict.MacroEnabled,
            OoxmlContainerVerdict.TooManyEntries => DocxContainerVerdict.TooManyEntries,
            OoxmlContainerVerdict.TooLarge => DocxContainerVerdict.TooLarge,
            _ => DocxContainerVerdict.NotWordDocument,
        };
}
