using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// What an Office Open XML upload (<c>.docx</c> or <c>.xlsx</c>) turned out to be.
/// </summary>
public enum OoxmlContainerVerdict
{
    /// <summary>A structurally valid package of the expected kind with no VBA project.</summary>
    Valid = 0,

    /// <summary>Not a readable zip at all, whatever the extension or the PK header claimed.</summary>
    NotAZip = 1,

    /// <summary>
    /// Carries a <c>vbaProject.bin</c>, or declares a macro-enabled main part. A <c>.docm</c> or
    /// <c>.xlsm</c> renamed to the allowed extension lands here.
    /// </summary>
    MacroEnabled = 2,

    /// <summary>More entries than any real document has.</summary>
    TooManyEntries = 3,

    /// <summary>Declared uncompressed size beyond the ceiling.</summary>
    TooLarge = 4,

    /// <summary>A readable zip that is some other kind of package (or no Office package at all).</summary>
    WrongDocumentKind = 5,
}

/// <summary>
/// 2026-12-18 -- the container rule behind both the <c>.docx</c> and the <c>.xlsx</c> upload check.
/// Generalised from the original Word-only validator: every limit and every verdict it had is kept,
/// and the main part and its content type are now parameters.
///
/// <para><b>Why a magic-byte check is not enough.</b> OOXML is a ZIP container, so its first four
/// bytes are <c>PK\x03\x04</c>, identical to every other archive. Establishing "this is really a
/// Word / Excel file" means looking at the parts inside.</para>
///
/// <para><b>Why this cannot be a zip bomb.</b> The entry pass reads only the central directory:
/// names and DECLARED uncompressed sizes. Nothing is decompressed there. The single exception is the
/// small <c>[Content_Types].xml</c> part, read through a hard byte cap, so a lying size header can
/// cost at most <see cref="MaxContentTypesBytes"/> of work, and parsed with DTDs prohibited and no
/// resolver.</para>
///
/// <para><b>What this does NOT establish.</b> That the file is safe. It is a type check. The
/// virus check that every upload also goes through (clamd, with macro blocking) is the malware
/// control; this one only makes sure the file really is the kind the extension claims.</para>
/// </summary>
public static class OoxmlContainerValidator
{
    /// <summary>Beyond any real document; an Office file is typically well under 100 entries.</summary>
    public const int MaxEntries = 512;

    /// <summary>Ten times the 10 MB upload cap, so legitimate compressible documents pass.</summary>
    public const long MaxDeclaredBytes = 100L * 1024 * 1024;

    /// <summary>
    /// How many times its own length a package may declare itself to expand to, once the file is bigger than
    /// <see cref="MaxDeclaredBytes"/> / this factor. A file of 10 MB or less keeps the flat
    /// <see cref="MaxDeclaredBytes"/>; a 2 GB .docx (chunked upload) is judged against 10 times its own size,
    /// so a large legitimate file is not refused for being large, while a small file still cannot claim an
    /// unreasonable expansion.
    /// </summary>
    public const int ExpansionFactor = 10;

    /// <summary>The content-types part of a real package is a few KB; this is generous.</summary>
    public const int MaxContentTypesBytes = 256 * 1024;

    /// <summary>The Word main part and its content type.</summary>
    public static readonly OoxmlKind Word = new(
        MainPart: "word/document.xml",
        MainContentType: "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml",
        RequireDeclaredMainType: false);

    /// <summary>The Excel main part and its content type.</summary>
    public static readonly OoxmlKind Excel = new(
        MainPart: "xl/workbook.xml",
        MainContentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml",
        RequireDeclaredMainType: true);

    private const string VbaProjectEntryName = "vbaProject.bin";
    private const string ContentTypesEntryName = "[Content_Types].xml";

