import { KeyValueStore, ResumeStore } from './chunked-upload-resume-store';

class MemoryStore implements KeyValueStore {
  readonly items = new Map<string, string>();
  getItem(key: string): string | null {
    return this.items.get(key) ?? null;
  }
  setItem(key: string, value: string): void {
    this.items.set(key, value);
  }
  removeItem(key: string): void {
    this.items.delete(key);
  }
}

const entry = { sessionId: 'abc', size: 10, lastModified: 5, chunkCount: 3 };

describe('ResumeStore', () => {
  it('round-trips an entry and clears it', () => {
    const store = new ResumeStore(new MemoryStore());
    store.save('k', entry);
    expect(store.load('k')).toEqual(entry);
    store.clear('k');
    expect(store.load('k')).toBeNull();
  });

  it('stores exactly the four plain fields', () => {
    const memory = new MemoryStore();
    new ResumeStore(memory).save('k', entry);
    const [raw] = [...memory.items.values()];
    expect(Object.keys(JSON.parse(raw)).sort()).toEqual([
      'chunkCount',
      'lastModified',
      'sessionId',
      'size',
    ]);
  });

  it('reads a damaged entry as missing', () => {
    const memory = new MemoryStore();
    const store = new ResumeStore(memory);
    memory.setItem('ce.upload.resume.v1:k', '{not json');
    expect(store.load('k')).toBeNull();
    memory.setItem('ce.upload.resume.v1:k', JSON.stringify({ sessionId: 1 }));
    expect(store.load('k')).toBeNull();
  });

  it('works without any storage (private mode) and survives a storage that throws', () => {
    const none = new ResumeStore(null);
    none.save('k', entry);
    expect(none.load('k')).toBeNull();
    none.clear('k');

    const broken = new ResumeStore({
      getItem: () => {
        throw new Error('blocked');
      },
      setItem: () => {
        throw new Error('full');
      },
      removeItem: () => {
        throw new Error('blocked');
      },
    });
    broken.save('k', entry);
    expect(broken.load('k')).toBeNull();
    broken.clear('k');
  });
});
