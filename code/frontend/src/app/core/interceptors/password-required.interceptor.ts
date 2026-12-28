import { HttpEvent, HttpHandlerFn, HttpInterceptorFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { Observable, catchError, from, switchMap, throwError } from 'rxjs';
import { CURRENT_PASSWORD_HEADER, currentPasswordHeaders } from '@core/auth/current-password';
import { PasswordPromptService } from '@core/services/password-prompt.service';
import { ApiError } from './error.interceptor';

export const PASSWORD_PROMPT_CANCELLED_CODE = 'password_prompt_cancelled';

export function isPasswordPromptCancelled(error: unknown): boolean {
  return error instanceof ApiError && error.code === PASSWORD_PROMPT_CANCELLED_CODE;
}

function isPasswordRequired(error: unknown): error is ApiError {
  return error instanceof ApiError && error.statusCode === 403 && error.code === 'password_required';
}

function isLockout(error: unknown): error is ApiError {
  return (
    error instanceof ApiError && error.statusCode === 429 && error.retryAfterSeconds !== undefined
  );
}

function withPassword(req: HttpRequest<unknown>, password: string): HttpRequest<unknown> {
  return req.clone({ setHeaders: currentPasswordHeaders(password) });
}

function cancelledError(): ApiError {
  const error = new ApiError('Password prompt cancelled');
  error.statusCode = 403;
  error.code = PASSWORD_PROMPT_CANCELLED_CODE;
  return error;
}

export const passwordRequiredInterceptor: HttpInterceptorFn = (req, next) => {
  if (req.headers.has(CURRENT_PASSWORD_HEADER)) {
    return next(req);
  }

  const prompt = inject(PasswordPromptService);

  return next(req).pipe(
    catchError((error: unknown) => {
      if (!isPasswordRequired(error)) {
        return throwError(() => error);
      }
      return promptForPassword(req, next, prompt, null);
    }),
  );
};

function promptForPassword(
  req: HttpRequest<unknown>,
  next: HttpHandlerFn,
  prompt: PasswordPromptService,
  initialError: string | null,
): Observable<HttpEvent<unknown>> {
  const openPrompt = (error: string | null): Observable<HttpEvent<unknown>> =>
    from(prompt.prompt({ error })).pipe(
      switchMap((password) => {
        if (password === null) {
          return throwError(() => cancelledError());
        }

        return next(withPassword(req, password)).pipe(
          catchError((retryError: unknown) => {
            if (isPasswordRequired(retryError)) {
              return openPrompt(retryError.message);
            }
            if (isLockout(retryError)) {
              return openPrompt(`Too many attempts, try again in ${retryError.retryAfterSeconds} seconds`);
            }
            return throwError(() => retryError);
          }),
        );
      }),
    );

  return openPrompt(initialError);
}
