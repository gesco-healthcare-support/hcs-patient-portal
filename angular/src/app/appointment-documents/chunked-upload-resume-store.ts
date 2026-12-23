/**
 * The resume entry of a chunked upload, kept in sessionStorage (this tab only; it dies with the tab, and is not
 * the localStorage an earlier finding warned about).
 *
 * It holds NOTHING a person typed: no file name, no document name, no "Other" label, no verification code. File
 * names can carry patient names. What it holds is the session id, the file's size and last-modified time (to
 * recognise "the same file"), and the chunk count. The server's own record names the file, and the uploader
 * checks that name before it resumes.
 */
export interface ResumeEntry {
  sessionId: string;
  size: number;
  lastModified: number;
  chunkCount: number;
}

export interface KeyValueStore {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
  removeItem(key: string): void;
}

const KEY_PREFIX = 'ce.upload.resume.v1:';

export function resumeKey(targetKey: string): string {
  return KEY_PREFIX + targetKey;
}

/** The sessionStorage of this tab, or null where it is not available (some private modes). */
export function browserSessionStore(): KeyValueStore | null {
  try {
    return typeof sessionStorage === 'undefined' ? null : sessionStorage;
  } catch {
    return null;
  }
}

export class ResumeStore {
  constructor(private readonly store: KeyValueStore | null) {}

  load(targetKey: string): ResumeEntry | null {
    try {
      const raw = this.store?.getItem(resumeKey(targetKey));
      if (!raw) {
        return null;
      }
      const value = JSON.parse(raw) as Partial<ResumeEntry>;
      return typeof value.sessionId === 'string' &&
        typeof value.size === 'number' &&
        typeof value.lastModified === 'number' &&
        typeof value.chunkCount === 'number'
        ? {
            sessionId: value.sessionId,
            size: value.size,
            lastModified: value.lastModified,
            chunkCount: value.chunkCount,
          }
        : null;
    } catch {
      return null;
    }
  }

  save(targetKey: string, entry: ResumeEntry): void {
    try {
      this.store?.setItem(resumeKey(targetKey), JSON.stringify(entry));
    } catch {
      // Storage full or blocked: the upload still works, only resume is lost.
    }
  }

  clear(targetKey: string): void {
    try {
      this.store?.removeItem(resumeKey(targetKey));
    } catch {
      // Nothing to clear.
    }
  }
}
