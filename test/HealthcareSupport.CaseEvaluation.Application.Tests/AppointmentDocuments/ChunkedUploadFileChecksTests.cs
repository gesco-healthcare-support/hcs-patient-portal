using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using Shouldly;
using Xunit;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// The file checks the chunked upload (release 2) leans on: the name check at session create, the head check on the
/// first chunk, and the Office container check's size bound on an assembled file.
/// </summary>
public class ChunkedUploadFileChecksTests
{
    private static readonly byte[] PdfHead = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj<<>>endobj\n%%EOF");
    private static readonly byte[] ProgramHead = Encoding.ASCII.GetBytes("MZ\x90\0\x03\0\0\0\x04\0\0\0\xFF\xFF\0\0");

    [Theory]
    [InlineData("TEST-a.pdf")]
    [InlineData("TEST-a.DOCX")]
    [InlineData("TEST-a.jpeg")]
    [InlineData("TEST-a.txt")]
    public void A_name_with_an_allowed_extension_passes_the_name_check(string name)
    {
        UploadFileTypes.InspectName(name).Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Theory]
    [InlineData("TEST-a.exe", UploadFileOutcome.TypeNotAccepted)]
    [InlineData("TEST-a.zip", UploadFileOutcome.ZipNotAccepted)]
    [InlineData("TEST-a.xls", UploadFileOutcome.XlsNotAccepted)]
    [InlineData("TEST-noextension", UploadFileOutcome.NoExtension)]
    [InlineData("TEST-a.pdf.exe", UploadFileOutcome.TypeNotAccepted)]
    public void A_refused_extension_is_refused_at_the_name_check_with_the_release_1_outcome(string name, UploadFileOutcome expected)
    {
        UploadFileTypes.InspectName(name).Outcome.ShouldBe(expected);
    }

    [Fact]
    public void The_head_check_accepts_a_real_pdf_start_and_refuses_a_program_renamed_pdf()
    {
        UploadFileTypes.InspectHead(new MemoryStream(PdfHead), "TEST-a.pdf").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        UploadFileTypes.InspectHead(new MemoryStream(ProgramHead), "TEST-a.pdf").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void The_head_check_refuses_a_program_renamed_txt_because_the_text_check_reads_only_the_head()
    {
        UploadFileTypes.InspectHead(new MemoryStream(ProgramHead), "TEST-a.txt").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        UploadFileTypes.InspectHead(new MemoryStream(Encoding.UTF8.GetBytes("plain words")), "TEST-a.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void The_head_check_leaves_the_whole_file_checks_for_complete_and_rewinds_the_stream()
    {
        // The start of a .docx is just a zip header: the container is judged at complete, when the file is whole.
        var zipHead = new MemoryStream(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0, 0, 0, 0, 0, 0, 0, 0 });

        UploadFileTypes.InspectHead(zipHead, "TEST-a.docx").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        UploadFileTypes.Inspect(zipHead, "TEST-a.docx").Outcome.ShouldNotBe(UploadFileOutcome.Accepted, "the full check judges the container");
        zipHead.Position.ShouldBe(0);
    }

    [Fact]
    public void A_header_that_is_not_the_claimed_type_is_refused_by_the_head_check_for_office_files_too()
    {
        UploadFileTypes.InspectHead(new MemoryStream(PdfHead), "TEST-a.docx").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    // ---------------------------------------------------------------- the zip-bomb shape

    /// <summary>
    /// A real, tiny package whose CENTRAL DIRECTORY then claims each entry expands to about 2 GB: the shape of a zip
    /// bomb, built from bytes in the test. Nothing is inflated to read it.
    /// </summary>
    private static byte[] BombShapedDocx(int entriesDeclaringTwoGigabytes)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
                writer.Write(text);
            }

            Add("[Content_Types].xml", "<Types/>");
            Add("word/document.xml", "<document/>");
            for (var i = 0; i < entriesDeclaringTwoGigabytes; i++)
            {
                Add($"word/media/TEST-{i}.bin", "x");
            }
        }

        var bytes = buffer.ToArray();
        // Central directory file header: signature PK 01 02, uncompressed size at offset 24 (4 bytes, little endian).
        for (var i = 0; i + 28 < bytes.Length; i++)
        {
            if (bytes[i] == 0x50 && bytes[i + 1] == 0x4B && bytes[i + 2] == 0x01 && bytes[i + 3] == 0x02)
            {
                BitConverter.GetBytes(0x7FFFFFFFu).CopyTo(bytes, i + 24);
            }
        }

        return bytes;
    }

