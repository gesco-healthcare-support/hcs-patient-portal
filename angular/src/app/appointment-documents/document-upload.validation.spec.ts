import {
  ALLOWED_DOCUMENT_EXTENSIONS,
  MAX_DOCUMENT_UPLOAD_BYTES,
} from './document-upload.constants';
import { fileExtension, validateDocumentFile } from './document-upload.validation';

/**
 * AF7 (2026-06-05): pure-function unit tests for the client-side pre-stage
 * document guard. No TestBed -- same direct-call pattern as
 * shared/attorney-section-validators.spec.ts. `size` is overridden so tests
 * stay cheap (no large in-memory allocations).
 */
describe('validateDocumentFile', () => {
  function makeFile(name: string, size: number): File {
    const file = new File(['x'], name);
    Object.defineProperty(file, 'size', { value: size });
    return file;
  }

  it('accepts a PDF within the cap', () => {
    expect(validateDocumentFile(makeFile('records.pdf', 1024))).toBeNull();
  });

  it('accepts jpg / jpeg / png, case-insensitive', () => {
    expect(validateDocumentFile(makeFile('scan.JPG', 2048))).toBeNull();
    expect(validateDocumentFile(makeFile('scan.jpeg', 2048))).toBeNull();
    expect(validateDocumentFile(makeFile('scan.png', 2048))).toBeNull();
  });

  it('accepts a file exactly at the 10 MB cap', () => {
    expect(validateDocumentFile(makeFile('max.pdf', MAX_DOCUMENT_UPLOAD_BYTES))).toBeNull();
  });

  it('rejects an empty file', () => {
    expect(validateDocumentFile(makeFile('empty.pdf', 0))).toBe('File is empty.');
  });

  it('rejects a file one byte over the cap', () => {
    const error = validateDocumentFile(makeFile('big.pdf', MAX_DOCUMENT_UPLOAD_BYTES + 1));
    expect(error).toContain('10 MB upload cap');
  });

  it('rejects an unsupported extension', () => {
    expect(validateDocumentFile(makeFile('malware.exe', 1024))).toContain('Unsupported file type');
  });

  it('rejects a file with no extension', () => {
    expect(validateDocumentFile(makeFile('noext', 1024))).toContain('Unsupported file type');
  });

  it('accepts every type on the widened list, case-insensitive', () => {
    const names = [
      'a.docx',
      'a.DOC',
      'a.xlsx',
      'a.txt',
      'a.tif',
      'a.TIFF',
      'a.heic',
      'a.pdf',
      'a.jpg',
      'a.png',
    ];
    for (const name of names) {
      expect(validateDocumentFile(makeFile(name, 1024)))
        .withContext(name)
        .toBeNull();
    }
  });

  it('lists exactly the decided extensions', () => {
    expect([...ALLOWED_DOCUMENT_EXTENSIONS].sort()).toEqual([
      '.doc',
      '.docx',
      '.heic',
      '.jpeg',
      '.jpg',
      '.pdf',
      '.png',
      '.tif',
      '.tiff',
      '.txt',
      '.xlsx',
    ]);
  });

  it('refuses the families that stay refused, in the same words as the server', () => {
    expect(validateDocumentFile(makeFile('files.zip', 1024))).toBe(
      ".zip files aren't accepted. Please upload the files inside it one by one.",
    );
    expect(validateDocumentFile(makeFile('old.xls', 1024))).toBe(
      "Older Excel files (.xls) aren't accepted. Please save it as .xlsx and upload again.",
    );
    for (const name of ['m.docm', 'm.xlsm', 'a.exe', 'a.html', 'a.svg', 'a.7z', 'a.rtf', 'a.msg']) {
      expect(validateDocumentFile(makeFile(name, 1024)))
        .withContext(name)
        .toContain('Unsupported file type');
    }
  });

  it('judges a double extension by its last segment', () => {
    expect(fileExtension('report.pdf.exe')).toBe('.exe');
    expect(validateDocumentFile(makeFile('report.pdf.exe', 1024))).toContain(
      'Unsupported file type (.exe)',
    );
    expect(validateDocumentFile(makeFile('report.exe.pdf', 1024))).toBeNull();
  });

  it('keeps the 10 MB cap for the newly allowed types', () => {
    for (const name of ['a.xlsx', 'a.txt', 'a.tif', 'a.heic', 'a.doc']) {
      expect(validateDocumentFile(makeFile(name, MAX_DOCUMENT_UPLOAD_BYTES + 1)))
        .withContext(name)
        .toContain('10 MB upload cap');
    }
  });
});
