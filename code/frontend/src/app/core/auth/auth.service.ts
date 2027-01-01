import { Injectable, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, tap, map, of, catchError, finalize, shareReplay, timer } from 'rxjs';
import { Router } from '@angular/router';
import { ApiError } from '@core/interceptors/error.interceptor';
import { PasswordPromptService } from '@core/services/password-prompt.service';
import { ROUTES } from '@shared/routes';
export const ACCESS_TOKEN_KEY = 'access_token';
export const REFRESH_TOKEN_KEY = 'refresh_token';
export const LOGOUT_REQUESTED = 'logout-requested';

// Another tab can receive its refresh reply after this tab is refused
const OTHER_TAB_REFRESH_WAIT_MS = 1000;

export interface AuthStatus {
  setupCompleted: boolean;
  plexLinked: boolean;
  authBypassActive?: boolean;
  oidcEnabled?: boolean;
  oidcProviderName?: string;
  oidcExclusiveMode?: boolean;
}

export interface LoginResponse {
  requiresTwoFactor: boolean;
  loginToken?: string;
  tokens?: TokenResponse;
}

export interface TokenResponse {
  accessToken: string;
  refreshToken: string;
  expiresIn: number;
}

export type RefreshedLogin = Pick<TokenResponse, 'accessToken'>;

export interface TotpSetupResponse {
  secret: string;
  qrCodeUri: string;
  recoveryCodes: string[];
}

export interface PlexPinResponse {
  pinId: number;
  authUrl: string;
}

export interface PlexLoginPinResponse extends PlexPinResponse {
  pinToken: string;
}

export interface SetupAccountResponse {
  userId: string;
  setupToken: string;
}

