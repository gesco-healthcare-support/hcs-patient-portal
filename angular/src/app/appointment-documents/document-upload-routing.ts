import { MAX_DOCUMENT_UPLOAD_BYTES } from './document-upload.constants';

/**
 * Large uploads (release 2): which route a file takes, decided by one small pure function.
 *
 * The single-request route (10 MB) is today's behaviour and stays the default. The chunked route is used
 * ONLY when the office has switched large files on AND the file is over 10 MB AND the file is within the
 * office's largest size. A setting that is missing, unreadable or not exactly "true" means OFF.
 */

/** The ABP setting names, copied from the server (`CaseEvaluationSettings.UploadsPolicy`). */
export const LARGE_FILES_ENABLED_SETTING = 'CaseEvaluation.Uploads.LargeFilesEnabled';
export const LARGE_FILES_MAX_MEGABYTES_SETTING = 'CaseEvaluation.Uploads.LargeFilesMaxMegabytes';

/** The hard server ceiling (`UploadSessionConsts.CeilingBytes`): about 2 GB, not 2048 MiB. */
export const LARGE_UPLOAD_CEILING_BYTES = 2_000_000_000;

const BYTES_PER_MEGABYTE = 1024 * 1024;
const MIN_OFFICE_MEGABYTES = 11;
const MAX_OFFICE_MEGABYTES = 2048;

/** The two raw setting values exactly as the application configuration serves them (strings or missing). */
export interface LargeUploadSettings {
  enabled: string | null | undefined;
  maxMegabytes: string | null | undefined;
}

export type UploadRoute = 'single' | 'chunked';

export interface UploadRouteChoice {
  route: UploadRoute;
  /** The largest file this office accepts through any route, in bytes (10 MB when large files are off). */
  limitBytes: number;
}

/** True only for the exact value the server writes when it turns the switch on. */
export function isLargeUploadEnabled(settings: LargeUploadSettings): boolean {
  return settings.enabled === 'true';
}

/**
 * The office's largest file in bytes when large files are on. Mirrors the server: a value that is not a whole
 * number from 11 to 2048 counts as 2048, and the result never goes above the 2,000,000,000 byte ceiling.
 */
export function officeLimitBytes(maxMegabytes: string | null | undefined): number {
  const raw = (maxMegabytes ?? '').trim();
  const parsed = /^\d+$/.test(raw) ? Number(raw) : NaN;
  const megabytes =
    parsed >= MIN_OFFICE_MEGABYTES && parsed <= MAX_OFFICE_MEGABYTES
      ? parsed
      : MAX_OFFICE_MEGABYTES;
  return Math.min(LARGE_UPLOAD_CEILING_BYTES, megabytes * BYTES_PER_MEGABYTE);
}

/** The largest file the office accepts: its large-file limit when on, else the 10 MB single-request cap. */
export function uploadLimitBytes(settings: LargeUploadSettings): number {
  return isLargeUploadEnabled(settings)
    ? officeLimitBytes(settings.maxMegabytes)
    : MAX_DOCUMENT_UPLOAD_BYTES;
}

export function chooseUploadRoute(
  fileSize: number,
  settings: LargeUploadSettings,
): UploadRouteChoice {
  const limitBytes = uploadLimitBytes(settings);
  const chunked =
    isLargeUploadEnabled(settings) &&
    fileSize > MAX_DOCUMENT_UPLOAD_BYTES &&
    fileSize <= limitBytes;
  return { route: chunked ? 'chunked' : 'single', limitBytes };
}

/** A size in plain words for help text and messages: "10 MB", "500 MB", "2 GB" (the hard ceiling). */
export function uploadLimitText(bytes: number): string {
  if (bytes >= LARGE_UPLOAD_CEILING_BYTES) {
    return '2 GB';
  }
  return `${Math.round(bytes / BYTES_PER_MEGABYTE)} MB`;
}

/** The message for a file over the office limit, in the same words on both pages. */
export function fileTooLargeMessage(limitBytes: number): string {
  return `File exceeds the ${uploadLimitText(limitBytes)} upload limit.`;
}
