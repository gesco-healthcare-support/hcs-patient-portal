# Uploads -- malware scanning of stored uploads

## What lives here

Upload malware scanning (B11). Every upload is scanned by clamd before it is stored, and the scan
fails closed.

Appointment documents are scanned in the background (2026-12-17):

- the request holds the file in the staging store and returns;
- `AppointmentDocuments/DocumentScanProcessor` scans it later;
- an unreachable scanner leaves the upload waiting rather than refusing it.

The other containers (logos, signatures, master documents) still scan inside the request through
`ScanningMinioBlobProvider`.

| File | Purpose |
|---|---|
| `IUploadScanner.cs` | Seam for scanning a stream |
| `ClamdUploadScanner.cs` | Minimal clamd INSTREAM client over TCP |
| `ClamdOptions.cs` | Host, port and timeout settings for clamd |
| `UploadScanResult.cs` | Clean or infected outcome of one scan |
| `UploadScanUnavailableException.cs` | Raised when clamd cannot be reached (fail closed) |
| `ScanningMinioBlobProvider.cs` | MinIO blob provider that scans before storing; skips only a `PreScannedStream` |
| `ScanSignatureLogText.cs` | Strips control characters from a clamd signature before it is logged (no log forging) |
| `PreScannedStream.cs` | `internal sealed` wrapper marking a held file the background check just scanned clean, so it is not scanned twice. Only this assembly can create it |
| `IUploadStagingStore.cs` | Seam for held uploads waiting for their background check, plus `StagedFileInfo` for the orphan sweep |
| `FileSystemUploadStagingStore.cs` | The staging store on disk. Writes are whole-or-nothing (`.part`, then rename); ids are store-issued GUIDs |
| `UploadStagingUnavailableException.cs` | Thrown by `OpenRead` when the held-files folder is missing or unreadable, so the check waits instead of calling the upload lost |
| `UploadStagingOptions.cs` | `UploadStaging:RootPath`; production is the api's `uploadstaging` volume |
| `UploadStagingStartupCheck.cs` | Refuses to start the api outside Development unless the staging path is a mounted, writable volume |

## Gotchas

- **The staging path must be the mounted volume.** A held file written into the container's own disk would vanish
  at the next deploy. `HostingConfigValidator` (with `requireUploadStaging`) stops the api at startup instead.
- **Only the api runs the background check.** The AuthServer keeps `IsJobExecutionEnabled = false`, and it
  does not mount the staging volume.
- **clamd's limits are set explicitly** in `docker/clamav/clamd.conf`. The image defaults skip anything over
  100 MB and report it clean.
