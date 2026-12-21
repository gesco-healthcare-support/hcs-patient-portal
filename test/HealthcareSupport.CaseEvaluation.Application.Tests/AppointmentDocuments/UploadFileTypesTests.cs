using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Shouldly;
using Xunit;
using static HealthcareSupport.CaseEvaluation.AppointmentDocuments.UploadFileSamples;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// 2026-12-18 -- the upload allow-list (PDF, Word, Excel, text, TIFF, JPG, PNG, HEIC) and the
/// anti-bypass cases behind it. Pure unit tests: every file is built in memory, nothing is
/// committed as a binary and nothing is real data.
///
/// <para><b>A type check is not a malware check.</b> Several cases below show a file that this check
/// ACCEPTS because it really is the kind of file it claims to be, and that is correct: every
/// accepted upload is then held and scanned by clamd before it is stored. The tests say so where it
/// matters.</para>
/// </summary>
public class UploadFileTypesTests
{
    private static UploadFileVerdict Inspect(Stream stream, string fileName)
    {
        using (stream)
        {
            return UploadFileTypes.Inspect(stream, fileName);
        }
    }

    // ------------------------------------------------------------------ every allowed type

    [Theory]
    [InlineData("report.pdf", "application/pdf")]
    [InlineData("photo.jpg", "image/jpeg")]
    [InlineData("photo.jpeg", "image/jpeg")]
    [InlineData("scan.png", "image/png")]
    [InlineData("scan.tif", "image/tiff")]
    [InlineData("scan.tiff", "image/tiff")]
    [InlineData("phone.heic", "image/heic")]
    [InlineData("letter.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("sheet.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("old-letter.doc", "application/msword")]
    [InlineData("notes.txt", "text/plain")]
    public void Every_allowed_type_has_its_own_stored_content_type(string fileName, string expected)
    {
        var verdict = Inspect(SampleFor(fileName), fileName);

        verdict.Outcome.ShouldBe(UploadFileOutcome.Accepted);
        verdict.ContentType.ShouldBe(expected);
    }

    [Fact]
    public void The_accepted_extensions_are_exactly_the_decided_list()
    {
        UploadFileTypes.AcceptedExtensions.OrderBy(e => e).ShouldBe(
            new[] { ".doc", ".docx", ".heic", ".jpeg", ".jpg", ".pdf", ".png", ".tif", ".tiff", ".txt", ".xlsx" });
    }

    [Theory]
    [InlineData("REPORT.PDF")]
    [InlineData("Scan.JpG")]
    [InlineData("  padded.pdf  ")]
    public void The_extension_is_judged_lower_cased_and_trimmed(string fileName)
    {
        var sample = fileName.Trim().ToLowerInvariant().EndsWith(".jpg") ? Jpeg() : SamplePdf();
        Inspect(sample, fileName).Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    private static MemoryStream SampleFor(string fileName) => Path.GetExtension(fileName) switch
    {
        ".pdf" => SamplePdf(),
        ".jpg" or ".jpeg" => Jpeg(),
        ".png" => Png(),
        ".tif" or ".tiff" => TiffLittle(),
        ".heic" => Heic(),
        ".docx" => Docx(),
        ".xlsx" => Xlsx(),
        ".doc" => WordCfb(),
        ".txt" => Utf8("A short synthetic note.\n"),
        _ => throw new ArgumentOutOfRangeException(nameof(fileName)),
    };

    // ------------------------------------------------------------------ refused families

    [Theory]
    [InlineData("program.exe")]
    [InlineData("setup.msi")]
    [InlineData("run.bat")]
    [InlineData("run.cmd")]
    [InlineData("run.ps1")]
    [InlineData("run.sh")]
    [InlineData("run.js")]
    [InlineData("run.vbs")]
    [InlineData("page.html")]
    [InlineData("page.htm")]
    [InlineData("drawing.svg")]
    [InlineData("pack.7z")]
    [InlineData("pack.rar")]
    [InlineData("pack.gz")]
    [InlineData("pack.tar")]
    [InlineData("macros.docm")]
    [InlineData("macros.xlsm")]
    [InlineData("macros.dotm")]
    [InlineData("template.dotx")]
    [InlineData("mail.msg")]
    [InlineData("mail.eml")]
    [InlineData("letter.rtf")]
    [InlineData("letter.odt")]
    [InlineData("sheet.ods")]
    [InlineData("slides.pptx")]
    [InlineData("slides.ppt")]
    [InlineData("picture.bmp")]
    [InlineData("picture.gif")]
    [InlineData("picture.webp")]
    [InlineData("audio.mp3")]
    [InlineData("data.csv")]
    public void Every_other_family_is_refused_as_a_type_not_accepted(string fileName)
    {
        // The bytes are a perfectly good PDF: it is the name that is refused.
        var verdict = Inspect(SamplePdf(), fileName);

        verdict.Outcome.ShouldBe(UploadFileOutcome.TypeNotAccepted);
        verdict.Extension.ShouldBe(Path.GetExtension(fileName));
        verdict.ContentType.ShouldBe(string.Empty);
    }

    [Fact]
    public void A_zip_gets_its_own_refusal_with_its_own_advice()
    {
        Inspect(Zip(("a.txt", "x")), "files.zip").Outcome.ShouldBe(UploadFileOutcome.ZipNotAccepted);
    }

    [Fact]
    public void An_xls_gets_its_own_refusal_with_its_own_advice()
    {
        Inspect(ExcelCfb(), "old-sheet.xls").Outcome.ShouldBe(UploadFileOutcome.XlsNotAccepted);
    }

    [Theory]
    [InlineData("report")]
    [InlineData("report.")]
    [InlineData(".pdf.")]
    [InlineData("   ")]
    [InlineData("")]
    public void A_name_with_no_extension_is_refused_as_such(string fileName)
    {
        Inspect(SamplePdf(), fileName).Outcome.ShouldBe(UploadFileOutcome.NoExtension);
    }

    [Fact]
    public void A_dot_file_with_no_name_part_is_judged_by_nothing_after_the_dot()
    {
        // ".pdf" alone is a hidden file called pdf, not a PDF: .NET reports the whole name as the
        // extension, which IS ".pdf", so a real PDF body under that name is accepted. Pinning it
        // here so a change is deliberate.
        Inspect(SamplePdf(), ".pdf").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    // ------------------------------------------------------------------ anti-bypass

    [Fact]
    public void A_zip_renamed_docx_is_refused_because_it_has_no_word_main_part()
    {
        var verdict = Inspect(Zip(("a.txt", "x")), "renamed.docx");
        verdict.Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        verdict.Type!.Label.ShouldBe("Word");
    }

    [Fact]
    public void A_zip_renamed_xlsx_is_refused_because_it_has_no_excel_main_part()
    {
        Inspect(Zip(("a.txt", "x")), "renamed.xlsx").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void A_workbook_that_declares_its_main_part_but_does_not_contain_it_is_refused()
    {
        var hollow = Zip(
            ("[Content_Types].xml", ContentTypes("/xl/workbook.xml", ExcelMainType)),
            ("xl/worksheets/sheet1.xml", "<worksheet/>"));

        Inspect(hollow, "hollow.xlsx").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Theory]
    [InlineData("renamed.docx")]
    [InlineData("renamed.xlsx")]
    [InlineData("renamed.pdf")]
    [InlineData("renamed.png")]
    [InlineData("renamed.jpg")]
    [InlineData("renamed.tif")]
    [InlineData("renamed.heic")]
    [InlineData("renamed.doc")]
    public void A_program_renamed_to_an_allowed_name_is_refused_by_its_header(string fileName)
    {
        // "MZ" + DOS stub bytes: the start of a Windows program.
        var exe = Bytes(0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0xFF, 0xFF);

        Inspect(exe, fileName).Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void A_program_renamed_txt_is_refused()
    {
        var exe = Bytes(0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0xFF, 0xFF);

        Inspect(exe, "notes.txt").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Theory]
    [InlineData("#!/bin/sh\necho hello\n")]
    [InlineData("#!/usr/bin/env python3\nprint(1)\n")]
    public void A_script_with_an_interpreter_line_renamed_txt_is_refused(string script)
    {
        Inspect(Utf8(script), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void A_script_renamed_pdf_is_refused_because_it_has_no_pdf_header()
    {
        Inspect(Ascii("#!/bin/sh\nrm -rf /\n"), "invoice.pdf").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Ascii("<script>alert(1)</script>"), "invoice.pdf").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void A_double_extension_is_judged_by_the_LAST_segment_so_pdf_dot_exe_is_refused()
    {
        var verdict = Inspect(SamplePdf(), "report.pdf.exe");

        verdict.Outcome.ShouldBe(UploadFileOutcome.TypeNotAccepted);
        verdict.Extension.ShouldBe(".exe");
    }

    [Fact]
    public void An_exe_dot_pdf_with_a_real_pdf_body_is_accepted_as_a_pdf_and_left_to_the_virus_check()
    {
        // Judged by .pdf, and the body really is a PDF, so the TYPE check has nothing to refuse.
        // clamd scans it next, like every upload.
        Inspect(SamplePdf(), "report.exe.pdf").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void A_macro_enabled_workbook_renamed_xlsx_is_refused_by_its_vba_project()
    {
        Inspect(Xlsx(ExcelMacroType, "xl/vbaProject.bin"), "renamed.xlsx")
            .Outcome.ShouldBe(UploadFileOutcome.MacroEnabled);
    }

    [Fact]
    public void A_macro_free_xlsm_renamed_xlsx_is_refused_by_the_main_part_it_declares()
    {
        // No vbaProject.bin yet, but the package says it is the macro-enabled kind.
        Inspect(Xlsx(ExcelMacroType), "renamed.xlsx").Outcome.ShouldBe(UploadFileOutcome.MacroEnabled);
    }

    [Fact]
    public void A_docm_renamed_docx_is_refused_both_with_and_without_a_vba_project()
    {
        Inspect(Docx(WordMacroType, "word/vbaProject.bin"), "renamed.docx")
            .Outcome.ShouldBe(UploadFileOutcome.MacroEnabled);
        Inspect(Docx(WordMacroType), "renamed.docx").Outcome.ShouldBe(UploadFileOutcome.MacroEnabled);
    }

    [Fact]
    public void A_word_template_renamed_docx_is_refused_as_the_wrong_kind_of_package()
    {
        Inspect(Docx(WordTemplateType), "renamed.docx").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void An_excel_workbook_must_declare_its_main_part_but_a_word_document_need_not()
    {
        // Excel is new, so it is strict. Word keeps accepting what it always accepted: a content-types
        // part that does not mention the main part at all.
        var undeclaredExcel = Zip(("[Content_Types].xml", "<Types/>"), ("xl/workbook.xml", "<workbook/>"));
        var undeclaredWord = Zip(("[Content_Types].xml", "<Types/>"), ("word/document.xml", "<w:document/>"));

        Inspect(undeclaredExcel, "a.xlsx").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(undeclaredWord, "a.docx").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void A_content_types_part_with_a_doctype_is_refused_not_resolved()
    {
        var hostile = "<?xml version=\"1.0\"?><!DOCTYPE t [<!ENTITY x SYSTEM \"file:///nowhere\">]><Types>&x;</Types>";
        var stream = Zip(("[Content_Types].xml", hostile), ("word/document.xml", "<w:document/>"));

        Inspect(stream, "a.docx").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void A_content_types_part_that_expands_past_any_real_package_is_refused()
    {
        var padding = new string(' ', OoxmlContainerValidator.MaxContentTypesBytes + 10);
        var stream = Zip(
            ("[Content_Types].xml", "<Types>" + padding + "</Types>"),
            ("xl/workbook.xml", "<workbook/>"));

        Inspect(stream, "a.xlsx").Outcome.ShouldBe(UploadFileOutcome.TooExpanded);
    }

    [Fact]
    public void An_xls_renamed_doc_is_refused_because_it_has_no_word_document_stream()
    {
        Inspect(ExcelCfb(), "renamed.doc").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Cfb(9, ("__properties_version1.0", 2)), "mail.doc").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Cfb(9, ("PowerPoint Document", 2)), "slides.doc").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void A_doc_with_macros_is_accepted_at_upload_and_left_to_the_virus_check()
    {
        // The upload half only. A real macro-bearing .doc carries a macro storage next to the
        // WordDocument stream, which WordCfb() models. This type check does not judge macros; the
        // background check does (clamd OLE2BlockMacros, proven by the real-clamd test of the scan
        // queue), and the file lands Quarantined there instead of being stored.
        var verdict = Inspect(WordCfb(), "macros.doc");

        verdict.Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void A_doc_in_the_four_kilobyte_sector_layout_is_read_too()
    {
        Inspect(WordCfb(sectorShift: 12), "big-sectors.doc").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void A_polyglot_with_a_pdf_header_is_accepted_as_a_pdf_because_this_is_not_a_malware_check()
    {
        // A valid PDF header followed by a script body. The TYPE check passes it: the file starts
        // like a PDF, which is all a type check can establish. It is clamd's job to look inside, and
        // every accepted upload goes through clamd before it is stored. Asserting this so nobody
        // reads the type check as more than it is.
        var polyglot = Ascii("%PDF-1.4\n<script>alert('synthetic')</script>\n#!/bin/sh\necho synthetic\n");

        Inspect(polyglot, "invoice.pdf").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    // ------------------------------------------------------------------ headers in detail

    [Fact]
    public void A_pdf_header_may_follow_junk_but_only_inside_the_first_kilobyte()
    {
        // Intended loosening: the old check wanted "%PDF" at byte 0; the PDF specification allows the
        // header anywhere in the first 1024 bytes, and some scanners and mail gateways prepend bytes.
        string At(int offset) => new string(' ', offset) + "%PDF-1.7";

        Inspect(Ascii(At(100)), "a.pdf").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(Ascii(At(1019)), "a.pdf").Outcome.ShouldBe(UploadFileOutcome.Accepted);   // ends at byte 1023
        Inspect(Ascii(At(1020)), "a.pdf").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Ascii(At(1024)), "a.pdf").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType); // byte 1025 on
        Inspect(Ascii(At(1100)), "a.pdf").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void Every_tiff_flavour_is_accepted_and_a_lookalike_is_not()
    {
        Inspect(TiffLittle(), "a.tif").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(TiffBig(), "a.tiff").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(BigTiffLittle(), "a.tif").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(BigTiffBig(), "a.tif").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(Bytes(0x49, 0x4D, 0x2A, 0x00, 0x08, 0x00), "a.tif").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void A_heic_needs_an_ftyp_box_with_a_heic_brand_as_the_major_or_a_compatible_one()
    {
        Inspect(Heic(), "a.heic").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(Ftyp("heix"), "a.heic").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(Ftyp("isom", "iso2", "msf1"), "a.heic").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(Ftyp("avif", "avif", "miaf"), "a.heic").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Ftyp("mp42", "isom"), "a.heic").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Bytes(0, 0, 0, 24, 0x66, 0x74, 0x79, 0x70), "a.heic").Outcome.ShouldBe(UploadFileOutcome.Empty);
    }

    [Fact]
    public void An_extension_only_matches_its_own_rows_header()
    {
        // Each of these is a real file of ANOTHER allowed type under the wrong allowed name.
        Inspect(Png(), "a.jpg").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Jpeg(), "a.png").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(SamplePdf(), "a.png").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Docx(), "a.xlsx").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Xlsx(), "a.docx").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Docx(), "a.pdf").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(WordCfb(), "a.docx").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Docx(), "a.doc").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    // ------------------------------------------------------------------ text

    [Fact]
    public void Text_with_a_nul_byte_is_refused()
    {
        Inspect(Bytes(0x61, 0x62, 0x00, 0x63), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void Legacy_eight_bit_text_is_accepted_as_text()
    {
        // Notepad's "ANSI" (Windows-1252) and Latin-1: not valid UTF-8, but plainly text.
        var cafe = Latin1("caf\u00E9 r\u00E9sum\u00E9");
        var smartQuotes = Bytes(
            0x93, 0x51, 0x75, 0x6F, 0x74, 0x65, 0x64, 0x94, 0x20, 0x70, 0x72, 0x69, 0x63, 0x65, 0x3A, 0x20,
            0x80, 0x35, 0x30, 0x2E, 0x0D, 0x0A, 0x4C, 0x69, 0x6E, 0x65, 0x20, 0x74, 0x77, 0x6F, 0x2E);

        Inspect(cafe, "notes.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(cafe, "notes.txt").ContentType.ShouldBe("text/plain");
        Inspect(smartQuotes, "notes.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);   // 0x93 0x94 and the euro sign 0x80
    }

    [Fact]
    public void Legacy_eight_bit_text_longer_than_the_checked_window_is_accepted()
    {
        // Accented letters inside the window (so it is not valid UTF-8) and many more beyond it.
        var text = string.Concat(Enumerable.Repeat("caf\u00E9 au lait. ", 8000));
        text.Length.ShouldBeGreaterThan(UploadFileTypes.HeadBytes);

        Inspect(Latin1(text), "long.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void The_five_bytes_windows_1252_leaves_undefined_are_not_a_reason_to_refuse()
    {
        var bytes = new List<byte>(Encoding.ASCII.GetBytes("Plain text with a few odd bytes: "));
        bytes.AddRange(new byte[] { 0x81, 0x20, 0x8D, 0x20, 0x8F, 0x20, 0x90, 0x20, 0x9D, 0x20 });
        bytes.AddRange(Encoding.ASCII.GetBytes("and then ordinary words again, long enough to stay under the share."));

        Inspect(new MemoryStream(bytes.ToArray()), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void Eight_bit_data_with_control_bytes_is_binary_and_refused_as_not_text()
    {
        // No NUL, but 0x01-0x08 sprinkled through otherwise text-like bytes.
        var bytes = Encoding.ASCII.GetBytes("Looks like text, but").Concat(new byte[] { 0x01, 0x02, 0x03, 0xE9, 0x08 })
            .Concat(Encoding.ASCII.GetBytes(" has control bytes in it.")).ToArray();

        Inspect(new MemoryStream(bytes), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);

        // A lone delete (0x7F) counts too; a form feed (0x0C) does not.
        Inspect(Bytes(0x61, 0xE9, 0x7F, 0x62), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        Inspect(Latin1("page one\f\u00E9 page two"), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void Eight_bit_data_that_is_mostly_high_bytes_is_refused_with_the_encoding_advice()
    {
        // Cyrillic in Windows-1251 and similar: every other byte is high. Long enough for the share
        // check to apply.
        Inspect(Blob(300, high: 300), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.TextEncodingNotSupported);
        Inspect(Blob(2000, high: 1000), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.TextEncodingNotSupported);
    }

    /// <summary>ASCII filler with <paramref name="high"/> bytes of 0xE9 spread through it, <paramref name="total"/> bytes long.</summary>
    private static MemoryStream Blob(int total, int high, params (int At, byte Value)[] extra)
    {
        var bytes = Enumerable.Repeat((byte)'a', total).ToArray();
        for (var i = 0; i < high; i++)
        {
            bytes[i * total / high] = 0xE9;
        }

        foreach (var (at, value) in extra)
        {
            bytes[at] = value;
        }

        return new MemoryStream(bytes);
    }

    [Fact]
    public void The_high_byte_share_is_judged_at_exactly_the_stated_threshold()
    {
        UploadFileTypes.MaxLegacyTextHighBytePercent.ShouldBe(30);
        UploadFileTypes.MinBytesForLegacyTextShareCheck.ShouldBe(256);

        // 300 bytes: 90 high is 30% (accepted), 91 high is just over (refused).
        Inspect(Blob(300, high: 90), "a.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(Blob(300, high: 91), "a.txt").Outcome.ShouldBe(UploadFileOutcome.TextEncodingNotSupported);
    }

    [Fact]
    public void A_very_short_text_file_is_not_judged_by_its_accent_share()
    {
        // "Resume" and "Cafe: ca va" with their accents: mostly accented letters, and plainly text.
        Inspect(Latin1("R\u00E9sum\u00E9"), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(Latin1("Caf\u00E9: \u00E7a va"), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(Latin1("Caf\u00E9: \u00E7a va"), "notes.txt").ContentType.ShouldBe("text/plain");

        // An accent-dense note of about 200 bytes, half of it high bytes.
        Inspect(Latin1(string.Concat(Enumerable.Repeat("\u00E9t\u00E9 ", 50))), "notes.txt")
            .Outcome.ShouldBe(UploadFileOutcome.Accepted);

        // The minimum is a size, not a free pass: one byte under it passes, at it the share applies.
        Inspect(Blob(255, high: 255), "a.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(Blob(256, high: 256), "a.txt").Outcome.ShouldBe(UploadFileOutcome.TextEncodingNotSupported);

        // Short files are still refused for control bytes, at any size.
        Inspect(Blob(100, high: 10, (5, 0x01), (6, 0x02)), "a.txt").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void A_utf8_file_cut_mid_character_by_the_window_stays_utf8_and_is_accepted()
    {
        // Valid UTF-8 whose 64 KB window ends inside a multi-byte character: still accepted.
        Inspect(Utf8("a" + new string('\u00E9', 40000)), "long.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void Text_that_is_not_utf8_and_not_plausibly_eight_bit_is_refused_with_the_encoding_advice()
    {
        Inspect(Blob(400, high: 200), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.TextEncodingNotSupported);

        // The same bytes with control bytes mixed in are binary.
        Inspect(Blob(400, high: 200, (10, 0x01), (11, 0x02)), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void Utf16_text_with_a_byte_order_mark_is_accepted_in_either_byte_order()
    {
        const string text = "Synthetic note, caf\u00E9 \u2014 line two\r\nline three\r\n";

        Inspect(Utf16(text), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(Utf16(text, bigEndian: true), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        Inspect(Utf16(text), "notes.txt").ContentType.ShouldBe("text/plain");
    }

    [Fact]
    public void Utf16_text_with_a_pair_of_surrogates_is_accepted()
    {
        Inspect(Utf16("note \U0001F600 end"), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void Utf16_text_longer_than_the_checked_window_is_accepted_wherever_the_window_ends()
    {
        // The window is 64 KB, an even number of bytes, so it ends between code units; shifting the
        // start by one character (and by a surrogate pair) moves the cut across every case.
        foreach (var prefix in new[] { string.Empty, "a", "\U0001F600" })
        {
            var text = prefix + new string('x', 60000) + "\U0001F600" + new string('y', 20000);
            Inspect(Utf16(text), "long.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
            Inspect(Utf16(text, bigEndian: true), "long.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
        }

        // A surrogate pair split exactly by the end of the window: 2 BOM bytes + 32767 units of 2 bytes
        // leaves the high surrogate as the last unit inside the window.
        var split = new string('x', 32766) + "\U0001F600" + new string('y', 10);
        Inspect(Utf16(split), "split.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void A_byte_order_mark_followed_by_an_undecodable_body_is_refused_with_the_encoding_advice()
    {
        var unpairedHigh = Bytes(0xFF, 0xFE, 0x61, 0x00, 0x00, 0xD8, 0x62, 0x00);   // a, lone high surrogate, b
        var unpairedLow = Bytes(0xFF, 0xFE, 0x61, 0x00, 0x00, 0xDC, 0x62, 0x00);
        var withNul = Bytes(0xFF, 0xFE, 0x61, 0x00, 0x00, 0x00, 0x62, 0x00);        // a, U+0000, b
        var oddLength = Bytes(0xFF, 0xFE, 0x61, 0x00, 0x62);                         // a half code unit at the end of the file

        foreach (var stream in new[] { unpairedHigh, unpairedLow, withNul, oddLength })
        {
            Inspect(stream, "notes.txt").Outcome.ShouldBe(UploadFileOutcome.TextEncodingNotSupported);
        }
    }

    [Fact]
    public void Utf16_text_with_no_byte_order_mark_is_refused_with_the_encoding_advice()
    {
        Inspect(Utf16("utf16 text without a mark", bom: false), "notes.txt")
            .Outcome.ShouldBe(UploadFileOutcome.TextEncodingNotSupported);
        Inspect(Utf16("utf16 text without a mark", bigEndian: true, bom: false), "notes.txt")
            .Outcome.ShouldBe(UploadFileOutcome.TextEncodingNotSupported);
    }

    [Fact]
    public void A_program_behind_a_utf16_byte_order_mark_is_still_refused_as_not_text()
    {
        // FF FE then "MZ" and a DOS stub: a PE header after a UTF-16 mark.
        var littleEndianPe = Bytes(0xFF, 0xFE, 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00);
        var bigEndianPe = Bytes(0xFE, 0xFF, 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00);
        var elf = Bytes(0xFF, 0xFE, 0x7F, 0x45, 0x4C, 0x46, 0x02, 0x01);
        var script = Bytes(0xFF, 0xFE, 0x23, 0x21, 0x2F, 0x62, 0x69, 0x6E);

        foreach (var stream in new[] { littleEndianPe, bigEndianPe, elf, script })
        {
            Inspect(stream, "notes.txt").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
        }
    }

    [Fact]
    public void Utf8_text_with_a_byte_order_mark_and_accented_letters_is_accepted()
    {
        var bom = new byte[] { 0xEF, 0xBB, 0xBF };
        var body = Encoding.UTF8.GetBytes("Resum\u00E9 of synthetic notes \u2014 caf\u00E9\r\n");

        Inspect(new MemoryStream(bom.Concat(body).ToArray()), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void A_character_split_by_the_end_of_the_checked_window_is_not_an_error()
    {
        // 'a' then two-byte characters: byte 65535 starts one, so the 64 KB window ends mid-character.
        var text = "a" + new string('\u00E9', 40000);

        Inspect(Utf8(text), "long.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Fact]
    public void A_character_cut_off_at_the_very_end_of_a_short_file_is_read_as_eight_bit_text()
    {
        // Not UTF-8. Too short for the accent share to be judged, so it reads as 8-bit text ("a" and
        // a capital A with a tilde) and is accepted.
        Inspect(Bytes(0x61, 0xC3), "short.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    [Theory]
    [InlineData(new byte[] { 0x7F, 0x45, 0x4C, 0x46 })]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D })]
    [InlineData(new byte[] { 0x50, 0x4B, 0x03, 0x04, 0x14 })]
    [InlineData(new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 })]
    public void Text_that_starts_like_another_kind_of_file_is_refused(byte[] start)
    {
        Inspect(new MemoryStream(start), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Theory]
    [InlineData("MZ Smith, initials of a synthetic person")]
    [InlineData("PK12 - a plain note")]
    [InlineData("%PD is not a header")]
    [InlineData("a")]
    public void Ordinary_text_that_happens_to_start_with_those_letters_is_accepted(string text)
    {
        Inspect(Utf8(text), "notes.txt").Outcome.ShouldBe(UploadFileOutcome.Accepted);
    }

    // ------------------------------------------------------------------ edges

    [Fact]
    public void No_bytes_at_all_is_an_empty_file_for_every_type()
    {
        foreach (var extension in UploadFileTypes.AcceptedExtensions)
        {
            Inspect(new MemoryStream(), "empty" + extension).Outcome.ShouldBe(UploadFileOutcome.Empty);
        }
    }

    [Fact]
    public void A_file_too_short_to_carry_its_header_is_reported_as_empty_or_corrupted()
    {
        Inspect(Bytes(0x25, 0x50), "short.pdf").Outcome.ShouldBe(UploadFileOutcome.Empty);
    }

    [Fact]
    public void The_stream_is_left_at_the_start_whatever_the_verdict()
    {
        foreach (var (stream, name) in new[] { (SamplePdf(), "a.pdf"), (SamplePdf(), "a.png"), (Docx(), "a.docx"), (WordCfb(), "a.doc"), (Utf8("x"), "a.txt") })
        {
            using (stream)
            {
                UploadFileTypes.Inspect(stream, name);
                stream.Position.ShouldBe(0);
            }
        }
    }

    [Fact]
    public void A_stream_that_cannot_seek_cannot_be_content_checked_so_it_is_refused()
    {
        // Fail closed: even a real PDF is refused, because nothing could confirm it is one.
        using var stream = new NonSeekable(SamplePdf());

        var verdict = UploadFileTypes.Inspect(stream, "a.pdf");

        verdict.Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);
    }

    [Fact]
    public void The_extension_of_a_name_is_its_last_dot_segment_lower_cased()
    {
        UploadFileTypes.ExtensionOf("a.B.PdF").ShouldBe(".pdf");
        UploadFileTypes.ExtensionOf(null).ShouldBe(string.Empty);
        UploadFileTypes.ExtensionOf("noext").ShouldBe(string.Empty);
    }

    // ------------------------------------------------------------------ compound file reader

    [Fact]
    public void A_compound_file_chain_that_loops_back_on_itself_ends_without_a_match()
    {
        var stream = Cfb(9, ("Other", 2));
        var bytes = stream.ToArray();

        // FAT entry for sector 1 (the directory) now points at sector 1 again.
        BitConverter.GetBytes(1u).CopyTo(bytes, 512 + 4);

        CompoundFileDirectory.ContainsStream(new MemoryStream(bytes), "WordDocument").ShouldBeFalse();
    }

    [Fact]
    public void A_truncated_or_nonsense_compound_file_is_simply_not_a_match()
    {
        var bytes = WordCfb().ToArray();

        CompoundFileDirectory.ContainsStream(new MemoryStream(bytes, 0, 600), "WordDocument").ShouldBeFalse();
        CompoundFileDirectory.ContainsStream(new MemoryStream(bytes, 0, 100), "WordDocument").ShouldBeFalse();

        // An absurd number of FAT sectors, more than the file has sectors.
        var lying = (byte[])bytes.Clone();
        BitConverter.GetBytes(0x7FFFFFFFu).CopyTo(lying, 0x2C);
        CompoundFileDirectory.ContainsStream(new MemoryStream(lying), "WordDocument").ShouldBeFalse();

        // An unsupported sector size.
        var odd = (byte[])bytes.Clone();
        BitConverter.GetBytes((ushort)20).CopyTo(odd, 0x1E);
        CompoundFileDirectory.ContainsStream(new MemoryStream(odd), "WordDocument").ShouldBeFalse();
    }

    [Fact]
    public void A_header_claiming_more_fat_sectors_than_the_file_could_need_is_refused_before_any_table_is_built()
    {
        // 203 sectors of 512 bytes need about 3 FAT sectors. This header claims 100, every one of
        // them pointing at the real FAT sector, with the Word directory intact: without the
        // plausibility bound the file would be read as a good .doc, and the table built for the claim
        // would grow with the claim instead of with the file.
        var bytes = new byte[203 * 512];
        WordCfb().ToArray().CopyTo(bytes, 0);
        BitConverter.GetBytes(100u).CopyTo(bytes, 0x2C);
        for (var i = 0; i < 100; i++)
        {
            BitConverter.GetBytes(0u).CopyTo(bytes, 0x4C + (i * 4));
        }

        CompoundFileDirectory.ContainsStream(new MemoryStream(bytes), "WordDocument").ShouldBeFalse();
        Inspect(new MemoryStream(bytes), "lying.doc").Outcome.ShouldBe(UploadFileOutcome.NotReallyThatType);

        // The same file with an honest count is still a good .doc.
        BitConverter.GetBytes(1u).CopyTo(bytes, 0x2C);
        CompoundFileDirectory.ContainsStream(new MemoryStream(bytes), "WordDocument").ShouldBeTrue();
    }

    [Fact]
    public void The_stream_name_is_matched_ignoring_case_and_only_as_a_stream()
    {
        CompoundFileDirectory.ContainsStream(Cfb(9, ("WORDDOCUMENT", 2)), "WordDocument").ShouldBeTrue();

        // A STORAGE (object type 1) with that name is not a stream.
        CompoundFileDirectory.ContainsStream(Cfb(9, ("WordDocument", 1)), "WordDocument").ShouldBeFalse();
    }

    // ------------------------------------------------------------------ the unchanged validators

    [Fact]
    public void The_word_validator_still_answers_with_its_old_verdicts()
    {
        DocxContainerValidator.Inspect(Docx()).ShouldBe(DocxContainerVerdict.Valid);
        DocxContainerValidator.Inspect(Docx(WordMacroType, "word/vbaProject.bin")).ShouldBe(DocxContainerVerdict.MacroEnabled);
        DocxContainerValidator.Inspect(Xlsx()).ShouldBe(DocxContainerVerdict.NotWordDocument);
        DocxContainerValidator.Inspect(SamplePdf()).ShouldBe(DocxContainerVerdict.NotAZip);
    }

    private sealed class NonSeekable : Stream
    {
        private readonly Stream _inner;

        public NonSeekable(Stream inner) => _inner = inner;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
