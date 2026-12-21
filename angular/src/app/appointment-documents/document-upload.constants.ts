/**
 * AF7 / BUG-025 (2026-06-05): client mirror of the authoritative server upload
 * cap (`AppointmentDocumentConsts.MaxFileSizeBytes` = 10 MB). Shared by the
 * appointment-view uploader and the booking-form pre-submit picker so the
 * friendly "too large" message fires client-side before the 12 MB
 * Kestrel/multipart framework cap returns a raw 413, and so the client cap
 * cannot drift from the server limit.
 */
export const MAX_DOCUMENT_UPLOAD_BYTES = 10 * 1024 * 1024;

/**
 * Allowed upload extensions. Mirrors the server allow-list (`UploadFileTypes` in the Application
 * layer) so the picker rejects unsupported files before any round-trip. The server is
 * authoritative: it also checks that the file's own bytes match its extension, opens .docx / .xlsx
 * containers (no macros), checks the .doc and .txt content, and virus-scans every file, none of
 * which a client can do. 2026-12-18 widened the list: PDF, Word (.docx, .doc), Excel (.xlsx),
 * plain text, and TIFF / JPG / PNG / HEIC images. Not .xls, .zip, macro-enabled Office files or
 * anything else; the cap stays 10 MB.
 */
export const ALLOWED_DOCUMENT_EXTENSIONS: readonly string[] = [
  '.pdf',
  '.jpg',
  '.jpeg',
  '.png',
  '.tif',
  '.tiff',
  '.heic',
  '.docx',
  '.doc',
  '.xlsx',
  '.txt',
];

/** The types, in words, for help text and error messages. Keep in step with the list above. */
export const DOCUMENT_TYPES_HELP_TEXT = 'PDF, Word, Excel, text, TIFF, JPG, PNG or HEIC';

/** The server's own advice for a type it does not accept, repeated here so the picker says it first. */
export const DOCUMENT_TYPE_ADVICE = 'Please upload a PDF, Word, Excel, text or image file.';
