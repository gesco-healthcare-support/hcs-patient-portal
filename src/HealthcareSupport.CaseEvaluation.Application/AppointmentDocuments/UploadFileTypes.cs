using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>What the upload type check decided.</summary>
public enum UploadFileOutcome
{
    /// <summary>The file is one of the accepted types and its bytes agree with its extension.</summary>
    Accepted = 0,

    /// <summary>Too short to be any file of its claimed type (or no bytes at all).</summary>
    Empty = 1,

    /// <summary>The extension is not on the list.</summary>
    TypeNotAccepted = 2,

    /// <summary>The name has no extension, so nothing says what the file is.</summary>
    NoExtension = 3,

    /// <summary>A <c>.zip</c>: refused with its own "upload the files inside" advice.</summary>
    ZipNotAccepted = 4,

    /// <summary>An <c>.xls</c>: refused with its own "save it as .xlsx" advice.</summary>
    XlsNotAccepted = 5,

    /// <summary>The bytes are not the type the extension claims.</summary>
    NotReallyThatType = 6,

    /// <summary>A <c>.docx</c> / <c>.xlsx</c> that carries, or declares, macros.</summary>
    MacroEnabled = 7,

    /// <summary>An Office package with an unusual internal structure (too many parts).</summary>
    UnusualStructure = 8,

    /// <summary>An Office package that declares an unreasonable expanded size.</summary>
    TooExpanded = 9,

    /// <summary>
    /// A text file in an encoding we cannot read (UTF-16 without a byte-order mark, a byte-order mark
    /// followed by an undecodable body, or legacy single-byte text). Refused with advice to save it as
    /// UTF-8, never with "isn't really a text file", because it IS text.
    /// </summary>
    TextEncodingNotSupported = 10,
}

/// <summary>One row of the upload allow-list.</summary>
/// <param name="Label">What the uploader calls it, used in "this isn't really a {0} file".</param>
/// <param name="Extensions">Lower-case, with the dot.</param>
/// <param name="ContentType">The type stored for the file. The browser's own claim is never used.</param>
/// <param name="Header">Does the start of the file look like this type?</param>
/// <param name="Deep">
/// An optional second check on the whole file, run only after the header matched. It returns
/// <see cref="UploadFileOutcome.Accepted"/> or the reason for refusing.
/// </param>
/// <param name="MinimumBytes">Fewer bytes than this is reported as an empty or corrupted file.</param>
/// <param name="OfficeLabel">What the macro / structure messages call the file ("Word document").</param>
/// <param name="DeepReadsOnlyTheHead">
/// True when <paramref name="Deep"/> looks only at the first <see cref="UploadFileTypes.HeadBytes"/>, so it can run on the
/// first chunk of a chunked upload. The Office and compound-file checks read the whole container and cannot.
/// </param>
public sealed record UploadFileType(
    string Label,
    string[] Extensions,
    string ContentType,
    Func<byte[], int, bool> Header,
    Func<Stream, byte[], int, UploadFileOutcome>? Deep = null,
    int MinimumBytes = 4,
    string? OfficeLabel = null,
    bool DeepReadsOnlyTheHead = false);

/// <summary>The verdict, with what the caller needs to build a message or store the file.</summary>
public sealed record UploadFileVerdict(UploadFileOutcome Outcome, string Extension, UploadFileType? Type)
{
    /// <summary>The content type to store for an accepted file; empty otherwise.</summary>
    public string ContentType => Type?.ContentType ?? string.Empty;
}

/// <summary>
/// 2026-12-18 -- the one allow-list for appointment-document uploads (release 1 of the upload
/// rework: PDF, Word, Excel, text and image files, still capped at 10 MB).
///
/// <para><b>Order of checks, and why.</b> (1) the extension, taken as the LAST dot segment and
/// lower-cased, so <c>report.pdf.exe</c> is judged as <c>.exe</c> and refused while
/// <c>report.exe.pdf</c> is judged as <c>.pdf</c>; (2) the size cap, enforced by the caller before
/// this runs; (3) the header must match THAT extension's row, so a program renamed <c>.pdf</c> is
/// refused; (4) the row's deep check, where it has one.</para>
///
/// <para><b>This is a type check, not a malware check.</b> A file whose header is a valid PDF and
/// whose body is something hostile passes here as a PDF. That is by design: every accepted upload
/// is then held and scanned by clamd before it is stored. What this class guarantees is that the
/// bytes are the KIND of file the extension (and so the stored content type) says they are.</para>
///
/// <para>Written so the rule is testable without ABP DI; the app service maps the verdict to a
/// localized message.</para>
/// </summary>
public static class UploadFileTypes
{
    /// <summary>How much of the file the header and text checks look at.</summary>
    public const int HeadBytes = 64 * 1024;

