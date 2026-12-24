import { ConfigStateService } from '@abp/ng.core';
import { TestBed } from '@angular/core/testing';
import { UploadPolicyService } from './upload-policy.service';

const MiB = 1024 * 1024;

function policyWith(getSetting: (key: string) => string | undefined): UploadPolicyService {
  TestBed.configureTestingModule({
    providers: [{ provide: ConfigStateService, useValue: { getSetting } }],
  });
  return TestBed.inject(UploadPolicyService);
}

describe('UploadPolicyService', () => {
  it('reads the two office settings from the application configuration', () => {
    const asked: string[] = [];
    const policy = policyWith((key) => {
      asked.push(key);
      return key.endsWith('LargeFilesEnabled') ? 'true' : '500';
    });
    expect(policy.choose(50 * MiB).route).toBe('chunked');
    expect(asked).toContain('CaseEvaluation.Uploads.LargeFilesEnabled');
    expect(asked).toContain('CaseEvaluation.Uploads.LargeFilesMaxMegabytes');
    expect(policy.limitBytes()).toBe(500 * MiB);
  });

  it('reads a configuration that has no such setting as OFF', () => {
    const policy = policyWith(() => undefined);
    expect(policy.choose(50 * MiB).route).toBe('single');
    expect(policy.limitBytes()).toBe(10 * MiB);
  });

  it('reads a configuration that throws as OFF', () => {
    const policy = policyWith(() => {
      throw new Error('configuration not loaded');
    });
    expect(policy.choose(50 * MiB).route).toBe('single');
    expect(policy.limitBytes()).toBe(10 * MiB);
  });
});