    /// <summary>
    /// Inspects the container and returns a verdict. Leaves <paramref name="stream"/> rewound to the
    /// start so the caller can go on to store the file.
    /// </summary>
    public static OoxmlContainerVerdict Inspect(Stream stream, OoxmlKind kind)
    {
        if (stream == null)
        {
            return OoxmlContainerVerdict.NotAZip;
        }

        try
        {
            if (stream.CanSeek)
            {
                stream.Seek(0, SeekOrigin.Begin);
            }

            // Before the archive object exists: ZipArchive reads the WHOLE central directory into memory when it is
            // opened, so a 2 GB file listing millions of tiny entries would cost api memory. The directory's own
            // summary (end record) says how many entries and how many bytes it has, and is read from the tail.
            if (stream.CanSeek && DirectoryIsTooBig(stream))
            {
                return OoxmlContainerVerdict.TooManyEntries;
            }

            using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);

            if (archive.Entries.Count > MaxEntries)
            {
                return OoxmlContainerVerdict.TooManyEntries;
            }

            // The ceiling follows the file, never below the flat limit: 10 MB or less is judged exactly as before.
            var maxDeclared = stream.CanSeek
                ? Math.Max(MaxDeclaredBytes, stream.Length * ExpansionFactor)
                : MaxDeclaredBytes;
            return InspectEntries(archive, kind, maxDeclared);
        }
        catch (InvalidDataException)
        {
            return OoxmlContainerVerdict.NotAZip;
        }
        finally
        {
            // No null check: a null stream returned above, before the try.
            if (stream.CanSeek)
            {
                stream.Seek(0, SeekOrigin.Begin);
            }
        }
    }

    /// <summary>The central directory of a real Office package is a few KB; this is far beyond any.</summary>
    public const int MaxDirectoryBytes = 4 * 1024 * 1024;

    private const uint EndRecordSignature = 0x06054B50;
    private const uint Zip64LocatorSignature = 0x07064B50;
    private const uint Zip64EndRecordSignature = 0x06064B50;
    private const int EndRecordLength = 22;
    private const int MaxCommentBytes = ushort.MaxValue;

    /// <summary>
    /// Reads only the tail of the file (the end-of-central-directory record, and its Zip64 form when the plain one
    /// says "see Zip64") and answers whether the directory claims more than <see cref="MaxEntries"/> entries or
    /// more than <see cref="MaxDirectoryBytes"/> bytes. False when the end record cannot be found or read: the
    /// archive open then fails as it always did and the file is judged not a zip. Reads a fixed few KB at most.
    /// </summary>
    private static bool DirectoryIsTooBig(Stream stream)
    {
        var length = stream.Length;
        if (length < EndRecordLength)
        {
            return false;
        }

        var tailLength = (int)Math.Min(length, EndRecordLength + MaxCommentBytes);
        var tail = new byte[tailLength];
        stream.Seek(length - tailLength, SeekOrigin.Begin);
        stream.ReadExactly(tail, 0, tailLength);

        var at = -1;
        for (var i = tailLength - EndRecordLength; i >= 0; i--)
        {
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i)) == EndRecordSignature)
            {
                at = i;
                break;
            }
        }

        if (at < 0)
        {
            return false;
        }

        long entries = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(at + 10));
        long directoryBytes = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(at + 12));
        var sayZip64 = entries == ushort.MaxValue || directoryBytes == uint.MaxValue;
        if (sayZip64 && at >= 20
            && System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(at - 20)) == Zip64LocatorSignature)
        {
            var recordOffset = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(tail.AsSpan(at - 20 + 8));
            if (recordOffset < 0 || recordOffset + 56 > length)
            {
                return true;
            }

            var record = new byte[56];
            stream.Seek(recordOffset, SeekOrigin.Begin);
            stream.ReadExactly(record, 0, record.Length);
            if (System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(record) != Zip64EndRecordSignature)
            {
                return true;
            }

            entries = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(32));
            directoryBytes = System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(record.AsSpan(40));
        }

        return entries > MaxEntries || directoryBytes > MaxDirectoryBytes;
    }

    /// <summary>
    /// The per-entry pass, split out of <see cref="Inspect"/> so neither method exceeds the
    /// project's cognitive-complexity ceiling. Returns on the first disqualifying entry.
    /// </summary>
    private static OoxmlContainerVerdict InspectEntries(ZipArchive archive, OoxmlKind kind, long maxDeclaredBytes)
    {
        long declaredTotal = 0;
        ZipArchiveEntry? contentTypes = null;
        var hasMainPart = false;

        foreach (var entry in archive.Entries)
        {
            // Zip paths are '/'-separated by spec, but hostile archives do as they please.
            var name = entry.FullName.Replace('\\', '/');

            // Checked on the ENTRY NAME, wherever it sits in the package. A macro-enabled file
            // renamed to the allowed extension is caught here, which is the whole reason for
            // opening it.
            if (name.EndsWith(VbaProjectEntryName, StringComparison.OrdinalIgnoreCase))
            {
                return OoxmlContainerVerdict.MacroEnabled;
            }

            // entry.Length is the DECLARED uncompressed size from the central directory. Reading it
            // decompresses nothing.
            declaredTotal += entry.Length;
            if (declaredTotal > maxDeclaredBytes)
            {
                return OoxmlContainerVerdict.TooLarge;
            }

            if (string.Equals(name, ContentTypesEntryName, StringComparison.OrdinalIgnoreCase))
            {
                contentTypes = entry;
            }
            else if (string.Equals(name, kind.MainPart, StringComparison.OrdinalIgnoreCase))
            {
                hasMainPart = true;
            }
        }

        // Both are mandatory in an Office package. Missing either means this is some other archive
        // wearing the extension -- a renamed .xlsx for a .docx, or a plain zip of anything.
        if (contentTypes == null || !hasMainPart)
        {
            return OoxmlContainerVerdict.WrongDocumentKind;
        }

        return InspectMainContentType(contentTypes, kind);
    }

    /// <summary>
    /// Reads what the package declares its main part to be. A macro-enabled package declares
    /// <c>...macroEnabled.main+xml</c> (and a template declares <c>...template.main+xml</c>), so a
    /// macro-free <c>.docm</c> / <c>.xlsm</c> that has no <c>vbaProject.bin</c> yet is still caught
    /// here.
    ///
    /// <para>For Word the declaration is only judged when present, because the check predates this
    /// class and uploads that were accepted before must still be (the zip is never opened by this
    /// system, so an undeclared main part is not an exploit). For Excel there is no history, so the
    /// declaration is required.</para>
    /// </summary>
    private static OoxmlContainerVerdict InspectMainContentType(ZipArchiveEntry contentTypes, OoxmlKind kind)
    {
        string? declared;
        try
        {
            declared = ReadDeclaredContentType(contentTypes, "/" + kind.MainPart);
        }
        catch (XmlException)
        {
            return OoxmlContainerVerdict.WrongDocumentKind;
        }
        catch (InvalidOperationException)
        {
            // The part was larger than a real content-types part can be.
            return OoxmlContainerVerdict.TooLarge;
        }

        if (declared == null)
        {
            return kind.RequireDeclaredMainType
                ? OoxmlContainerVerdict.WrongDocumentKind
                : OoxmlContainerVerdict.Valid;
        }

        if (declared.Contains("macroEnabled", StringComparison.OrdinalIgnoreCase))
        {
            return OoxmlContainerVerdict.MacroEnabled;
        }

        return string.Equals(declared, kind.MainContentType, StringComparison.OrdinalIgnoreCase)
            ? OoxmlContainerVerdict.Valid
            : OoxmlContainerVerdict.WrongDocumentKind;
    }

    private static string? ReadDeclaredContentType(ZipArchiveEntry contentTypes, string partName)
    {
        using var raw = contentTypes.Open();
        using var bounded = new MemoryStream();
        var buffer = new byte[8192];
        int read;
        while ((read = raw.Read(buffer, 0, buffer.Length)) > 0)
        {
            bounded.Write(buffer, 0, read);

            // The declared length is not trusted: stop on what actually decompresses.
            if (bounded.Length > MaxContentTypesBytes)
            {
                throw new InvalidOperationException("Content types part is larger than any real package's.");
            }
        }

        bounded.Position = 0;
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxContentTypesBytes,
        };

        using var reader = XmlReader.Create(new StreamReader(bounded, Encoding.UTF8, true), settings);
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element
                && string.Equals(reader.LocalName, "Override", StringComparison.Ordinal)
                && string.Equals(reader.GetAttribute("PartName"), partName, StringComparison.OrdinalIgnoreCase))
            {
                return reader.GetAttribute("ContentType");
            }
        }

        return null;
    }
}

/// <summary>
/// The Office package kinds the upload check knows. <paramref name="RequireDeclaredMainType"/> is
/// <c>false</c> only for Word, to keep behaving as it did before the check was generalised.
/// </summary>
public sealed record OoxmlKind(string MainPart, string MainContentType, bool RequireDeclaredMainType);