    [Fact]
    public void A_tiny_docx_declaring_gigabytes_is_refused_quickly_without_being_inflated()
    {
        var bomb = BombShapedDocx(entriesDeclaringTwoGigabytes: 3);
        bomb.Length.ShouldBeLessThan(10_000, "the file really is tiny");

        var clock = Stopwatch.StartNew();
        var verdict = UploadFileTypes.Inspect(new MemoryStream(bomb), "TEST-bomb.docx");
        clock.Stop();

        verdict.Outcome.ShouldBe(UploadFileOutcome.TooExpanded);
        clock.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(2), "judged from the central directory, nothing inflated");
    }

    [Fact]
    public void The_same_bomb_shape_is_refused_as_an_xlsx_too()
    {
        var verdict = UploadFileTypes.Inspect(new MemoryStream(BombShapedDocx(3)), "TEST-bomb.xlsx");

        verdict.Outcome.ShouldBe(UploadFileOutcome.TooExpanded);
    }

    // ---------------------------------------------------------------- a huge directory must not be loaded

    private static byte[] EndRecord(ushort entries, uint directoryBytes)
    {
        var record = new byte[22];
        BitConverter.GetBytes(0x06054B50u).CopyTo(record, 0);
        BitConverter.GetBytes(entries).CopyTo(record, 8);
        BitConverter.GetBytes(entries).CopyTo(record, 10);
        BitConverter.GetBytes(directoryBytes).CopyTo(record, 12);
        return record;
    }

    /// <summary>100 bytes that start like a zip entry, so the header check passes and the directory check is what speaks.</summary>
    private static byte[] ZipStart()
    {
        var start = new byte[100];
        start[0] = 0x50;
        start[1] = 0x4B;
        start[2] = 0x03;
        start[3] = 0x04;
        return start;
    }

    private static byte[] Concat(params byte[][] parts)
    {
        using var all = new MemoryStream();
        foreach (var part in parts)
        {
            all.Write(part);
        }

        return all.ToArray();
    }

    [Fact]
    public void A_file_whose_end_record_claims_sixty_thousand_entries_is_refused_from_that_record_alone()
    {
        // A zip-like start, then an end record: opening this as an archive would fail as "not a zip", so a
        // different verdict proves the refusal came from the tail, before any archive object was built.
        var file = Concat(ZipStart(), EndRecord(entries: 60_000, directoryBytes: 100));

        UploadFileTypes.Inspect(new MemoryStream(file), "TEST-many.docx").Outcome.ShouldBe(UploadFileOutcome.UnusualStructure);
    }

    [Fact]
    public void A_directory_claiming_gigabytes_is_refused_without_being_read()
    {
        var file = Concat(ZipStart(), EndRecord(entries: 3, directoryBytes: 0x7FFFFFFF));

        UploadFileTypes.Inspect(new MemoryStream(file), "TEST-bigdir.xlsx").Outcome.ShouldBe(UploadFileOutcome.UnusualStructure);
    }

    [Fact]
    public void The_zip64_form_is_read_too_so_five_million_entries_in_a_big_file_are_refused()
    {
        var zip64Record = new byte[56];
        BitConverter.GetBytes(0x06064B50u).CopyTo(zip64Record, 0);
        BitConverter.GetBytes(5_000_000L).CopyTo(zip64Record, 32);
        BitConverter.GetBytes(5_000_000L).CopyTo(zip64Record, 24);
        BitConverter.GetBytes(300_000_000L).CopyTo(zip64Record, 40);
        var locator = new byte[20];
        BitConverter.GetBytes(0x07064B50u).CopyTo(locator, 0);
        BitConverter.GetBytes(100L).CopyTo(locator, 8); // the zip64 record follows the 100-byte start
        BitConverter.GetBytes(1u).CopyTo(locator, 16);
        var file = Concat(ZipStart(), zip64Record, locator, EndRecord(entries: ushort.MaxValue, directoryBytes: uint.MaxValue));

        UploadFileTypes.Inspect(new MemoryStream(file), "TEST-zip64.docx").Outcome.ShouldBe(UploadFileOutcome.UnusualStructure);
    }

    [Fact]
    public void A_real_small_package_still_gets_through_the_end_record_check()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("[Content_Types].xml").Open(), Encoding.UTF8))
            {
                w.Write("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
                    + "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/></Types>");
            }

            using (var w = new StreamWriter(zip.CreateEntry("word/document.xml").Open(), Encoding.UTF8))
            {
                w.Write("<document/>");
            }
        }

        UploadFileTypes.Inspect(new MemoryStream(buffer.ToArray()), "TEST-real.docx").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void The_declared_size_bound_is_the_flat_100_MB_for_small_files_and_ten_times_the_file_beyond_that()
    {
        OoxmlContainerValidator.MaxDeclaredBytes.ShouldBe(100L * 1024 * 1024);
        OoxmlContainerValidator.ExpansionFactor.ShouldBe(10);
        // A file of 10 MB or less: max(100 MB, 10 x length) is exactly the old 100 MB.
        Math.Max(OoxmlContainerValidator.MaxDeclaredBytes, 10L * 1024 * 1024 * OoxmlContainerValidator.ExpansionFactor)
            .ShouldBe(OoxmlContainerValidator.MaxDeclaredBytes);
        // A 2 GB file is judged against 20 GB, not 100 MB.
        Math.Max(OoxmlContainerValidator.MaxDeclaredBytes, 2_000_000_000L * OoxmlContainerValidator.ExpansionFactor)
            .ShouldBe(20_000_000_000L);
    }
}
