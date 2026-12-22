import {
  LARGE_UPLOAD_CEILING_BYTES,
  chooseUploadRoute,
  fileTooLargeMessage,
  officeLimitBytes,
  uploadLimitBytes,
  uploadLimitText,
} from './document-upload-routing';
import { MAX_DOCUMENT_UPLOAD_BYTES } from './document-upload.constants';

const MiB = 1024 * 1024;
const on = (maxMegabytes: string | null | undefined = '2048') => ({
  enabled: 'true',
  maxMegabytes,
});

describe('document upload routing', () => {
  it('keeps every file on the single route when the setting is missing', () => {
    expect(chooseUploadRoute(50 * MiB, { enabled: undefined, maxMegabytes: undefined })).toEqual({
      route: 'single',
      limitBytes: MAX_DOCUMENT_UPLOAD_BYTES,
    });
    expect(chooseUploadRoute(50 * MiB, { enabled: null, maxMegabytes: '2048' }).route).toBe(
      'single',
    );
  });

  it('treats anything but the exact value "true" as OFF', () => {
    for (const enabled of ['false', 'True', 'TRUE', '1', 'yes', ' true', '']) {
      expect(chooseUploadRoute(50 * MiB, { enabled, maxMegabytes: '2048' }).route).toBe('single');
    }
  });

  it('uses the single route for a file up to and including 10 MB, even when on', () => {
    expect(chooseUploadRoute(MAX_DOCUMENT_UPLOAD_BYTES, on()).route).toBe('single');
    expect(chooseUploadRoute(1, on()).route).toBe('single');
  });

  it('uses the chunked route above 10 MB when on and within the limit', () => {
    expect(chooseUploadRoute(MAX_DOCUMENT_UPLOAD_BYTES + 1, on()).route).toBe('chunked');
    expect(chooseUploadRoute(500 * MiB, on('500')).route).toBe('chunked');
  });

  it('sends a file over the office limit to the single route, which refuses it with the right text', () => {
    const choice = chooseUploadRoute(500 * MiB + 1, on('500'));
    expect(choice.route).toBe('single');
    expect(choice.limitBytes).toBe(500 * MiB);
  });

  it('never goes above the 2,000,000,000 byte server ceiling, although 2048 MiB is more', () => {
    expect(officeLimitBytes('2048')).toBe(LARGE_UPLOAD_CEILING_BYTES);
    expect(chooseUploadRoute(LARGE_UPLOAD_CEILING_BYTES, on('2048')).route).toBe('chunked');
    expect(chooseUploadRoute(LARGE_UPLOAD_CEILING_BYTES + 1, on('2048')).route).toBe('single');
  });

  it('reads a missing, unparsable or out-of-range size as 2048, like the server', () => {
    for (const raw of [undefined, null, '', 'abc', '10', '2049', '-5', '1.5', '0x20', '1e3']) {
      expect(officeLimitBytes(raw)).toBe(LARGE_UPLOAD_CEILING_BYTES);
    }
    expect(officeLimitBytes('11')).toBe(11 * MiB);
  });

  it('reports the single-request cap when large files are off, the office limit when on', () => {
    expect(uploadLimitBytes({ enabled: 'false', maxMegabytes: '500' })).toBe(
      MAX_DOCUMENT_UPLOAD_BYTES,
    );
    expect(uploadLimitBytes(on('500'))).toBe(500 * MiB);
  });

  it('writes limits in plain words', () => {
    expect(uploadLimitText(MAX_DOCUMENT_UPLOAD_BYTES)).toBe('10 MB');
    expect(uploadLimitText(500 * MiB)).toBe('500 MB');
    expect(uploadLimitText(LARGE_UPLOAD_CEILING_BYTES)).toBe('2 GB');
    expect(fileTooLargeMessage(500 * MiB)).toBe('File exceeds the 500 MB upload limit.');
  });
});
