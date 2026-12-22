import { TestBed } from '@angular/core/testing';
import { OAuthService } from 'angular-oauth2-oidc';
import { CHUNKED_UPLOAD_ENV } from './chunked-uploader';

describe('CHUNKED_UPLOAD_ENV token renewal', () => {
  function envWith(oauth: Partial<OAuthService> | null) {
    TestBed.configureTestingModule({
      providers: oauth ? [{ provide: OAuthService, useValue: oauth }] : [],
    });
    return TestBed.inject(CHUNKED_UPLOAD_ENV);
  }
  afterEach(() => TestBed.resetTestingModule());

  it('asks the app for a fresh token, once even when several chunks hit a 401 together', async () => {
    let release!: () => void;
    const refreshToken = jasmine
      .createSpy('refreshToken')
      .and.callFake(() => new Promise((resolve) => (release = () => resolve({}))));
    const env = envWith({ getRefreshToken: () => 'rt', refreshToken } as unknown as OAuthService);
    let done = 0;
    env.refreshAuth().subscribe(() => done++);
    env.refreshAuth().subscribe(() => done++);
    release();
    await Promise.resolve();
    await new Promise((r) => setTimeout(r));
    expect(refreshToken).toHaveBeenCalledTimes(1);
    expect(done).toBe(2);
  });

  it('carries on (no error) when the renewal fails', async () => {
    const env = envWith({
      getRefreshToken: () => 'rt',
      refreshToken: () => Promise.reject(new Error('refresh denied')),
    } as unknown as OAuthService);
    let done = false;
    let failed = false;
    env.refreshAuth().subscribe({ next: () => (done = true), error: () => (failed = true) });
    await new Promise((r) => setTimeout(r));
    expect(done).toBeTrue();
    expect(failed).toBeFalse();
  });

  it('does nothing without a refresh token (the emailed-link page) or without the OAuth service', () => {
    const refreshToken = jasmine.createSpy('refreshToken');
    let a = 0;
    envWith({ getRefreshToken: () => null, refreshToken } as unknown as OAuthService)
      .refreshAuth()
      .subscribe(() => a++);
    expect(a).toBe(1);
    expect(refreshToken).not.toHaveBeenCalled();
    TestBed.resetTestingModule();
    let b = 0;
    envWith(null)
      .refreshAuth()
      .subscribe(() => b++);
    expect(b).toBe(1);
  });
});