    private const int PdfHeaderWindow = 1024;

    private static readonly HashSet<string> HeicBrands = new(StringComparer.Ordinal)
    {
        "heic", "heix", "heim", "heis", "hevc", "hevx", "mif1", "msf1",
    };

    private static readonly UploadFileType[] Rows =
    {
        new("PDF", new[] { ".pdf" }, "application/pdf", IsPdf),
        new("JPG", new[] { ".jpg", ".jpeg" }, "image/jpeg", IsJpeg),
        new("PNG", new[] { ".png" }, "image/png", IsPng),
        new("TIFF", new[] { ".tif", ".tiff" }, "image/tiff", IsTiff),
        new("HEIC", new[] { ".heic" }, "image/heic", IsHeic, MinimumBytes: 12),
        new(
            "Word",
            new[] { ".docx" },
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            IsZipHeader,
            (stream, _, _) => ToOutcome(OoxmlContainerValidator.Inspect(stream, OoxmlContainerValidator.Word)),
            OfficeLabel: "Word document"),
        new(
            "Excel",
            new[] { ".xlsx" },
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            IsZipHeader,
            (stream, _, _) => ToOutcome(OoxmlContainerValidator.Inspect(stream, OoxmlContainerValidator.Excel)),
            OfficeLabel: "Excel workbook"),
        new(
            "Word",
            new[] { ".doc" },
            "application/msword",
            IsOle2Header,
            (stream, _, _) => CompoundFileDirectory.ContainsStream(stream, "WordDocument")
                ? UploadFileOutcome.Accepted
                : UploadFileOutcome.NotReallyThatType),
        new("text", new[] { ".txt" }, "text/plain", IsAnyHeader, TextDeepCheck, MinimumBytes: 1, DeepReadsOnlyTheHead: true),
    };

    /// <summary>Every accepted extension, lower-case with the dot, for tests and for mirroring in the SPA.</summary>
    public static IReadOnlyList<string> AcceptedExtensions { get; } =
        Rows.SelectMany(r => r.Extensions).ToArray();

    /// <summary>The last dot segment of the name, lower-cased; empty when there is none.</summary>
    public static string ExtensionOf(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return string.Empty;
        }

