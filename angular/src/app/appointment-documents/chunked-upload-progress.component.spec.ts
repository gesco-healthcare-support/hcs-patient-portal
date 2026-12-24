import { ComponentFixture, TestBed } from '@angular/core/testing';
import { ChunkedUploadProgressComponent, sizeLine } from './chunked-upload-progress.component';
import { UploadProgress, progressPercent } from './chunked-upload.models';

const MiB = 1024 * 1024;
const progress = (over: Partial<UploadProgress> = {}): UploadProgress => ({
  phase: 'sending',
  ackedBytes: 500 * MiB,
  totalBytes: 2000 * MiB,
  message: null,
  ...over,
});

describe('chunked upload progress', () => {
  it('computes the percent and never shows 100 before the upload is done', () => {
    expect(progressPercent(progress())).toBe(25);
    expect(progressPercent(progress({ ackedBytes: 2000 * MiB }))).toBe(99);
    expect(progressPercent(progress({ phase: 'done' }))).toBe(100);
    expect(progressPercent(progress({ totalBytes: 0, ackedBytes: 0 }))).toBe(0);
  });

  it('writes the size in MB', () => {
    expect(sizeLine(progress())).toBe('500 of 2,000 MB');
  });

  describe('component', () => {
    let fixture: ComponentFixture<ChunkedUploadProgressComponent>;
    const text = () => (fixture.nativeElement as HTMLElement).textContent ?? '';

    beforeEach(() => {
      fixture = TestBed.createComponent(ChunkedUploadProgressComponent);
      fixture.componentInstance.progress = progress();
      fixture.detectChanges();
    });

    it('shows the percent, the size and a Cancel button that emits', () => {
      expect(text()).toContain('25%');
      expect(text()).toContain('500 of 2,000 MB');
      let cancelled = 0;
      fixture.componentInstance.cancelled.subscribe(() => cancelled++);
      (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('button')?.click();
      expect(cancelled).toBe(1);
    });

    it('shows the waiting or retrying line only when there is one', () => {
      expect(text()).not.toContain('Waiting');
      fixture.componentInstance.progress = progress({ message: 'Waiting for a free upload slot.' });
      fixture.detectChanges();
      expect(text()).toContain('Waiting for a free upload slot.');
    });
  });
});
