import {
  HttpClient,
  HttpBackend,
  HttpErrorResponse,
  HttpEvent,
  HttpRequest,
  HttpResponse,
  provideHttpClient,
  withInterceptors,
} from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { lastValueFrom, Observable, of, throwError } from 'rxjs';
import {
  ACCESS_TOKEN_KEY,
  AuthService,
  REFRESH_TOKEN_KEY,
  TokenResponse,
} from '@core/auth/auth.service';
import { ApplicationPathService } from '@core/services/base-path.service';
import { PasswordPromptService } from '@core/services/password-prompt.service';
import { APP_HTTP_INTERCEPTORS } from './app-interceptors';
import { ApiError } from './error.interceptor';
import { PASSWORD_PROMPT_CANCELLED_CODE } from './password-required.interceptor';

type BackendHandler = (request: HttpRequest<unknown>) => Observable<HttpEvent<unknown>>;

function jwt(secondsFromNow: number): string {
  const expires = Math.floor(Date.now() / 1000) + secondsFromNow;
  return `header.${btoa(JSON.stringify({ exp: expires }))}.signature`;
}

function success(body: unknown = {}): Observable<HttpEvent<unknown>> {
  return of(new HttpResponse<unknown>({ status: 200, body }));
}

function failure(status: number, body: unknown): Observable<never> {
  return throwError(() => new HttpErrorResponse({ status, error: body }));
}

function tokens(accessToken: string, refreshToken: string): TokenResponse {
  return { accessToken, refreshToken, expiresIn: 900 };
}

