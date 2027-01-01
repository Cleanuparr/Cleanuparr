import { HttpClient } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { Observable, of, Subject, throwError } from 'rxjs';
import { ApiError } from '@core/interceptors/error.interceptor';
import { PasswordPromptService } from '@core/services/password-prompt.service';
import { ACCESS_TOKEN_KEY, AuthService, AuthStatus, REFRESH_TOKEN_KEY, RefreshedLogin, TokenResponse } from './auth.service';
import { ROUTES } from '@shared/routes';

const NOW_MS = Date.UTC(2026, 6, 31, 12, 0, 0);
const NOW_SEC = Math.floor(NOW_MS / 1000);

describe('AuthService', () => {
  interface SetupOptions {
    status?: Observable<AuthStatus>;
    responses?: Record<string, Observable<unknown>>;
  }

  let active: AuthService | null = null;

  function jwt(secondsFromNow: number): string {
    return `header.${btoa(JSON.stringify({ exp: NOW_SEC + secondsFromNow }))}.signature`;
  }

  function base64UrlJwt(secondsFromNow: number): string {
    const encoded = btoa(JSON.stringify({ exp: NOW_SEC + secondsFromNow, pad: '??' }));
    return `header.${encoded.replace(/\+/g, '-').replace(/\//g, '_')}.signature`;
  }

  function tokens(accessToken: string, refreshToken = 'refresh-token'): TokenResponse {
    return { accessToken, refreshToken, expiresIn: 900 };
  }

  function apiError(statusCode: number): ApiError {
    const error = new ApiError(`failed with ${statusCode}`);
    error.statusCode = statusCode;
    return error;
  }

  function status(overrides: Partial<AuthStatus> = {}): AuthStatus {
    return { setupCompleted: true, plexLinked: false, ...overrides };
  }

  function setup(options: SetupOptions = {}) {
    const gets: string[] = [];
    const posts: { url: string; body: unknown }[] = [];
    const setupTokens: Record<string, string | undefined> = {};
    const navigations: unknown[][] = [];

    const http = {
      get: (url: string): Observable<unknown> => {
        gets.push(url);
        return options.status ?? of(status());
      },
      post: (url: string, body: unknown, request?: { headers?: Record<string, string> }): Observable<unknown> => {
        posts.push({ url, body });
        setupTokens[url] = request?.headers?.['X-Setup-Token'];
        return options.responses?.[url] ?? of({});
      },
    };

    const router = {
      navigate: (commands: unknown[]): Promise<boolean> => {
        navigations.push(commands);
        return Promise.resolve(true);
      },
    };

    TestBed.configureTestingModule({
      providers: [
        { provide: HttpClient, useValue: http },
        { provide: Router, useValue: router },
      ],
    });

    const service = TestBed.inject(AuthService);
    active = service;

    const postsTo = (url: string) => posts.filter((post) => post.url === url);

    return { service, gets, posts, postsTo, setupTokens, navigations };
  }

  beforeEach(() => {
    localStorage.clear();
    vi.useFakeTimers();
    vi.setSystemTime(NOW_MS);
  });

  afterEach(() => {
    if (active) {
      active.logout();
      active = null;
    }
    vi.useRealTimers();
    localStorage.clear();
  });

  describe('isTokenExpired', () => {
    it('treats a missing token as expired', () => {
      const { service } = setup();

      expect(service.isTokenExpired()).toBe(true);
    });

    it('reports a token living well beyond the buffer as valid', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(600));
      const { service } = setup();

      expect(service.isTokenExpired(60)).toBe(false);
    });

    it('reports a token expiring inside the buffer window as expired', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(45));
      const { service } = setup();

      expect(service.isTokenExpired(60)).toBe(true);
      expect(service.isTokenExpired(30)).toBe(false);
    });

    it('defaults to a thirty second buffer', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(29));
      const { service } = setup();

      expect(service.isTokenExpired()).toBe(true);
    });

    it('treats the exact buffer boundary as expired', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(30));
      const { service } = setup();

      expect(service.isTokenExpired(30)).toBe(true);
    });

    it('decodes a base64url payload containing substituted characters', () => {
      const token = base64UrlJwt(600);
      expect(token).toContain('_');

      localStorage.setItem(ACCESS_TOKEN_KEY, token);
      const { service } = setup();

      expect(service.isTokenExpired(60)).toBe(false);
    });

    it('treats a token without a payload segment as expired', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, 'garbage');
      const { service } = setup();

      expect(service.isTokenExpired()).toBe(true);
    });

    it('treats an undecodable payload as expired', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, 'header.!!!not-base64!!!.signature');
      const { service } = setup();

      expect(service.isTokenExpired()).toBe(true);
    });

    it('treats a payload that is not json as expired', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, `header.${btoa('plain text')}.signature`);
      const { service } = setup();

      expect(service.isTokenExpired()).toBe(true);
    });

    it('treats a non numeric exp claim as expired', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, `header.${btoa(JSON.stringify({ exp: 'soon' }))}.sig`);
      const { service } = setup();

      expect(service.isTokenExpired()).toBe(true);
    });
  });

  describe('token storage', () => {
    it('reads back the stored access token', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, 'stored');
      const { service } = setup();

      expect(service.getAccessToken()).toBe('stored');
    });

    it('reports no access token when none is stored', () => {
      const { service } = setup();

      expect(service.getAccessToken()).toBeNull();
    });

    it('reports whether a refresh token is stored', () => {
      const { service } = setup();

      expect(service.hasRefreshToken()).toBe(false);

      localStorage.setItem(REFRESH_TOKEN_KEY, 'refresh');

      expect(service.hasRefreshToken()).toBe(true);
    });

    it('keeps the persisted token keys stable', () => {
      expect(ACCESS_TOKEN_KEY).toBe('access_token');
      expect(REFRESH_TOKEN_KEY).toBe('refresh_token');
    });
  });

  describe('login', () => {
    it('stores tokens and authenticates when two factor is not required', () => {
      const { service } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(600), 'r1') }),
        },
      });

      service.login('user', 'pass').subscribe();

      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBe(jwt(600));
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('r1');
      expect(service.isAuthenticated()).toBe(true);
    });

    it('withholds authentication while two factor is pending', () => {
      const { service } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: true, loginToken: 'login-token' }),
        },
      });

      service.login('user', 'pass').subscribe();

      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBeNull();
      expect(service.isAuthenticated()).toBe(false);
    });

    it('authenticates once the two factor code is verified', () => {
      const { service, posts } = setup({
        responses: { '/api/auth/login/2fa': of(tokens(jwt(600), 'r2')) },
      });

      service.verify2fa('login-token', '123456').subscribe();

      expect(posts[0].body).toEqual({
        loginToken: 'login-token',
        code: '123456',
        isRecoveryCode: false,
      });
      expect(service.isAuthenticated()).toBe(true);
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('r2');
    });

    it('forwards the recovery code flag', () => {
      const { service, posts } = setup({
        responses: { '/api/auth/login/2fa': of(tokens(jwt(600))) },
      });

      service.verify2fa('login-token', 'recovery', true).subscribe();

      expect(posts[0].body).toEqual({
        loginToken: 'login-token',
        code: 'recovery',
        isRecoveryCode: true,
      });
    });

    it('sends the plex pin id and pin token when verifying', () => {
      const { service, posts } = setup({
        responses: { '/api/auth/login/plex/verify': of({ completed: false }) },
      });

      service.verifyPlexPin(42, 'pin-token').subscribe();

      expect(posts).toContainEqual({
        url: '/api/auth/login/plex/verify',
        body: { pinId: 42, pinToken: 'pin-token' },
      });
    });

    it('authenticates when the plex pin verification completes with tokens', () => {
      const { service } = setup({
        responses: {
          '/api/auth/login/plex/verify': of({ completed: true, tokens: tokens(jwt(600)) }),
        },
      });

      service.verifyPlexPin(42, 'pin-token').subscribe();

      expect(service.isAuthenticated()).toBe(true);
    });

    it('stays unauthenticated while the plex pin is still pending', () => {
      const { service } = setup({
        responses: { '/api/auth/login/plex/verify': of({ completed: false }) },
      });

      service.verifyPlexPin(42, 'pin-token').subscribe();

      expect(service.isAuthenticated()).toBe(false);
      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBeNull();
    });

    it('authenticates when the oidc code is exchanged', () => {
      const { service } = setup({
        responses: { '/api/auth/oidc/exchange': of(tokens(jwt(600), 'r3')) },
      });

      service.exchangeOidcCode('code').subscribe();

      expect(service.isAuthenticated()).toBe(true);
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('r3');
    });
  });

  describe('setup flow', () => {
    it('marks setup complete only once the server confirms', () => {
      const { service, posts } = setup({
        responses: { '/api/auth/setup/complete': of({ message: 'ok' }) },
      });

      expect(service.isSetupComplete()).toBe(false);

      service.completeSetup().subscribe();

      expect(posts[0].url).toBe('/api/auth/setup/complete');
      expect(service.isSetupComplete()).toBe(true);
    });

    it('posts the credentials when creating the account', () => {
      const { service, posts } = setup({
        responses: { '/api/auth/setup/account': of({ userId: 'u1', setupToken: 'setup-token' }) },
      });

      service.createAccount('user', 'pass').subscribe();

      expect(posts[0]).toEqual({
        url: '/api/auth/setup/account',
        body: { username: 'user', password: 'pass' },
      });
    });

    it('sends the setup token with the two factor and Plex steps until setup completes', () => {
      const { service, setupTokens } = setup({
        responses: { '/api/auth/setup/account': of({ userId: 'u1', setupToken: 'setup-token' }) },
      });

      const runSteps = (): void => {
        service.generateTotpSetup().subscribe();
        service.verifyTotpSetup('123456').subscribe();
        service.requestSetupPlexPin().subscribe();
        service.verifySetupPlexPin(1).subscribe();
      };
      const sentTokens = (): (string | undefined)[] => [
        setupTokens['/api/auth/setup/2fa/generate'],
        setupTokens['/api/auth/setup/2fa/verify'],
        setupTokens['/api/auth/setup/plex/pin'],
        setupTokens['/api/auth/setup/plex/verify'],
      ];

      service.createAccount('user', 'pass').subscribe();
      runSteps();
      expect(sentTokens()).toEqual(['setup-token', 'setup-token', 'setup-token', 'setup-token']);

      service.completeSetup().subscribe();
      runSteps();
      expect(sentTokens()).toEqual(['', '', '', '']);
    });

    it('does not authenticate from the two factor setup endpoints', () => {
      const { service, posts } = setup({
        responses: {
          '/api/auth/setup/2fa/generate': of({ secret: 's', qrCodeUri: 'q', recoveryCodes: [] }),
          '/api/auth/setup/2fa/verify': of({ message: 'ok' }),
        },
      });

      service.generateTotpSetup().subscribe();
      service.verifyTotpSetup('123456').subscribe();

      expect(posts.map((post) => post.url)).toEqual([
        '/api/auth/setup/2fa/generate',
        '/api/auth/setup/2fa/verify',
      ]);
      expect(service.isAuthenticated()).toBe(false);
    });
  });

  describe('checkStatus', () => {
    it('publishes every flag from the response', () => {
      const { service } = setup({
        status: of(
          status({
            setupCompleted: true,
            plexLinked: true,
            oidcEnabled: true,
            oidcProviderName: 'Authelia',
            oidcExclusiveMode: true,
          }),
        ),
      });

      service.checkStatus().subscribe();

      expect(service.isSetupComplete()).toBe(true);
      expect(service.plexLinked()).toBe(true);
      expect(service.oidcEnabled()).toBe(true);
      expect(service.oidcProviderName()).toBe('Authelia');
      expect(service.oidcExclusiveMode()).toBe(true);
      expect(service.isLoading()).toBe(false);
    });

    it('defaults the optional oidc flags when the server omits them', () => {
      const { service } = setup({ status: of(status()) });

      service.checkStatus().subscribe();

      expect(service.oidcEnabled()).toBe(false);
      expect(service.oidcProviderName()).toBe('');
      expect(service.oidcExclusiveMode()).toBe(false);
    });

    it('authenticates without any token when the trusted network bypass is active', () => {
      const { service, postsTo } = setup({
        status: of(status({ authBypassActive: true })),
      });

      service.checkStatus().subscribe();

      expect(service.isAuthenticated()).toBe(true);
      expect(service.isLoading()).toBe(false);
      expect(postsTo('/api/auth/refresh')).toHaveLength(0);
    });

    it('ignores the bypass while setup is incomplete', () => {
      const { service } = setup({
        status: of(status({ setupCompleted: false, authBypassActive: true })),
      });

      service.checkStatus().subscribe();

      expect(service.isAuthenticated()).toBe(false);
    });

    it('authenticates from a still valid stored token', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(600));
      const { service, postsTo } = setup({ status: of(status()) });

      service.checkStatus().subscribe();

      expect(service.isAuthenticated()).toBe(true);
      expect(service.isLoading()).toBe(false);
      expect(postsTo('/api/auth/refresh')).toHaveLength(0);
    });

    it('stays unauthenticated when setup is incomplete even with a stored token', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(600));
      const { service } = setup({ status: of(status({ setupCompleted: false })) });

      service.checkStatus().subscribe();

      expect(service.isAuthenticated()).toBe(false);
      expect(service.isLoading()).toBe(false);
    });

    it('stays unauthenticated when nothing is stored', () => {
      const { service } = setup({ status: of(status()) });

      service.checkStatus().subscribe();

      expect(service.isAuthenticated()).toBe(false);
      expect(service.isLoading()).toBe(false);
    });

    it('refreshes a nearly expired stored token and authenticates on success', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(30));
      localStorage.setItem(REFRESH_TOKEN_KEY, 'stored-refresh');
      const { service, postsTo, navigations } = setup({
        status: of(status()),
        responses: { '/api/auth/refresh': of(tokens(jwt(900), 'rotated')) },
      });

      service.checkStatus().subscribe();

      expect(postsTo('/api/auth/refresh')).toHaveLength(1);
      expect(service.isAuthenticated()).toBe(true);
      expect(service.isLoading()).toBe(false);
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('rotated');
      expect(navigations).toHaveLength(0);
    });

    it('redirects to login when the stored token is expired and cannot be refreshed', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(30));
      const { service, navigations } = setup({ status: of(status()) });

      service.checkStatus().subscribe();

      expect(service.isAuthenticated()).toBe(false);
      expect(service.isLoading()).toBe(false);
      expect(navigations).toEqual([[ROUTES.login]]);
    });

    it('flags a connection error and emits an empty status when the request fails', () => {
      const { service } = setup({ status: throwError(() => apiError(503)) });

      const received: AuthStatus[] = [];
      service.checkStatus().subscribe((value) => received.push(value));

      expect(service.connectionError()).toBe(true);
      expect(service.isLoading()).toBe(false);
      expect(received).toEqual([{ setupCompleted: false, plexLinked: false }]);
    });

    it('clears a previous connection error on a successful retry', () => {
      let response: Observable<AuthStatus> = throwError(() => apiError(503));
      const http = {
        get: (): Observable<unknown> => response,
        post: (): Observable<unknown> => of({}),
      };
      TestBed.configureTestingModule({
        providers: [
          { provide: HttpClient, useValue: http },
          { provide: Router, useValue: { navigate: () => Promise.resolve(true) } },
        ],
      });
      const service = TestBed.inject(AuthService);
      active = service;

      service.checkStatus().subscribe();
      expect(service.connectionError()).toBe(true);

      response = of(status());
      service.retryConnection().subscribe();

      expect(service.connectionError()).toBe(false);
      expect(service.isLoading()).toBe(false);
    });

    it('requests the status endpoint', () => {
      const { service, gets } = setup();

      service.checkStatus().subscribe();

      expect(gets).toEqual(['/api/auth/status']);
    });
  });

  describe('refreshToken', () => {
    it('resolves to null without calling the server when no refresh token is stored', () => {
      const { service, posts } = setup();

      let result: RefreshedLogin | null | undefined;
      service.refreshToken().subscribe((value) => {
        result = value;
      });

      expect(result).toBeNull();
      expect(posts).toHaveLength(0);
    });

    it('stores the rotated tokens and authenticates', () => {
      localStorage.setItem(REFRESH_TOKEN_KEY, 'old-refresh');
      const { service, posts } = setup({
        responses: { '/api/auth/refresh': of(tokens(jwt(900), 'new-refresh')) },
      });

      service.refreshToken().subscribe();

      expect(posts[0]).toEqual({
        url: '/api/auth/refresh',
        body: { refreshToken: 'old-refresh' },
      });
      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBe(jwt(900));
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('new-refresh');
      expect(service.isAuthenticated()).toBe(true);
    });

    it('shares a single in-flight request between concurrent callers', () => {
      localStorage.setItem(REFRESH_TOKEN_KEY, 'old-refresh');
      const { service, postsTo } = setup({
        responses: { '/api/auth/refresh': of(tokens(jwt(900))) },
      });

      const first = service.refreshToken();
      const second = service.refreshToken();

      expect(second).toBe(first);

      const results: (RefreshedLogin | null)[] = [];
      first.subscribe((value) => results.push(value));
      second.subscribe((value) => results.push(value));

      expect(postsTo('/api/auth/refresh')).toHaveLength(1);
      expect(results).toHaveLength(2);
      expect(results[0]).toBe(results[1]);
    });

    it('starts a new request once the previous refresh has settled', () => {
      localStorage.setItem(REFRESH_TOKEN_KEY, 'old-refresh');
      const { service, postsTo } = setup({
        responses: { '/api/auth/refresh': of(tokens(jwt(900))) },
      });

      service.refreshToken().subscribe();
      service.refreshToken().subscribe();

      expect(postsTo('/api/auth/refresh')).toHaveLength(2);
    });

    it('clears the session when the server definitively rejects the refresh token', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(600));
      localStorage.setItem(REFRESH_TOKEN_KEY, 'revoked');
      const { service } = setup({
        responses: { '/api/auth/refresh': throwError(() => apiError(401)) },
      });

      let result: RefreshedLogin | null | undefined;
      service.refreshToken().subscribe((value) => {
        result = value;
      });
      vi.advanceTimersByTime(1000);

      expect(result).toBeNull();
      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBeNull();
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBeNull();
      expect(service.isAuthenticated()).toBe(false);
    });

    it('cancels an open password prompt when the server rejects the refresh token', async () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(600));
      localStorage.setItem(REFRESH_TOKEN_KEY, 'revoked');
      const { service } = setup({
        responses: { '/api/auth/refresh': throwError(() => apiError(401)) },
      });
      const prompt = TestBed.inject(PasswordPromptService);
      const pending = prompt.prompt();

      service.refreshToken().subscribe();
      vi.advanceTimersByTime(1000);

      await expect(pending).resolves.toBeNull();
      expect(prompt.state()).toBeNull();
    });

    it('keeps the stored tokens and an open password prompt when the refresh fails for a transient reason', async () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(600));
      localStorage.setItem(REFRESH_TOKEN_KEY, 'still-good');
      const { service } = setup({
        responses: { '/api/auth/refresh': throwError(() => apiError(503)) },
      });

      const prompt = TestBed.inject(PasswordPromptService);
      const pending = prompt.prompt();

      let result: RefreshedLogin | null | undefined;
      service.refreshToken().subscribe((value) => {
        result = value;
      });

      expect(result).toBeNull();
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('still-good');
      expect(prompt.state()).not.toBeNull();
      prompt.cancel();
      await expect(pending).resolves.toBeNull();
    });

    it('keeps the session cleared when a refresh reply arrives after logout', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(600));
      localStorage.setItem(REFRESH_TOKEN_KEY, 'old-refresh');
      const reply = new Subject<TokenResponse>();
      const { service, postsTo } = setup({
        responses: { '/api/auth/refresh': reply.asObservable() },
      });
      service.checkStatus().subscribe();
      expect(service.isAuthenticated()).toBe(true);

      let result: RefreshedLogin | null | undefined;
      service.refreshToken().subscribe((value) => {
        result = value;
      });
      service.logout();
      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBeNull();
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBeNull();
      expect(service.isAuthenticated()).toBe(false);

      reply.next(tokens(jwt(900), 'late-refresh'));
      reply.complete();

      expect(result).toBeNull();
      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBeNull();
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBeNull();
      expect(service.isAuthenticated()).toBe(false);
      expect(postsTo('/api/auth/logout').map((post) => post.body)).toContainEqual({
        refreshToken: 'late-refresh',
      });

      vi.advanceTimersByTime(800_000);
      expect(postsTo('/api/auth/refresh')).toHaveLength(1);
    });

    it('keeps a new login when the old refresh is rejected after signing out', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(600));
      localStorage.setItem(REFRESH_TOKEN_KEY, 'old-refresh');
      const reply = new Subject<TokenResponse>();
      const { service } = setup({
        responses: {
          '/api/auth/refresh': reply.asObservable(),
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(3000), 'new-refresh') }),
        },
      });
      service.checkStatus().subscribe();
      service.refreshToken().subscribe();
      service.logout();
      service.login('user', 'pass').subscribe();

      reply.error(apiError(401));
      vi.advanceTimersByTime(1000);

      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBe(jwt(3000));
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('new-refresh');
      expect(service.isAuthenticated()).toBe(true);
    });

    it('keeps a new login when the old refresh succeeds after signing out', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(600));
      localStorage.setItem(REFRESH_TOKEN_KEY, 'old-refresh');
      const reply = new Subject<TokenResponse>();
      const { service, postsTo } = setup({
        responses: {
          '/api/auth/refresh': reply.asObservable(),
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(3000), 'new-refresh') }),
        },
      });
      service.checkStatus().subscribe();
      service.refreshToken().subscribe();
      service.logout();
      service.login('user', 'pass').subscribe();

      reply.next(tokens(jwt(900), 'late-refresh'));
      reply.complete();

      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBe(jwt(3000));
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('new-refresh');
      expect(service.isAuthenticated()).toBe(true);
      expect(postsTo('/api/auth/logout').map((post) => post.body)).toContainEqual({
        refreshToken: 'late-refresh',
      });

      vi.advanceTimersByTime(800_000);
      expect(postsTo('/api/auth/refresh')).toHaveLength(1);
    });
  });

  describe('refresh scheduling', () => {
    it('schedules a refresh at eighty percent of the remaining lifetime', () => {
      const { service, postsTo } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(1000)) }),
          '/api/auth/refresh': of(tokens(jwt(2000))),
        },
      });

      service.login('user', 'pass').subscribe();

      vi.advanceTimersByTime(799_999);
      expect(postsTo('/api/auth/refresh')).toHaveLength(0);

      vi.advanceTimersByTime(1);
      expect(postsTo('/api/auth/refresh')).toHaveLength(1);
    });

    it('refreshes immediately when the fresh token already sits inside the guard window', () => {
      const { service, postsTo } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(10)) }),
          '/api/auth/refresh': of(tokens(jwt(900))),
        },
      });

      service.login('user', 'pass').subscribe();

      expect(postsTo('/api/auth/refresh')).toHaveLength(1);
    });

    it('replaces the pending timer when a newer token arrives', () => {
      const calls: string[] = [];
      let loginTokens = tokens(jwt(1000), 'r1');
      const http = {
        get: (): Observable<unknown> => of(status()),
        post: (url: string): Observable<unknown> => {
          calls.push(url);
          if (url === '/api/auth/login') {
            return of({ requiresTwoFactor: false, tokens: loginTokens });
          }
          return of(tokens(jwt(5000)));
        },
      };
      TestBed.configureTestingModule({
        providers: [
          { provide: HttpClient, useValue: http },
          { provide: Router, useValue: { navigate: () => Promise.resolve(true) } },
        ],
      });
      const service = TestBed.inject(AuthService);
      active = service;

      service.login('user', 'pass').subscribe();
      loginTokens = tokens(jwt(2000), 'r2');
      service.login('user', 'pass').subscribe();

      vi.advanceTimersByTime(800_000);
      expect(calls.filter((url) => url === '/api/auth/refresh')).toHaveLength(0);

      vi.advanceTimersByTime(800_000);
      expect(calls.filter((url) => url === '/api/auth/refresh')).toHaveLength(1);
    });

    it('redirects to login when a scheduled refresh is rejected', () => {
      const { service, navigations } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(1000)) }),
          '/api/auth/refresh': throwError(() => apiError(401)),
        },
      });

      service.login('user', 'pass').subscribe();
      vi.advanceTimersByTime(801_000);

      expect(service.isAuthenticated()).toBe(false);
      expect(navigations).toEqual([[ROUTES.login]]);
    });

    it.each([0, 503])('Control: keeps the page when a scheduled refresh fails with status %i', (status) => {
      const { service, navigations } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(1000)) }),
          '/api/auth/refresh': throwError(() => apiError(status)),
        },
      });

      service.login('user', 'pass').subscribe();
      vi.advanceTimersByTime(800_000);

      expect(service.isAuthenticated()).toBe(true);
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('refresh-token');
      expect(navigations).toEqual([]);
    });

    it('redirects again on a second logout when the first redirect was refused', async () => {
      const { service, navigations } = setup();

      service.logout();
      await Promise.resolve();
      await Promise.resolve();
      service.logout();

      expect(navigations).toEqual([[ROUTES.login], [ROUTES.login]]);
    });

    it('Control: scheduled refresh rejection after logout navigates to login once', () => {
      const reply = new Subject<TokenResponse>();
      const { service, navigations } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(1000)) }),
          '/api/auth/refresh': reply.asObservable(),
        },
      });

      service.login('user', 'pass').subscribe();
      vi.advanceTimersByTime(800_000);
      service.logout();
      reply.error(apiError(401));
      vi.advanceTimersByTime(1000);

      expect(navigations).toEqual([[ROUTES.login]]);
    });

    it('does not schedule anything from an undecodable access token', () => {
      const { service, postsTo } = setup({
        responses: {
          '/api/auth/login': of({
            requiresTwoFactor: false,
            tokens: tokens('not-a-jwt'),
          }),
        },
      });

      service.login('user', 'pass').subscribe();

      vi.advanceTimersByTime(10_000_000);
      expect(postsTo('/api/auth/refresh')).toHaveLength(0);
    });

    it('cancels the pending refresh on logout', () => {
      const { service, postsTo } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(1000)) }),
        },
      });

      service.login('user', 'pass').subscribe();
      service.logout();

      vi.advanceTimersByTime(10_000_000);
      expect(postsTo('/api/auth/refresh')).toHaveLength(0);
    });
  });

  describe('logout', () => {
    it('revokes the refresh token server side and clears the local session', () => {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(600));
      localStorage.setItem(REFRESH_TOKEN_KEY, 'to-revoke');
      const { service, posts, navigations } = setup();
      service.checkStatus().subscribe();

      service.logout();

      expect(posts).toEqual([{ url: '/api/auth/logout', body: { refreshToken: 'to-revoke' } }]);
      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBeNull();
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBeNull();
      expect(service.isAuthenticated()).toBe(false);
      expect(navigations).toEqual([[ROUTES.login]]);
    });

    it('cancels an open password prompt', async () => {
      const { service } = setup();
      const prompt = TestBed.inject(PasswordPromptService);
      const pending = prompt.prompt();

      service.logout();

      await expect(pending).resolves.toBeNull();
      expect(prompt.state()).toBeNull();
    });

    it('skips the revocation call when no refresh token is stored', () => {
      const { service, posts, navigations } = setup();

      service.logout();

      expect(posts).toHaveLength(0);
      expect(navigations).toEqual([[ROUTES.login]]);
    });

    it('clears the session even when the revocation call fails', () => {
      localStorage.setItem(REFRESH_TOKEN_KEY, 'to-revoke');
      const { service, navigations } = setup({
        responses: { '/api/auth/logout': throwError(() => apiError(500)) },
      });

      service.logout();

      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBeNull();
      expect(navigations).toEqual([[ROUTES.login]]);
    });
  });

  describe('logout in another tab', () => {
    function removeTokensInOtherTab(): void {
      for (const key of [ACCESS_TOKEN_KEY, REFRESH_TOKEN_KEY]) {
        const oldValue = localStorage.getItem(key);
        localStorage.removeItem(key);
        window.dispatchEvent(new StorageEvent('storage', { key, oldValue, newValue: null }));
      }
    }

    function signIn(options: SetupOptions = {}) {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(900));
      localStorage.setItem(REFRESH_TOKEN_KEY, 'stored-refresh');
      const context = setup(options);
      context.service.checkStatus().subscribe();
      return context;
    }

    it('ends the session and opens the login page', () => {
      const { service, navigations, postsTo } = signIn();

      removeTokensInOtherTab();

      expect(service.isAuthenticated()).toBe(false);
      expect(navigations).toEqual([[ROUTES.login]]);
      expect(postsTo('/api/auth/logout')).toHaveLength(0);

      vi.advanceTimersByTime(900_000);
      expect(postsTo('/api/auth/refresh')).toHaveLength(0);
    });

    it('drops and revokes a refresh reply that arrives before the logout is announced', () => {
      const refresh = new Subject<unknown>();
      const { service, postsTo } = signIn({ responses: { '/api/auth/refresh': refresh } });
      const results: unknown[] = [];
      service.refreshToken().subscribe((result) => results.push(result));

      localStorage.removeItem(ACCESS_TOKEN_KEY);
      localStorage.removeItem(REFRESH_TOKEN_KEY);
      refresh.next(tokens(jwt(900), 'late-refresh'));
      refresh.complete();

      expect(results).toEqual([null]);
      expect(localStorage.getItem(ACCESS_TOKEN_KEY)).toBeNull();
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBeNull();
      expect(postsTo('/api/auth/logout').map((post) => post.body)).toEqual([{ refreshToken: 'late-refresh' }]);
    });

    it('uses the new login when a refresh reply arrives after the other tab signed in again', () => {
      const refresh = new Subject<unknown>();
      const { service, postsTo } = signIn({ responses: { '/api/auth/refresh': refresh } });
      const results: (string | undefined)[] = [];
      service.refreshToken().subscribe((result) => results.push(result?.accessToken));

      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(3000));
      localStorage.setItem(REFRESH_TOKEN_KEY, 'new-login');
      refresh.next(tokens(jwt(900), 'late-refresh'));
      refresh.complete();

      expect(results).toEqual([jwt(3000)]);
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('new-login');
      expect(postsTo('/api/auth/logout').map((post) => post.body)).toEqual([{ refreshToken: 'late-refresh' }]);
    });

    it('keeps the session when the other tab has signed in again', () => {
      const { service, navigations } = signIn();

      window.dispatchEvent(
        new StorageEvent('storage', { key: REFRESH_TOKEN_KEY, oldValue: 'older-refresh', newValue: null }),
      );

      expect(service.isAuthenticated()).toBe(true);
      expect(navigations).toHaveLength(0);
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('stored-refresh');
    });

    it('keeps the page open when the trusted network bypass is active', () => {
      const { service, navigations } = signIn({ status: of(status({ authBypassActive: true })) });

      removeTokensInOtherTab();

      expect(service.isAuthenticated()).toBe(true);
      expect(navigations).toHaveLength(0);
    });
  });

  describe('refresh in two tabs at the same moment', () => {
    function startRefusedRefresh(accessToken: string) {
      localStorage.setItem(ACCESS_TOKEN_KEY, accessToken);
      localStorage.setItem(REFRESH_TOKEN_KEY, 'shared-refresh');
      const refresh = new Subject<unknown>();
      const context = setup({ responses: { '/api/auth/refresh': refresh } });
      context.service.checkStatus().subscribe();
      const results: (string | undefined)[] = [];
      context.service.refreshToken().subscribe((result) => results.push(result?.accessToken));
      return { ...context, results, refuse: () => refresh.error(apiError(401)) };
    }

    function saveLoginOfOtherTab(): void {
      localStorage.setItem(ACCESS_TOKEN_KEY, jwt(1000));
      localStorage.setItem(REFRESH_TOKEN_KEY, 'rotated-refresh');
    }

    it.each([
      ['before', jwt(600)],
      ['after', jwt(600)],
      ['before', jwt(-10)],
    ])('uses the login that the other tab saved %s the refusal', (moment, accessToken) => {
      const { service, navigations, results, refuse, postsTo } = startRefusedRefresh(accessToken);

      if (moment === 'before') {
        saveLoginOfOtherTab();
      }
      refuse();
      if (moment === 'after') {
        vi.advanceTimersByTime(500);
        saveLoginOfOtherTab();
      }
      vi.advanceTimersByTime(1000);

      expect(results).toEqual([jwt(1000)]);
      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('rotated-refresh');
      expect(service.isAuthenticated()).toBe(true);
      expect(service.isLoading()).toBe(false);
      expect(navigations).toHaveLength(0);

      vi.advanceTimersByTime(800_000);
      expect(postsTo('/api/auth/refresh').map((post) => post.body)).toEqual([
        { refreshToken: 'shared-refresh' },
        { refreshToken: 'rotated-refresh' },
      ]);
    });

    it('leaves a login made in this tab alone while it waits for the other tab', () => {
      const { service, navigations, refuse } = startRefusedRefresh(jwt(600));
      refuse();
      service.logout();
      localStorage.setItem(REFRESH_TOKEN_KEY, 'login-after-logout');

      vi.advanceTimersByTime(1000);

      expect(localStorage.getItem(REFRESH_TOKEN_KEY)).toBe('login-after-logout');
      expect(service.isAuthenticated()).toBe(false);
      expect(navigations).toEqual([[ROUTES.login]]);
    });
  });

  describe('visibility recovery', () => {
    function becomeVisible(): void {
      document.dispatchEvent(new Event('visibilitychange'));
    }

    it('refreshes a token that expired while the tab was hidden', () => {
      const { service, postsTo } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(1000)) }),
          '/api/auth/refresh': of(tokens(jwt(2000))),
        },
      });
      service.login('user', 'pass').subscribe();

      vi.setSystemTime(NOW_MS + 990_000);
      becomeVisible();

      expect(postsTo('/api/auth/refresh')).toHaveLength(1);
      expect(service.isAuthenticated()).toBe(true);
    });

    it('redirects to login when the post sleep refresh is rejected', () => {
      const { service, navigations } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(1000)) }),
          '/api/auth/refresh': throwError(() => apiError(401)),
        },
      });
      service.login('user', 'pass').subscribe();

      vi.setSystemTime(NOW_MS + 990_000);
      becomeVisible();
      vi.advanceTimersByTime(1000);

      expect(navigations).toEqual([[ROUTES.login]]);
      expect(service.isAuthenticated()).toBe(false);
    });

    it('reschedules the frozen timer when the token is still valid', () => {
      const { service, postsTo } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(1000)) }),
          '/api/auth/refresh': of(tokens(jwt(5000))),
        },
      });
      service.login('user', 'pass').subscribe();

      vi.setSystemTime(NOW_MS + 500_000);
      becomeVisible();

      expect(postsTo('/api/auth/refresh')).toHaveLength(0);

      vi.advanceTimersByTime(399_999);
      expect(postsTo('/api/auth/refresh')).toHaveLength(0);

      vi.advanceTimersByTime(1);
      expect(postsTo('/api/auth/refresh')).toHaveLength(1);
    });

    it('ignores the event while the tab is hidden', () => {
      const { service, postsTo } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(1000)) }),
          '/api/auth/refresh': of(tokens(jwt(2000))),
        },
      });
      service.login('user', 'pass').subscribe();

      Object.defineProperty(document, 'visibilityState', {
        value: 'hidden',
        configurable: true,
      });

      vi.setSystemTime(NOW_MS + 990_000);
      becomeVisible();

      expect(postsTo('/api/auth/refresh')).toHaveLength(0);

      delete (document as unknown as Record<string, unknown>)['visibilityState'];
      expect(document.visibilityState).toBe('visible');
    });

    it('stops listening once the session is cleared', () => {
      const { service, postsTo } = setup({
        responses: {
          '/api/auth/login': of({ requiresTwoFactor: false, tokens: tokens(jwt(1000)) }),
          '/api/auth/refresh': of(tokens(jwt(2000))),
        },
      });
      service.login('user', 'pass').subscribe();
      service.logout();

      vi.setSystemTime(NOW_MS + 990_000);
      becomeVisible();

      expect(postsTo('/api/auth/refresh')).toHaveLength(0);
    });
  });
});
