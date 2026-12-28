import { HttpEvent, HttpHandlerFn, HttpRequest, HttpResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Observable, lastValueFrom, of, throwError } from 'rxjs';
import { PasswordPromptService } from '@core/services/password-prompt.service';
import { ApiError } from './error.interceptor';
import {
  PASSWORD_PROMPT_CANCELLED_CODE,
  passwordRequiredInterceptor,
} from './password-required.interceptor';

function passwordRequiredError(detail = 'Password required'): ApiError {
  const error = new ApiError(detail);
  error.statusCode = 403;
  error.code = 'password_required';
  return error;
}

function lockoutError(seconds: number): ApiError {
  const error = new ApiError('Account is locked');
  error.statusCode = 429;
  error.retryAfterSeconds = seconds;
  return error;
}

function success(body: unknown = { ok: true }): Observable<HttpEvent<unknown>> {
  return of(new HttpResponse<unknown>({ body }));
}

function settle(): Promise<void> {
  return new Promise((resolve) => setTimeout(resolve, 0));
}

describe('passwordRequiredInterceptor', () => {
  let prompt: PasswordPromptService;

  beforeEach(() => {
    TestBed.configureTestingModule({});
    prompt = TestBed.inject(PasswordPromptService);
  });

  afterEach(() => {
    prompt.cancel();
  });

  function run(req: HttpRequest<unknown>, next: HttpHandlerFn): Promise<unknown> {
    return lastValueFrom(
      TestBed.runInInjectionContext(() => passwordRequiredInterceptor(req, next)),
    );
  }

  it('passes other errors through without prompting', async () => {
    const failure = new ApiError('boom');
    failure.statusCode = 500;
    const failurePromise = run(new HttpRequest('GET', '/api/account/api-key'), () =>
      throwError(() => failure),
    );
    failurePromise.catch(() => undefined);

    await expect(failurePromise).rejects.toBe(failure);
    expect(prompt.state()).toBeNull();
  });

  it('passes a request that already has the header through untouched', async () => {
    const failure = passwordRequiredError('Invalid password');
    let calls = 0;
    const request = new HttpRequest('GET', '/api/account/api-key').clone({
      setHeaders: { 'X-Current-Password': 'already-there' },
    });
    const failurePromise = run(request, () => {
      calls++;
      return throwError(() => failure);
    });
    failurePromise.catch(() => undefined);

    await expect(failurePromise).rejects.toBe(failure);
    expect(calls).toBe(1);
    expect(prompt.state()).toBeNull();
  });

  it('prompts for the password, sends it encoded and retries once', async () => {
    const seen: HttpRequest<unknown>[] = [];
    const handler: HttpHandlerFn = (req) => {
      seen.push(req);
      return seen.length === 1 ? throwError(() => passwordRequiredError()) : success();
    };

    const result = run(new HttpRequest('GET', '/api/account/api-key'), handler);
    await settle();

    expect(prompt.state()).not.toBeNull();
    prompt.submit('päss密');
    await result;

    expect(seen).toHaveLength(2);
    expect(seen[0].headers.has('X-Current-Password')).toBe(false);
    expect(seen[1].headers.get('X-Current-Password')).toBe(encodeURIComponent('päss密'));
  });

  it('shows a wrong password error in the dialog and lets the user try again', async () => {
    const seen: HttpRequest<unknown>[] = [];
    const handler: HttpHandlerFn = (req) => {
      seen.push(req);
      if (seen.length === 1) {
        return throwError(() => passwordRequiredError());
      }
      if (req.headers.get('X-Current-Password') !== encodeURIComponent('right-secret')) {
        return throwError(() => passwordRequiredError('Invalid password'));
      }
      return success();
    };

    const result = run(new HttpRequest('GET', '/api/account/api-key'), handler);
    await settle();

    prompt.submit('wrong-secret');
    await settle();

    expect(prompt.state()?.error).toBe('Invalid password');
    expect(seen).toHaveLength(2);

    prompt.submit('right-secret');
    await result;

    expect(seen).toHaveLength(3);
    expect(seen[2].headers.get('X-Current-Password')).toBe(encodeURIComponent('right-secret'));
    expect(prompt.state()).toBeNull();
  });

  it('shows the lockout time in the dialog and lets the user try again', async () => {
    const seen: HttpRequest<unknown>[] = [];
    const handler: HttpHandlerFn = (req) => {
      seen.push(req);
      if (seen.length === 1) {
        return throwError(() => passwordRequiredError());
      }
      if (seen.length === 2) {
        return throwError(() => lockoutError(5));
      }
      return success();
    };

    const result = run(new HttpRequest('GET', '/api/account/api-key'), handler);
    await settle();

    prompt.submit('wrong-secret');
    await settle();

    expect(prompt.state()?.error).toBe('Too many attempts, try again in 5 seconds');
    expect(seen).toHaveLength(2);

    prompt.submit('right-secret');
    await result;

    expect(seen).toHaveLength(3);
    expect(seen[2].headers.get('X-Current-Password')).toBe(encodeURIComponent('right-secret'));
    expect(prompt.state()).toBeNull();
  });

  it('ends the request with a calm error when cancelled', async () => {
    let calls = 0;
    const outcome = run(new HttpRequest('GET', '/api/account/api-key'), () => {
      calls++;
      return throwError(() => passwordRequiredError());
    }).catch((error: unknown) => error);
    await settle();

    prompt.cancel();
    const error = await outcome;

    expect(calls).toBe(1);
    expect(error).toBeInstanceOf(ApiError);
    expect((error as ApiError).message).toBe('Password prompt cancelled');
    expect((error as ApiError).code).toBe(PASSWORD_PROMPT_CANCELLED_CODE);
    expect(prompt.state()).toBeNull();
  });

  it('keeps the base path on the retried request', async () => {
    const seen: HttpRequest<unknown>[] = [];
    const handler: HttpHandlerFn = (req) => {
      seen.push(req);
      return seen.length === 1 ? throwError(() => passwordRequiredError()) : success();
    };

    const result = run(new HttpRequest('GET', '/cleanuparr/api/account/api-key'), handler);
    await settle();
    prompt.submit('secret');
    await result;

    expect(seen[0].url).toBe('/cleanuparr/api/account/api-key');
    expect(seen[1].url).toBe('/cleanuparr/api/account/api-key');
    expect(seen[1].headers.get('X-Current-Password')).toBe('secret');
  });
});
