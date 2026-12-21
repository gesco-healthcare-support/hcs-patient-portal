using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// Minimal SYNTHETIC files for the upload type tests, generated in memory. Each is just enough to
/// pass (or deliberately fail) the real header and structure checks; none is a real document and
/// none carries any personal data. Nothing here is committed as a binary.
/// </summary>
internal static class UploadFileSamples
{
    public const string WordMainType =
        "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml";

    public const string WordMacroType = "application/vnd.ms-word.document.macroEnabled.main+xml";

    public const string WordTemplateType =
        "application/vnd.openxmlformats-officedocument.wordprocessingml.template.main+xml";

    public const string ExcelMainType =
        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";

    public const string ExcelMacroType = "application/vnd.ms-excel.sheet.macroEnabled.main+xml";

    public static MemoryStream Bytes(params byte[] bytes) => new(bytes);

    public static MemoryStream Ascii(string text) => new(Encoding.ASCII.GetBytes(text));

    public static MemoryStream Utf8(string text) => new(new UTF8Encoding(false).GetBytes(text));

    /// <summary>Text in Latin-1 (the characters used here are the same in Windows-1252).</summary>
    public static MemoryStream Latin1(string text) => new(Encoding.Latin1.GetBytes(text));

    /// <summary>UTF-16 text as Notepad saves it: little-endian by default, with a byte-order mark.</summary>
    public static MemoryStream Utf16(string text, bool bigEndian = false, bool bom = true)
    {
        var encoding = new UnicodeEncoding(bigEndian, byteOrderMark: bom);
        var body = encoding.GetBytes(text);
        return new MemoryStream(bom ? encoding.GetPreamble().Concat(body).ToArray() : body);
    }

    public static MemoryStream SamplePdf() => Ascii("%PDF-1.7 synthetic body");

    public static MemoryStream Jpeg() => Bytes(0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46);

    public static MemoryStream Png() =>
        Bytes(0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D);

    public static MemoryStream TiffLittle() => Bytes(0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00);

    public static MemoryStream TiffBig() => Bytes(0x4D, 0x4D, 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08);

    public static MemoryStream BigTiffLittle() => Bytes(0x49, 0x49, 0x2B, 0x00, 0x08, 0x00, 0x00, 0x00);

    public static MemoryStream BigTiffBig() => Bytes(0x4D, 0x4D, 0x00, 0x2B, 0x00, 0x08, 0x00, 0x00);

    /// <summary>An ftyp box with the given major brand and compatible brands.</summary>
    public static MemoryStream Ftyp(string major, params string[] compatible)
    {
        var size = 16 + (compatible.Length * 4);
        var bytes = new byte[size + 8];
        bytes[3] = (byte)size;
        Encoding.ASCII.GetBytes("ftyp").CopyTo(bytes, 4);
        Encoding.ASCII.GetBytes(major).CopyTo(bytes, 8);
        for (var i = 0; i < compatible.Length; i++)
        {
            Encoding.ASCII.GetBytes(compatible[i]).CopyTo(bytes, 16 + (i * 4));
        }

        return new MemoryStream(bytes);
    }

    public static MemoryStream Heic() => Ftyp("heic", "mif1", "heic");

