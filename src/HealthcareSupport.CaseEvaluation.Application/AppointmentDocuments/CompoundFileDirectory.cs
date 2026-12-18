using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace HealthcareSupport.CaseEvaluation.AppointmentDocuments;

/// <summary>
/// 2026-12-18 -- a minimal, bounded reader for the directory of an OLE2 compound file (the
/// container behind <c>.doc</c>, <c>.xls</c>, <c>.ppt</c> and <c>.msg</c>). It answers exactly one
/// question: does the file contain a stream with this name? That is how a real Word 97-2003
/// document (a <c>WordDocument</c> stream) is told from an Excel workbook (<c>Workbook</c>), a
/// PowerPoint file or an Outlook message wearing a <c>.doc</c> name.
///
/// <para><b>It reads structure only.</b> The header, the allocation table and the directory
/// sectors. It never reads a stream's content, never decompresses anything and never runs anything.
/// Every walk is bounded by the file's own sector count, so a hostile file with a looping chain or
/// absurd counts costs a bounded number of small reads and returns <c>false</c>.</para>
///
/// <para><b>It does not judge macros.</b> A <c>.doc</c> with a macro storage is accepted here; the
/// virus check (clamd with macro blocking) is where that is decided.</para>
/// </summary>
public static class CompoundFileDirectory
{
    private const int HeaderSize = 512;
    private const int DirectoryEntrySize = 128;
    private const int DifatEntriesInHeader = 109;
    private const uint EndOfChain = 0xFFFFFFFE;
    private const uint MaxRegularSector = 0xFFFFFFFA;
    private const byte StreamObjectType = 2;

    private static readonly byte[] Signature = { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 };

    /// <summary>
    /// True when the compound file in <paramref name="stream"/> holds a stream named
    /// <paramref name="streamName"/> (compared case-insensitively, as the format specifies).
    /// Leaves the stream rewound. Any malformed or truncated file is simply <c>false</c>.
    /// </summary>
    public static bool ContainsStream(Stream stream, string streamName)
    {
        try
        {
            stream.Seek(0, SeekOrigin.Begin);
            return Search(stream, streamName);
        }
        catch (EndOfStreamException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        finally
        {
            stream.Seek(0, SeekOrigin.Begin);
        }
    }

    private static bool Search(Stream stream, string streamName)
    {
        if (stream.Length < HeaderSize)
        {
            return false;
        }

        var header = new byte[HeaderSize];
        stream.ReadExactly(header, 0, HeaderSize);
        if (!header.AsSpan(0, Signature.Length).SequenceEqual(Signature))
        {
            return false;
        }

        var sectorShift = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(0x1E));
        if (sectorShift != 9 && sectorShift != 12)
        {
            return false;
        }

        var sectorSize = 1 << sectorShift;
        var totalSectors = (stream.Length / sectorSize) - 1;
        var fatSectorCount = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x2C));
        var firstDirectorySector = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x30));

        // A real file needs one FAT sector per (sectorSize / 4) sectors, plus the FAT sectors' own
        // share. A header claiming more is lying, and the table it would make us allocate grows
        // with the claim rather than with the bytes actually read, so it is refused up front.
        var entriesPerSector = sectorSize / 4;
        var plausibleFatSectors = ((totalSectors + entriesPerSector - 1) / entriesPerSector) + 1;
        if (fatSectorCount == 0 || fatSectorCount > totalSectors || fatSectorCount > plausibleFatSectors)
        {
            return false;
        }

        var fatSectors = CollectFatSectors(stream, header, sectorSize, totalSectors, (int)fatSectorCount);
        if (fatSectors == null)
        {
            return false;
        }

        var fat = LoadFat(stream, fatSectors, sectorSize);
        return fat != null
            && WalkDirectory(stream, fat, firstDirectorySector, sectorSize, totalSectors, streamName);
    }

    /// <summary>The FAT sector numbers: the first 109 from the header, the rest through the DIFAT chain.</summary>
    private static uint[]? CollectFatSectors(Stream stream, byte[] header, int sectorSize, long totalSectors, int count)
    {
        var result = new uint[count];
        var filled = 0;
        for (var i = 0; i < DifatEntriesInHeader && filled < count; i++)
        {
            result[filled++] = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x4C + (i * 4)));
        }

        var next = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0x44));
        var guard = 0;
        var perSector = (sectorSize / 4) - 1;
        var sector = new byte[sectorSize];
        while (filled < count)
        {
            if (next > MaxRegularSector || next >= totalSectors || ++guard > totalSectors)
            {
                return null;
            }

            ReadSector(stream, next, sectorSize, sector);
            for (var i = 0; i < perSector && filled < count; i++)
            {
                result[filled++] = BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(i * 4));
            }

            next = BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(perSector * 4));
        }

        return result;
    }

    private static uint[]? LoadFat(Stream stream, uint[] fatSectors, int sectorSize)
    {
        var entriesPerSector = sectorSize / 4;
        var fat = new uint[fatSectors.Length * entriesPerSector];
        var sector = new byte[sectorSize];
        var totalSectors = (stream.Length / sectorSize) - 1;
        for (var s = 0; s < fatSectors.Length; s++)
        {
            if (fatSectors[s] >= totalSectors)
            {
                return null;
            }

            ReadSector(stream, fatSectors[s], sectorSize, sector);
            for (var i = 0; i < entriesPerSector; i++)
            {
                fat[(s * entriesPerSector) + i] = BinaryPrimitives.ReadUInt32LittleEndian(sector.AsSpan(i * 4));
            }
        }

        return fat;
    }

    private static bool WalkDirectory(
        Stream stream, uint[] fat, uint first, int sectorSize, long totalSectors, string streamName)
    {
        var sector = new byte[sectorSize];
        var current = first;
        long visited = 0;
        while (current != EndOfChain)
        {
            // A chain can never be longer than the file has sectors; anything else is a loop.
            if (current > MaxRegularSector || current >= totalSectors || current >= fat.Length || ++visited > totalSectors)
            {
                return false;
            }

            ReadSector(stream, current, sectorSize, sector);
            if (SectorHoldsStream(sector, streamName))
            {
                return true;
            }

            current = fat[current];
        }

        return false;
    }

    private static bool SectorHoldsStream(byte[] sector, string streamName)
    {
        for (var offset = 0; offset + DirectoryEntrySize <= sector.Length; offset += DirectoryEntrySize)
        {
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(sector.AsSpan(offset + 0x40));
            if (sector[offset + 0x42] != StreamObjectType || nameLength < 2 || nameLength > 64)
            {
                continue;
            }

            // The stored length counts the terminating null character.
            var name = Encoding.Unicode.GetString(sector, offset, nameLength - 2);
            if (string.Equals(name, streamName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void ReadSector(Stream stream, uint sectorId, int sectorSize, byte[] buffer)
    {
        stream.Seek((sectorId + 1L) * sectorSize, SeekOrigin.Begin);
        stream.ReadExactly(buffer, 0, sectorSize);
    }
}
