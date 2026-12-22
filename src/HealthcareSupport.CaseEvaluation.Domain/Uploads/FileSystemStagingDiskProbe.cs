using System;
using System.IO;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Volo.Abp.DependencyInjection;

namespace HealthcareSupport.CaseEvaluation.Uploads;

/// <summary>Reads the free space of the drive the staging root is on.</summary>
public class FileSystemStagingDiskProbe : IStagingDiskProbe, ISingletonDependency
{
    private readonly string _root;
    private readonly ILogger<FileSystemStagingDiskProbe> _logger;

    public FileSystemStagingDiskProbe(IOptions<UploadStagingOptions> options, ILogger<FileSystemStagingDiskProbe> logger)
    {
        _root = Path.GetFullPath(options.Value.RootPath);
        _logger = logger;
    }

    public double FreeSpacePercent()
    {
        try
        {
            Directory.CreateDirectory(_root);
            var drive = new DriveInfo(_root);
            return drive.TotalSize <= 0 ? 100d : 100d * drive.AvailableFreeSpace / drive.TotalSize;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Never block every upload because a measurement failed: the staged-bytes quota still holds,
            // and the server's own disk alert fires at 70% and 85%.
            _logger.LogWarning(ex, "FileSystemStagingDiskProbe: could not measure the staging drive; treating it as having room.");
            return 100d;
        }
    }
}
