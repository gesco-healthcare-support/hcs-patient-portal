using System;
using System.IO;
using System.Linq;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>
/// Refuses to start the api when the staging folder is not the mounted volume (2026-12-17, large uploads).
/// </summary>
/// <remarks>
/// <para>WHY. Held uploads wait in <c>UploadStaging:RootPath</c> until their virus check finishes.
/// If the <c>uploadstaging</c> volume were ever missing (a compose edit, a typo in the path), the api
/// would happily write into the container's own disk, and every held file would vanish at the next
/// container recreate: a silent mass "please upload again". Failing at startup turns that into a
/// deploy that stops at its health probe, before any user uploads anything.</para>
/// <para>Called from <c>HostingConfigValidator</c> outside Development only, and only for the api
/// (the AuthServer runs no background jobs and stores no uploads).</para>
/// </remarks>
public static class UploadStagingStartupCheck
{
    public const string MountInfoPath = "/proc/self/mountinfo";

    /// <summary>
    /// Returns a problem description, or null when <paramref name="rootPath"/> is a mount point in
    /// <paramref name="mountInfo"/> and a probe file can be written and removed there.
    /// </summary>
    public static string? FindProblem(string? rootPath, string? mountInfo, Func<string, bool> canWrite)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return "UploadStaging:RootPath is not set.";
        }

        var normalized = Normalize(rootPath);
        if (mountInfo is null || !MountPoints(mountInfo).Contains(normalized, StringComparer.Ordinal))
        {
            return $"{normalized} is not a mounted volume; held uploads would be lost at the next container recreate.";
        }

        return canWrite(normalized) ? null : $"{normalized} is mounted but the api cannot write to it.";
    }

    /// <summary>Reads the live mount table, or null when there is none (not Linux).</summary>
    public static string? ReadMountInfo() =>
        File.Exists(MountInfoPath) ? File.ReadAllText(MountInfoPath) : null;

    /// <summary>Writes and removes a probe file in <paramref name="path"/>.</summary>
    public static bool CanWrite(string path)
    {
        var probe = Path.Combine(path, ".write-probe-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(probe, new byte[] { 1 });
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// The mount points in a <c>/proc/self/mountinfo</c> text: the fifth field of each line, with the
    /// kernel's octal escapes (<c>\040</c> for a space, and so on) undone.
    /// </summary>
    internal static string[] MountPoints(string mountInfo) =>
        mountInfo
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' '))
            .Where(fields => fields.Length > 4)
            .Select(fields => Normalize(Unescape(fields[4])))
            .ToArray();

    private static string Normalize(string path) =>
        path.Length > 1 ? path.TrimEnd('/') : path;

    private static string Unescape(string field)
    {
        if (!field.Contains('\\'))
        {
            return field;
        }

        var result = new System.Text.StringBuilder(field.Length);
        for (var i = 0; i < field.Length; i++)
        {
            if (field[i] == '\\' && i + 3 < field.Length
                && IsOctal(field[i + 1]) && IsOctal(field[i + 2]) && IsOctal(field[i + 3]))
            {
                result.Append((char)Convert.ToInt32(field.Substring(i + 1, 3), 8));
                i += 3;
            }
            else
            {
                result.Append(field[i]);
            }
        }

        return result.ToString();
    }

    private static bool IsOctal(char c) => c is >= '0' and <= '7';
}
