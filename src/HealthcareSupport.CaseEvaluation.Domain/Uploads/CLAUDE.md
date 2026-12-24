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
| `UploadScanTimedOutException.cs` | A kind of the above: clamd took the file but gave no verdict in time. The background check counts these and quarantines the file as too complex after `DocumentScanConsts.MaxScanTimeouts`; an unreachable clamd is never counted |
| `ScanningMinioBlobProvider.cs` | MinIO blob provider that scans before storing; skips only a `PreScannedStream` |
| `ScanSignatureLogText.cs` | Strips control characters from a clamd signature before it is logged (no log forging) |
| `PreScannedStream.cs` | `internal sealed` wrapper marking a held file the background check just scanned clean, so it is not scanned twice. Only this assembly can create it |
| `HashingReadStream.cs` | `internal sealed` read-through SHA-256 inside `PreScannedStream` (one pass, no buffer). Gives a hash only for one sequential pass over exactly the file size, else null, never a wrong one |
| `IUploadStagingStore.cs` | Seam for held uploads waiting for their background check, plus `StagedFileInfo` for the orphan sweep |
| `FileSystemUploadStagingStore.cs` | The staging store on disk. Writes are whole-or-nothing (`.part`, then rename); ids are store-issued GUIDs |
| `UploadStagingUnavailableException.cs` | Thrown by `OpenRead` when the held-files folder is missing or unreadable, so the check waits instead of calling the upload lost |
| `IStagingDiskProbe.cs` / `FileSystemStagingDiskProbe.cs` | How much of the staging drive is free, as a seam so the free-space floor can be tested; an unreadable drive counts as having room (the quota and the disk alert still hold) |
| `UploadChunkTooLongException.cs` | A chunk body longer than it may be; at most the allowed bytes were written before it was thrown |
| `UploadStagingOptions.cs` | `UploadStaging:RootPath`; production is the api's `uploadstaging` volume |
| `UploadStagingStartupCheck.cs` | Refuses to start the api outside Development unless the staging path is a mounted, writable volume |
| `IStoredObjectReader.cs` | Seam for opening a stored file as a forward-only stream (downloads), plus `StoredObject` (stream and known length) |
| `MinioStoredObjectReader.cs` | Streams an object out of MinIO through a bounded pipe, using ABP's own bucket and key naming so keys match what `SaveAsync` wrote; falls back to `IBlobContainer` for a non-MinIO container |
| `BoundedPipeStream.cs` | Turns the SDK's push-style callback into a pull-style stream with a 1 MB cap in between; a producer failure throws in the reader, and disposing it cancels the copy |

## Gotchas

- **Chunks are written at an offset into a reserved file** (`CreateReservedAsync` + `WriteAtAsync`, release 2): an 80 KB
  pooled buffer, never a MemoryStream, and never one byte past the length the chunk may have. The file is a normal
  held file from the start, so the virus-check queue takes it over with no copy.

- **Downloads stream; uploads do not use this.** ABP's `IBlobContainer.GetAsync` copies the whole object into a
  `MemoryStream`, which at the 2 GB ceiling would be a 2 GB allocation inside a 2 GB api container.
  `IStoredObjectReader` is the download path (documents, packets, the one-time ticket). The test rigs replace it
  with a reader that goes through `IBlobContainer`, so no test needs MinIO; the pipe itself is covered by
  `BoundedPipeStreamTests`.

- **The staging path must be the mounted volume.** A held file written into the container's own disk would vanish
  at the next deploy. `HostingConfigValidator` (with `requireUploadStaging`) stops the api at startup instead.
- **Only the api runs the background check.** The AuthServer keeps `IsJobExecutionEnabled = false`, and it
  does not mount the staging volume.
- **clamd's limits are set explicitly** in `docker/clamav/clamd.conf`. The image defaults skip anything over
  100 MB and report it clean.