export interface PlexVerifyResponse {
  completed: boolean;
  tokens?: TokenResponse;
}

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly passwordPrompt = inject(PasswordPromptService);

  private readonly _isAuthenticated = signal(false);
  private readonly _isSetupComplete = signal(false);
  private readonly _plexLinked = signal(false);
  private readonly _isLoading = signal(true);
  private readonly _connectionError = signal(false);
  private readonly _oidcEnabled = signal(false);
  private readonly _oidcProviderName = signal('');
  private readonly _oidcExclusiveMode = signal(false);

  readonly isAuthenticated = this._isAuthenticated.asReadonly();
  readonly isSetupComplete = this._isSetupComplete.asReadonly();
  readonly plexLinked = this._plexLinked.asReadonly();
  readonly isLoading = this._isLoading.asReadonly();
  readonly connectionError = this._connectionError.asReadonly();
  readonly oidcEnabled = this._oidcEnabled.asReadonly();
  readonly oidcProviderName = this._oidcProviderName.asReadonly();
  readonly oidcExclusiveMode = this._oidcExclusiveMode.asReadonly();

  private setupToken = '';
  private sessionGeneration = 0;
  private redirectingToLogin = false;
  private refreshTimer: ReturnType<typeof setTimeout> | null = null;
  private refreshInFlight$: Observable<RefreshedLogin | null> | null = null;
  private visibilityHandler: (() => void) | null = null;
  private readonly storageHandler = (event: StorageEvent): void => {
    // The refresh token is present again when another tab has already signed in anew
    if (event.key === REFRESH_TOKEN_KEY && !this.hasRefreshToken()) {
      this.clearAuth();
      this.navigateToLogin();
    }
  };

  checkStatus(): Observable<AuthStatus> {
    return this.http.get<AuthStatus>('/api/auth/status').pipe(
      tap((status) => {
        this._connectionError.set(false);
        this._isSetupComplete.set(status.setupCompleted);
        this._plexLinked.set(status.plexLinked);
        this._oidcEnabled.set(status.oidcEnabled ?? false);
        this._oidcProviderName.set(status.oidcProviderName ?? '');
        this._oidcExclusiveMode.set(status.oidcExclusiveMode ?? false);

        // Trusted network bypass — no tokens needed
        if (status.authBypassActive && status.setupCompleted) {
          this._isAuthenticated.set(true);
          this._isLoading.set(false);
          return;
        }

        const token = localStorage.getItem(ACCESS_TOKEN_KEY);
        if (token && status.setupCompleted) {
          if (this.isTokenExpired(60)) {
            // Access token expired — try to refresh before marking as authenticated
            this.refreshToken().subscribe((result) => {
              if (result) {
                this._isAuthenticated.set(true);
                this.setupSessionListeners();
              } else if (!this._isAuthenticated()) {
                this.navigateToLogin();
              }
              this._isLoading.set(false);
            });
            return;
          }

          this._isAuthenticated.set(true);
          this.scheduleRefresh();
          this.setupSessionListeners();
        }

        this._isLoading.set(false);
      }),
      catchError(() => {
        this._connectionError.set(true);
        this._isLoading.set(false);
        return of({ setupCompleted: false, plexLinked: false });
      }),
    );
  }

  // Setup flow
  createAccount(username: string, password: string): Observable<SetupAccountResponse> {
    return this.http.post<SetupAccountResponse>('/api/auth/setup/account', { username, password }).pipe(
      tap((response) => {
        this.setupToken = response.setupToken;
      }),
    );
  }

  generateTotpSetup(): Observable<TotpSetupResponse> {
    return this.http.post<TotpSetupResponse>('/api/auth/setup/2fa/generate', {}, this.setupTokenOptions());
  }

  verifyTotpSetup(code: string): Observable<{ message: string }> {
    return this.http.post<{ message: string }>('/api/auth/setup/2fa/verify', { code }, this.setupTokenOptions());
  }

  completeSetup(): Observable<{ message: string }> {
    return this.http.post<{ message: string }>('/api/auth/setup/complete', {}).pipe(
      tap(() => {
        this.setupToken = '';
        this._isSetupComplete.set(true);
      }),
    );
  }

  private setupTokenOptions(): { headers: Record<string, string> } {
    return { headers: { 'X-Setup-Token': this.setupToken } };
  }

  retryConnection(): Observable<AuthStatus> {
    this._connectionError.set(false);
    this._isLoading.set(true);
    return this.checkStatus();
  }

  // Login flow
  login(username: string, password: string): Observable<LoginResponse> {
    return this.http.post<LoginResponse>('/api/auth/login', { username, password }).pipe(
      tap((response) => {
        if (!response.requiresTwoFactor && response.tokens) {
          this.handleTokens(response.tokens);
        }
      }),
    );
  }

  verify2fa(loginToken: string, code: string, isRecoveryCode = false): Observable<TokenResponse> {
    return this.http
      .post<TokenResponse>('/api/auth/login/2fa', { loginToken, code, isRecoveryCode })
      .pipe(tap((tokens) => this.handleTokens(tokens)));
  }

  // Setup Plex linking
  requestSetupPlexPin(): Observable<PlexPinResponse> {
    return this.http.post<PlexPinResponse>('/api/auth/setup/plex/pin', {}, this.setupTokenOptions());
  }

  verifySetupPlexPin(pinId: number): Observable<PlexVerifyResponse> {
    return this.http.post<PlexVerifyResponse>('/api/auth/setup/plex/verify', { pinId }, this.setupTokenOptions());
  }

  // Plex login
  requestPlexPin(): Observable<PlexLoginPinResponse> {
    return this.http.post<PlexLoginPinResponse>('/api/auth/login/plex/pin', {});
  }

  verifyPlexPin(pinId: number, pinToken: string): Observable<PlexVerifyResponse> {
    return this.http.post<PlexVerifyResponse>('/api/auth/login/plex/verify', { pinId, pinToken }).pipe(
      tap((result) => {
        if (result.completed && result.tokens) {
          this.handleTokens(result.tokens);
        }
      }),
    );
  }

  // OIDC login
  startOidcLogin(): Observable<{ authorizationUrl: string }> {
    return this.http.post<{ authorizationUrl: string }>('/api/auth/oidc/start', {});
  }

  exchangeOidcCode(code: string): Observable<TokenResponse> {
    return this.http
      .post<TokenResponse>('/api/auth/oidc/exchange', { code })
      .pipe(tap((tokens) => this.handleTokens(tokens)));
  }

  startOidcLink(): Observable<{ authorizationUrl: string }> {
    return this.http.post<{ authorizationUrl: string }>('/api/account/oidc/link', {});
  }

  // Token management
  refreshToken(): Observable<RefreshedLogin | null> {
    // Deduplicate: if a refresh is already in-flight, share the same observable
    if (this.refreshInFlight$) {
      return this.refreshInFlight$;
    }

    const storedRefreshToken = localStorage.getItem(REFRESH_TOKEN_KEY);
    if (!storedRefreshToken) {
      return of(null);
    }

    const sessionGeneration = this.sessionGeneration;
    let request$: Observable<RefreshedLogin | null> | null = null;
    request$ = this.http
      .post<TokenResponse>('/api/auth/refresh', { refreshToken: storedRefreshToken })
      .pipe(
        map((tokens) => {
          if (this.sessionGeneration !== sessionGeneration) {
            this.revokeRefreshToken(tokens.refreshToken);
            return null;
          }
          if (localStorage.getItem(REFRESH_TOKEN_KEY) !== storedRefreshToken) {
            this.revokeRefreshToken(tokens.refreshToken);
            return this.useLoginOfOtherTab(storedRefreshToken);
          }
          this.handleTokens(tokens);
          return tokens;
        }),
        catchError((err) => {
          if ((err as ApiError).statusCode !== 401) {
            return of(null);
          }
          return timer(OTHER_TAB_REFRESH_WAIT_MS).pipe(
            map(() => {
              if (this.sessionGeneration !== sessionGeneration) {
                return null;
              }
              const login = this.useLoginOfOtherTab(storedRefreshToken);
              if (!login) {
                this.clearAuth();
                this.navigateToLogin();
              }
              return login;
            }),
          );
        }),
        finalize(() => {
          if (this.refreshInFlight$ === request$) {
            this.refreshInFlight$ = null;
          }
        }),
        shareReplay(1),
      );

    this.refreshInFlight$ = request$;
    return request$;
  }

  private useLoginOfOtherTab(ownRefreshToken: string): RefreshedLogin | null {
    const accessToken = this.getAccessToken();
    if (!accessToken || !this.hasRefreshToken() || localStorage.getItem(REFRESH_TOKEN_KEY) === ownRefreshToken) {
      return null;
    }
    this.startSession();
    return { accessToken };
  }

  logout(): void {
    this.endSession();
    this.navigateToLogin();
  }

  /** Opens the login page, which ends the session unless the user stays to keep unsaved changes. */
  requestLogout(): void {
    void this.router.navigate([ROUTES.login], { info: LOGOUT_REQUESTED });
  }

  endSession(): void {
    const refreshToken = localStorage.getItem(REFRESH_TOKEN_KEY);
    if (refreshToken) {
      this.revokeRefreshToken(refreshToken);
    }
    this.clearAuth();
  }

  private revokeRefreshToken(refreshToken: string): void {
    // Best-effort revocation; the local session clears regardless.
    this.http
      .post('/api/auth/logout', { refreshToken })
      .pipe(catchError(() => of(null)))
      .subscribe();
  }

  getAccessToken(): string | null {
    return localStorage.getItem(ACCESS_TOKEN_KEY);
  }

  /** True while a refresh token is stored. Cleared only on a definitive refresh rejection. */
  hasRefreshToken(): boolean {
    return localStorage.getItem(REFRESH_TOKEN_KEY) !== null;
  }

  /** Returns true if the access token is expired or will expire within the buffer period. */
  isTokenExpired(bufferSeconds = 30): boolean {
    const token = localStorage.getItem(ACCESS_TOKEN_KEY);
    if (!token) return true;

    const exp = this.getTokenExpiry(token);
    if (exp === null) return true;

    return Date.now() / 1000 >= exp - bufferSeconds;
  }

  private navigateToLogin(): void {
    if (this.redirectingToLogin) {
      return;
    }
    this.redirectingToLogin = true;
    void this.router.navigate([ROUTES.login]).finally(() => {
      this.redirectingToLogin = false;
    });
  }

  private handleTokens(tokens: TokenResponse): void {
    this.sessionGeneration++;
    localStorage.setItem(ACCESS_TOKEN_KEY, tokens.accessToken);
    localStorage.setItem(REFRESH_TOKEN_KEY, tokens.refreshToken);
    this.startSession();
  }

  private startSession(): void {
    this._isAuthenticated.set(true);
    this.scheduleRefresh();
    this.setupSessionListeners();
  }

  private scheduleRefresh(): void {
    if (this.refreshTimer) {
      clearTimeout(this.refreshTimer);
    }

    // Always derive from the JWT's actual exp claim — never trust ExpiresIn from response
    const token = localStorage.getItem(ACCESS_TOKEN_KEY);
    if (!token) return;

    const exp = this.getTokenExpiry(token);
    if (exp === null) return;

    const remainingSec = exp - Date.now() / 1000;
    if (remainingSec <= 30) {
      this.refreshToken().subscribe();
      return;
    }

    // Refresh at 80% of remaining lifetime
    const refreshMs = remainingSec * 800;
    this.refreshTimer = setTimeout(() => {
      this.refreshToken().subscribe();
    }, refreshMs);
  }

  private clearAuth(): void {
    this.sessionGeneration++;
    this.passwordPrompt.cancel();
    localStorage.removeItem(ACCESS_TOKEN_KEY);
    localStorage.removeItem(REFRESH_TOKEN_KEY);
    this._isAuthenticated.set(false);
    this.refreshInFlight$ = null;

    if (this.refreshTimer) {
      clearTimeout(this.refreshTimer);
      this.refreshTimer = null;
    }

    this.teardownSessionListeners();
  }

  /** Extracts the exp claim (seconds since epoch) from a JWT. */
  private getTokenExpiry(token: string): number | null {
    try {
      const payload = token.split('.')[1];
      if (!payload) return null;
      const decoded = atob(payload.replace(/-/g, '+').replace(/_/g, '/'));
      const parsed = JSON.parse(decoded);
      return typeof parsed.exp === 'number' ? parsed.exp : null;
    } catch {
      return null;
    }
  }

  private setupSessionListeners(): void {
    if (this.visibilityHandler) return;

    this.visibilityHandler = () => {
      if (document.visibilityState !== 'visible' || !this._isAuthenticated()) {
        return;
      }

      if (this.isTokenExpired(60)) {
        // Token expired during sleep — refresh immediately
        this.refreshToken().subscribe((result) => {
          if (!result && !this._isAuthenticated()) {
            this.navigateToLogin();
          }
        });
      } else {
        // Token still valid — reschedule timer (old setTimeout was frozen during sleep)
        this.scheduleRefresh();
      }
    };

    document.addEventListener('visibilitychange', this.visibilityHandler);
    window.addEventListener('storage', this.storageHandler);
  }

  private teardownSessionListeners(): void {
    if (this.visibilityHandler) {
      document.removeEventListener('visibilitychange', this.visibilityHandler);
      this.visibilityHandler = null;
    }
    window.removeEventListener('storage', this.storageHandler);
  }
}
