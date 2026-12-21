import {
  ALLOWED_DOCUMENT_EXTENSIONS,
  DOCUMENT_TYPE_ADVICE,
  MAX_DOCUMENT_UPLOAD_BYTES,
} from './document-upload.constants';

/**
 * AF7 (2026-06-05): client-side pre-stage validation for a booking-form
 * document, mirroring the server guards (empty, 10 MB cap, allowed extensions)
 * so an invalid file is rejected at pick time -- before staging or any upload
 * round-trip. Returns a human-readable error message, or null when the file is
 * acceptable. Pure function (no DI) so it is unit-testable in isolation, like
 * shared/attorney-section-validators.ts.
 */
export function validateDocumentFile(file: File): string | null {
  if (file.size <= 0) {
    return 'File is empty.';
  }
  if (file.size > MAX_DOCUMENT_UPLOAD_BYTES) {
    return `File exceeds the ${MAX_DOCUMENT_UPLOAD_BYTES / (1024 * 1024)} MB upload cap.`;
  }
  const extension = fileExtension(file.name);
  if (!ALLOWED_DOCUMENT_EXTENSIONS.includes(extension)) {
    return unsupportedTypeMessage(extension);
  }
  return null;
}

/**
 * What to tell someone whose file is not an accepted type, in the same plain words the server uses.
 * A courtesy only: the server decides, and says the same thing.
 */
export function unsupportedTypeMessage(extension: string): string {
  if (extension === '.zip') {
    return ".zip files aren't accepted. Please upload the files inside it one by one.";
  }
  if (extension === '.xls') {
    return "Older Excel files (.xls) aren't accepted. Please save it as .xlsx and upload again.";
  }
  const shown = extension ? ` (${extension})` : '';
  return `Unsupported file type${shown}. ${DOCUMENT_TYPE_ADVICE}`;
}

/** Lower-cased extension including the leading dot, or '' when there is none. */
export function fileExtension(fileName: string): string {
  const lastDot = fileName.lastIndexOf('.');
  return lastDot >= 0 ? fileName.slice(lastDot).toLowerCase() : '';
}