function settle(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

describe('app HTTP interceptors', () => {
  let activeAuth: AuthService | null = null;

  afterEach(() => {
    activeAuth?.logout();
    activeAuth = null;
    localStorage.clear();
    vi.restoreAllMocks();
  });

  function setup(handler: BackendHandler, basePath = '/cleanuparr') {
    const requests: HttpRequest<unknown>[] = [];
    const backend = {
      handle: (req: HttpRequest<unknown>): Observable<HttpEvent<unknown>> => {
        requests.push(req);
        return handler(req);
      },
    };

    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors(APP_HTTP_INTERCEPTORS)),
        { provide: HttpBackend, useValue: backend },
        { provide: ApplicationPathService, useValue: { getBasePath: () => basePath } },
        { provide: Router, useValue: { navigate: () => Promise.resolve(true) } },
      ],
    });

    const http = TestBed.inject(HttpClient);
    const auth = TestBed.inject(AuthService);
    const prompt = TestBed.inject(PasswordPromptService);
    activeAuth = auth;
    return { http, auth, prompt, requests };
  }

  it('refreshes before retrying an expired access token and prompts once with the password kept', async () => {
    const oldToken = jwt(3600);
    const expiredToken = jwt(-60);
    const freshToken = jwt(7200);
    localStorage.setItem(ACCESS_TOKEN_KEY, oldToken);
    localStorage.setItem(REFRESH_TOKEN_KEY, 'refresh-1');

    const { http, prompt, requests } = setup((req) => {
      if (req.url === '/cleanuparr/api/auth/refresh') {
        return success(tokens(freshToken, 'refresh-2'));
      }
      if (req.url === '/cleanuparr/api/account/api-key') {
        if (!req.headers.has('X-Current-Password')) {
          return failure(403, { code: 'password_required', detail: 'Password required' });
        }
        if (req.headers.get('Authorization') !== `Bearer ${freshToken}`) {
          return failure(401, { detail: 'Unauthorized' });
        }
        return success({ apiKey: 'live-key' });
      }
      return success();
    });
    const promptSpy = vi.spyOn(prompt, 'prompt');

    const resultPromise = lastValueFrom(http.get<{ apiKey: string }>('/api/account/api-key'));
    await settle();
    expect(prompt.state()).not.toBeNull();

    localStorage.setItem(ACCESS_TOKEN_KEY, expiredToken);
    prompt.submit('päss密');
    const result = await resultPromise;

    expect(result.apiKey).toBe('live-key');
    expect(promptSpy).toHaveBeenCalledTimes(1);
    expect(prompt.state()).toBeNull();

    const accountRequests = requests.filter((req) => req.url.endsWith('/api/account/api-key'));
    expect(accountRequests.map((req) => req.url)).toEqual([
      '/cleanuparr/api/account/api-key',
      '/cleanuparr/api/account/api-key',
    ]);
    expect(requests.filter((req) => req.url.endsWith('/api/auth/refresh'))).toHaveLength(1);
    const finalRequest = accountRequests[accountRequests.length - 1];
    expect(finalRequest.headers.get('Authorization')).toBe(`Bearer ${freshToken}`);
    expect(finalRequest.headers.get('X-Current-Password')).toBe(encodeURIComponent('päss密'));
  });

  it('refreshes after a 401 on the password retry and sends the fresh token with the password', async () => {
    const oldToken = jwt(3600);
    const freshToken = jwt(7200);
    localStorage.setItem(ACCESS_TOKEN_KEY, oldToken);
    localStorage.setItem(REFRESH_TOKEN_KEY, 'refresh-1');

    const { http, prompt, requests } = setup((req) => {
      if (req.url === '/cleanuparr/api/auth/refresh') {
        return success(tokens(freshToken, 'refresh-2'));
      }
      if (req.url === '/cleanuparr/api/account/api-key') {
        if (!req.headers.has('X-Current-Password')) {
          return failure(403, { code: 'password_required', detail: 'Password required' });
        }
        if (req.headers.get('Authorization') !== `Bearer ${freshToken}`) {
          return failure(401, { detail: 'Unauthorized' });
        }
        return success({ apiKey: 'live-key' });
      }
      return success();
    });
    const promptSpy = vi.spyOn(prompt, 'prompt');

    const resultPromise = lastValueFrom(http.get<{ apiKey: string }>('/api/account/api-key'));
    await settle();
    prompt.submit('secret');
    const result = await resultPromise;

    expect(result.apiKey).toBe('live-key');
    expect(promptSpy).toHaveBeenCalledTimes(1);
    expect(requests.filter((req) => req.url.endsWith('/api/auth/refresh'))).toHaveLength(1);

    const accountRequests = requests.filter((req) => req.url.endsWith('/api/account/api-key'));
    expect(accountRequests.map((req) => req.url)).toEqual([
      '/cleanuparr/api/account/api-key',
      '/cleanuparr/api/account/api-key',
      '/cleanuparr/api/account/api-key',
    ]);
    const finalRequest = accountRequests[accountRequests.length - 1];
    expect(finalRequest.headers.get('Authorization')).toBe(`Bearer ${freshToken}`);
    expect(finalRequest.headers.get('X-Current-Password')).toBe(encodeURIComponent('secret'));
  });

  it('cancels the prompt and fails the request when the session logs out', async () => {
    localStorage.setItem(ACCESS_TOKEN_KEY, jwt(3600));
    localStorage.setItem(REFRESH_TOKEN_KEY, 'refresh-1');

    const { http, auth, prompt, requests } = setup((req) => {
      if (req.url === '/cleanuparr/api/account/api-key') {
        return failure(403, { code: 'password_required', detail: 'Password required' });
      }
      return success();
    });

    const outcome = lastValueFrom(http.get('/api/account/api-key')).catch((error: unknown) => error);
    await settle();
    expect(prompt.state()).not.toBeNull();

    auth.logout();
    const error = await outcome;

    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).code).toBe(PASSWORD_PROMPT_CANCELLED_CODE);
    expect(prompt.state()).toBeNull();
    expect(requests.filter((req) => req.url === '/cleanuparr/api/account/api-key')).toHaveLength(1);
  });

  it('maps non-password errors through errorInterceptor without prompting', async () => {
    localStorage.setItem(ACCESS_TOKEN_KEY, jwt(3600));
    localStorage.setItem(REFRESH_TOKEN_KEY, 'refresh-1');

    const { http, prompt } = setup(() => failure(403, { code: 'forbidden', detail: 'Not allowed' }));
    const promptSpy = vi.spyOn(prompt, 'prompt');

    const error = await lastValueFrom(http.get('/api/account/api-key')).catch((err: unknown) => err);

    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).statusCode).toBe(403);
    expect((error as ApiError).code).toBe('forbidden');
    expect((error as ApiError).message).toBe('Not allowed');
    expect(promptSpy).not.toHaveBeenCalled();
  });
});