    public static MemoryStream Zip(params (string Name, string Body)[] entries)
    {
        var stream = new MemoryStream();
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, body) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(body);
            }
        }

        stream.Seek(0, SeekOrigin.Begin);
        return stream;
    }

    public static string ContentTypes(string partName, string contentType) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>"
        + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
        + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
        + $"<Override PartName=\"{partName}\" ContentType=\"{contentType}\"/></Types>";

    public static MemoryStream Docx(string mainType = WordMainType, params string[] extraParts)
    {
        var entries = new System.Collections.Generic.List<(string, string)>
        {
            ("[Content_Types].xml", ContentTypes("/word/document.xml", mainType)),
            ("word/document.xml", "<w:document/>"),
        };
        foreach (var part in extraParts)
        {
            entries.Add((part, "x"));
        }

        return Zip(entries.ToArray());
    }

    public static MemoryStream Xlsx(string mainType = ExcelMainType, params string[] extraParts)
    {
        var entries = new System.Collections.Generic.List<(string, string)>
        {
            ("[Content_Types].xml", ContentTypes("/xl/workbook.xml", mainType)),
            ("xl/workbook.xml", "<workbook/>"),
        };
        foreach (var part in extraParts)
        {
            entries.Add((part, "x"));
        }

        return Zip(entries.ToArray());
    }

    /// <summary>
    /// A minimal OLE2 compound file: the header, one FAT sector and one directory sector holding a
    /// root entry plus the named entries. <paramref name="sectorShift"/> 9 is the classic 512-byte
    /// layout, 12 the 4096-byte one. Nothing in it is a real document.
    /// </summary>
    public static MemoryStream Cfb(int sectorShift = 9, params (string Name, byte ObjectType)[] entries)
    {
        var sectorSize = 1 << sectorShift;
        var file = new byte[sectorSize * 3];

        // Header (padded to one sector).
        new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(file, 0);
        BitConverter.GetBytes((ushort)0x003E).CopyTo(file, 0x18);
        BitConverter.GetBytes((ushort)(sectorShift == 9 ? 3 : 4)).CopyTo(file, 0x1A);
        BitConverter.GetBytes((ushort)0xFFFE).CopyTo(file, 0x1C);
        BitConverter.GetBytes((ushort)sectorShift).CopyTo(file, 0x1E);
        BitConverter.GetBytes((ushort)6).CopyTo(file, 0x20);
        BitConverter.GetBytes(1u).CopyTo(file, 0x2C);          // one FAT sector
        BitConverter.GetBytes(1u).CopyTo(file, 0x30);          // directory starts at sector 1
        BitConverter.GetBytes(4096u).CopyTo(file, 0x38);
        BitConverter.GetBytes(0xFFFFFFFEu).CopyTo(file, 0x3C); // no mini FAT
        BitConverter.GetBytes(0xFFFFFFFEu).CopyTo(file, 0x44); // no DIFAT
        for (var i = 0; i < 109; i++)
        {
            BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(file, 0x4C + (i * 4));
        }

        BitConverter.GetBytes(0u).CopyTo(file, 0x4C);          // FAT is sector 0

        // Sector 0 = the FAT: itself, then the directory, ending its chain.
        var fat = sectorSize;
        for (var i = 0; i < sectorSize / 4; i++)
        {
            BitConverter.GetBytes(0xFFFFFFFFu).CopyTo(file, fat + (i * 4));
        }

        BitConverter.GetBytes(0xFFFFFFFDu).CopyTo(file, fat);
        BitConverter.GetBytes(0xFFFFFFFEu).CopyTo(file, fat + 4);

        // Sector 1 = the directory.
        var dir = sectorSize * 2;
        WriteEntry(file, dir, "Root Entry", 5);
        for (var i = 0; i < entries.Length && i < (sectorSize / 128) - 1; i++)
        {
            WriteEntry(file, dir + ((i + 1) * 128), entries[i].Name, entries[i].ObjectType);
        }

        return new MemoryStream(file);
    }

    public static MemoryStream WordCfb(int sectorShift = 9) =>
        Cfb(sectorShift, ("WordDocument", 2), ("1Table", 2), ("Macros", 1));

    public static MemoryStream ExcelCfb() => Cfb(9, ("Workbook", 2));

    private static void WriteEntry(byte[] file, int offset, string name, byte objectType)
    {
        var raw = Encoding.Unicode.GetBytes(name);
        raw.CopyTo(file, offset);
        BitConverter.GetBytes((ushort)(raw.Length + 2)).CopyTo(file, offset + 0x40);
        file[offset + 0x42] = objectType;
    }
}