        return Path.GetExtension(fileName.Trim()).ToLowerInvariant();
    }

    /// <summary>
    /// Decides whether <paramref name="stream"/> is acceptable under the name
    /// <paramref name="fileName"/>. Leaves the stream rewound to the start.
    /// </summary>
    public static UploadFileVerdict Inspect(Stream stream, string? fileName) =>
        InspectCore(stream, fileName, headOnly: false);

    /// <summary>
    /// The extension check alone: is the name's extension on the list? Used when a chunked upload is opened,
    /// before any byte has arrived. Never <see cref="UploadFileOutcome.Accepted"/> for a name that is refused;
    /// an accepted name says only that the extension is on the list.
    /// </summary>
    public static UploadFileVerdict InspectName(string? fileName)
    {
        var extension = ExtensionOf(fileName);
        var type = Rows.FirstOrDefault(r => r.Extensions.Contains(extension));
        return type == null
            ? new UploadFileVerdict(RefusalForExtension(extension), extension, null)
            : new UploadFileVerdict(UploadFileOutcome.Accepted, extension, type);
    }

    /// <summary>
    /// The check the FIRST chunk of a chunked upload gets: the extension, and the header (plus, for plain
    /// text, the content check, which reads only the head). The checks that need the whole file (Office
    /// containers, legacy Word) run at complete. Leaves the stream rewound to the start.
    /// </summary>
    public static UploadFileVerdict InspectHead(Stream stream, string? fileName) =>
        InspectCore(stream, fileName, headOnly: true);

    private static UploadFileVerdict InspectCore(Stream stream, string? fileName, bool headOnly)
    {
        var extension = ExtensionOf(fileName);
        var type = Rows.FirstOrDefault(r => r.Extensions.Contains(extension));
        if (type == null)
        {
            return new UploadFileVerdict(RefusalForExtension(extension), extension, null);
        }

        // 2026-12-18: a stream that cannot seek cannot be read twice, so its content cannot be
        // checked. It is REFUSED (fail closed): accepting it on its extension alone would let any
        // program be stored as, say, a .txt. Every upload path today passes IFormFile.OpenReadStream,
        // which can seek, so no real upload reaches this; it guards a future caller.
        if (!stream.CanSeek)
        {
            return new UploadFileVerdict(UploadFileOutcome.NotReallyThatType, extension, type);
        }

        var buffer = new byte[HeadBytes];
        int read;
        try
        {
            stream.Seek(0, SeekOrigin.Begin);
            read = ReadUpTo(stream, buffer);
            return new UploadFileVerdict(Judge(stream, type, buffer, read, headOnly), extension, type);
        }
        finally
        {
            stream.Seek(0, SeekOrigin.Begin);
        }
    }

    private static UploadFileOutcome Judge(Stream stream, UploadFileType type, byte[] buffer, int read, bool headOnly)
    {
        if (read < type.MinimumBytes)
        {
            return UploadFileOutcome.Empty;
        }

        if (!type.Header(buffer, read))
        {
            return UploadFileOutcome.NotReallyThatType;
        }

        if (type.Deep == null || (headOnly && !type.DeepReadsOnlyTheHead))
        {
            return UploadFileOutcome.Accepted;
        }

        return type.Deep(stream, buffer, read);
    }

    private static UploadFileOutcome RefusalForExtension(string extension) => extension switch
    {
        "" => UploadFileOutcome.NoExtension,
        ".zip" => UploadFileOutcome.ZipNotAccepted,
        ".xls" => UploadFileOutcome.XlsNotAccepted,
        _ => UploadFileOutcome.TypeNotAccepted,
    };

    private static UploadFileOutcome ToOutcome(OoxmlContainerVerdict verdict) => verdict switch
    {
        OoxmlContainerVerdict.Valid => UploadFileOutcome.Accepted,
        OoxmlContainerVerdict.MacroEnabled => UploadFileOutcome.MacroEnabled,
        OoxmlContainerVerdict.TooManyEntries => UploadFileOutcome.UnusualStructure,
        OoxmlContainerVerdict.TooLarge => UploadFileOutcome.TooExpanded,
        _ => UploadFileOutcome.NotReallyThatType,
    };

    private static int ReadUpTo(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = stream.Read(buffer, total, buffer.Length - total);
            if (n == 0)
            {
                break;
            }

            total += n;
        }

        return total;
    }

    // ------------------------------------------------------------------ headers

    private static bool IsPdf(byte[] b, int n)
    {
        // "%PDF-" anywhere in the first 1024 bytes, as the PDF specification allows.
        var window = Math.Min(n, PdfHeaderWindow);
        return b.AsSpan(0, window).IndexOf("%PDF-"u8) >= 0;
    }

    private static bool IsJpeg(byte[] b, int n) => n >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF;

    private static bool IsPng(byte[] b, int n) =>
        n >= 8 && b.AsSpan(0, 8).SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });

    private static bool IsTiff(byte[] b, int n)
    {
        if (n < 4)
        {
            return false;
        }

        // Classic (42) and BigTIFF (43), little- and big-endian.
        var little = b[0] == 0x49 && b[1] == 0x49 && b[3] == 0x00 && (b[2] == 0x2A || b[2] == 0x2B);
        var big = b[0] == 0x4D && b[1] == 0x4D && b[2] == 0x00 && (b[3] == 0x2A || b[3] == 0x2B);
        return little || big;
    }

    private static bool IsHeic(byte[] b, int n)
    {
        if (n < 12 || !b.AsSpan(4, 4).SequenceEqual("ftyp"u8))
        {
            return false;
        }

        // The ftyp box is: size, "ftyp", major brand, minor version, then compatible brands.
        var declared = (long)((b[0] << 24) | (b[1] << 16) | (b[2] << 8) | b[3]) & 0xFFFFFFFFL;
        var end = declared >= 16 && declared < n ? (int)declared : n;
        if (HeicBrands.Contains(Encoding.ASCII.GetString(b, 8, 4)))
        {
            return true;
        }

        for (var offset = 16; offset + 4 <= end; offset += 4)
        {
            if (HeicBrands.Contains(Encoding.ASCII.GetString(b, offset, 4)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsZipHeader(byte[] b, int n) =>
        n >= 4 && b[0] == 0x50 && b[1] == 0x4B && b[2] == 0x03 && b[3] == 0x04;

    private static bool IsOle2Header(byte[] b, int n) =>
        n >= 8 && b.AsSpan(0, 8).SequenceEqual(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });

    /// <summary>Plain text has no magic number; the content check does all the work.</summary>
    private static bool IsAnyHeader(byte[] b, int n) => true;

    // ------------------------------------------------------------------ text

    private static UploadFileOutcome TextDeepCheck(Stream stream, byte[] b, int n)
    {
        // 1. The raw bytes first, before any byte-order-mark handling, so a program that merely
        //    starts with FF FE is still a program.
        if (StartsWithBinaryMagic(b, n, allowBom: true))
        {
            return UploadFileOutcome.NotReallyThatType;
        }

        // 2. UTF-16 with a byte-order mark (Notepad's "Unicode" and "Unicode big endian").
        var bom = Utf16Bom(b, n);
        if (bom != Utf16Order.None)
        {
            return TryScanUtf16(b, 2, n, bom == Utf16Order.BigEndian, n >= HeadBytes, out var hasNul, out _, out _)
                && !hasNul
                ? UploadFileOutcome.Accepted
                : UploadFileOutcome.TextEncodingNotSupported;
        }

        // 3. No byte-order mark. NUL bytes are not UTF-8 text; if the data reads as plain UTF-16 it is
        //    text in the wrong encoding, otherwise it is binary.
        if (Array.IndexOf(b, (byte)0, 0, n) >= 0)
        {
            return LooksLikeBomlessUtf16(b, n)
                ? UploadFileOutcome.TextEncodingNotSupported
                : UploadFileOutcome.NotReallyThatType;
        }

        // 4. Valid UTF-8 (a byte-order mark is fine). When the file is longer than what was read, the
        //    window may end in the middle of a character, which is not an error.
        var decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetDecoder();
        try
        {
            decoder.GetCharCount(b, 0, n, flush: n < HeadBytes);
        }
        catch (DecoderFallbackException)
        {
            // Not UTF-8. Legacy 8-bit text (Windows-1252, Latin-1: Notepad's "ANSI") is still text and
            // is accepted; binary is refused as not text; text with too many high bytes to be Western
            // European 8-bit text is an encoding we cannot read.
            if (!HasNoBinaryControlBytes(b, n))
            {
                return UploadFileOutcome.NotReallyThatType;
            }

            return HighByteShareIsPlausible(b, n)
                ? UploadFileOutcome.Accepted
                : UploadFileOutcome.TextEncodingNotSupported;
        }

        return UploadFileOutcome.Accepted;
    }

    private enum Utf16Order
    {
        None,
        LittleEndian,
        BigEndian,
    }

    private static Utf16Order Utf16Bom(byte[] b, int n)
    {
        if (n >= 2 && b[0] == 0xFF && b[1] == 0xFE)
        {
            return Utf16Order.LittleEndian;
        }

        return n >= 2 && b[0] == 0xFE && b[1] == 0xFF ? Utf16Order.BigEndian : Utf16Order.None;
    }

    /// <summary>
    /// Reads <paramref name="b"/> from <paramref name="start"/> as UTF-16 and reports whether it is
    /// well formed: no unpaired surrogate, and an even byte count unless the window cut the file (then
    /// the odd trailing byte, and a high surrogate whose pair is outside the window, are dropped).
    /// </summary>
    private static bool TryScanUtf16(
        byte[] b, int start, int n, bool bigEndian, bool windowCut, out bool hasNul, out int plain, out int total)
    {
        hasNul = false;
        plain = 0;
        total = 0;
        var end = n;
        if (((end - start) & 1) == 1)
        {
            if (!windowCut)
            {
                return false;
            }

            end--;
        }

        for (var i = start; i < end; i += 2)
        {
            var unit = Utf16Unit(b, i, bigEndian);
            if (unit is >= 0xD800 and <= 0xDBFF)
            {
                if (i + 2 >= end)
                {
                    // A pair cut by the end of the window is fine; at the end of the file it is unpaired.
                    return windowCut;
                }

                var low = Utf16Unit(b, i + 2, bigEndian);
                if (low is < 0xDC00 or > 0xDFFF)
                {
                    return false;
                }

                i += 2;
                total++;
                continue;
            }

            if (unit is >= 0xDC00 and <= 0xDFFF)
            {
                return false;
            }

            hasNul |= unit == 0;
            total++;
            if (unit is 0x09 or 0x0A or 0x0D || (unit >= 0x20 && unit < 0x7F))
            {
                plain++;
            }
        }

        return true;
    }

    private static int Utf16Unit(byte[] b, int i, bool bigEndian) =>
        bigEndian ? (b[i] << 8) | b[i + 1] : (b[i + 1] << 8) | b[i];

    /// <summary>
    /// UTF-16 with no byte-order mark: it must read as well-formed UTF-16 in one byte order, with no
    /// U+0000, and be mostly plain ASCII-range characters. A short or ambiguous file does not qualify
    /// and is treated as binary.
    /// </summary>
    private static bool LooksLikeBomlessUtf16(byte[] b, int n)
    {
        foreach (var bigEndian in new[] { false, true })
        {
            if (TryScanUtf16(b, 0, n, bigEndian, n >= HeadBytes, out var hasNul, out var plain, out var total)
                && !hasNul && total >= 2 && plain * 4 >= total * 3)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The most bytes at or above 0x80 a legacy 8-bit text file may have, as a percentage. Western
    /// European text in Windows-1252 or Latin-1 is overwhelmingly ASCII with the odd accented letter
    /// (even heavy French, Spanish or German prose is well under 15%), so 30% leaves generous room
    /// for short, accent-dense lines while still refusing data that is mostly high bytes: Cyrillic,
    /// Greek or other single-byte alphabets (50% or more), and random binary (about 50%). Bytes 0x81,
    /// 0x8D, 0x8F, 0x90 and 0x9D, undefined in Windows-1252 but mapped by Latin-1, are NOT refused.
    /// </summary>
    public const int MaxLegacyTextHighBytePercent = 30;

    /// <summary>
    /// The share cap above is applied only to a window of at least this many bytes. A shorter file
    /// (a single accented word, or "Cafe: ca va" written with its accents) can legitimately be
    /// mostly accented letters, and has no room for a meaningful binary payload: it is still
    /// virus-checked by clamd, and the NUL and control-byte rules, which apply at every size,
    /// already refuse binary-looking content.
    /// </summary>
    public const int MinBytesForLegacyTextShareCheck = 256;

    private static bool HighByteShareIsPlausible(byte[] b, int n)
    {
        var high = 0;
        for (var i = 0; i < n; i++)
        {
            if (b[i] >= 0x80)
            {
                high++;
            }
        }

        return n < MinBytesForLegacyTextShareCheck || high * 100 <= n * MaxLegacyTextHighBytePercent;
    }

    private static bool HasNoBinaryControlBytes(byte[] b, int n)
    {
        for (var i = 0; i < n; i++)
        {
            var value = b[i];
            if ((value < 0x20 && value is not (0x09 or 0x0A or 0x0C or 0x0D)) || value == 0x7F)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The well-known headers of the kinds of file (programs, archives, scripts) most often renamed to <c>.txt</c>. A real program
    /// or archive would also fail the NUL / UTF-8 test below, so this is belt and braces and makes
    /// the refusal certain even for a file that happens to survive that.
    ///
    /// <para><c>MZ</c> alone is two ordinary letters (initials, a code), so it counts only when the
    /// byte after it is not printable text. A real DOS / Windows program header always has one.</para>
    /// </summary>
    private static bool StartsWithBinaryMagic(byte[] b, int n, bool allowBom = false)
    {
        // A byte-order mark in front of a program does not hide it: judge what follows the mark. After
        // a mark real UTF-16 text never has two raw ASCII letters "MZ" in a row, so that alone refuses.
        if (allowBom && Utf16Bom(b, n) != Utf16Order.None)
        {
            var tail = b.AsSpan(2, n - 2).ToArray();
            return (tail.Length >= 2 && tail[0] == (byte)'M' && tail[1] == (byte)'Z')
                || StartsWithBinaryMagic(tail, tail.Length);
        }

        if (n >= 4 && b[0] == 0x7F && b[1] == (byte)'E' && b[2] == (byte)'L' && b[3] == (byte)'F')
        {
            return true;
        }

        if (n >= 4 && b[0] == (byte)'%' && b[1] == (byte)'P' && b[2] == (byte)'D' && b[3] == (byte)'F')
        {
            return true;
        }

        // Every zip signature is PK followed by 03 04, 05 06 or 07 08.
        if (n >= 4 && b[0] == 0x50 && b[1] == 0x4B && (b[2] == 0x03 || b[2] == 0x05 || b[2] == 0x07) && b[3] < 0x09)
        {
            return true;
        }

        if (IsOle2Header(b, n))
        {
            return true;
        }

        // A script with an interpreter line. Nothing here ever runs it, but a text upload that
        // announces an interpreter is not a text document, and no real note starts that way.
        if (n >= 2 && b[0] == (byte)'#' && b[1] == (byte)'!')
        {
            return true;
        }

        return n >= 3 && b[0] == (byte)'M' && b[1] == (byte)'Z' && !IsPlainTextByte(b[2]);
    }

    private static bool IsPlainTextByte(byte value) =>
        value is 0x09 or 0x0A or 0x0D || (value >= 0x20 && value < 0x7F);
}
