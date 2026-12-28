import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';
import { currentPasswordHeaders } from '@core/auth/current-password';
import { OidcConfig } from '@shared/models/oidc-config.model';

export interface AccountInfo {
  username: string;
  plexLinked: boolean;
  plexUsername: string | null;
  twoFactorEnabled: boolean;
  apiKeyPreview: string;
  apiKeyFromEnvironment: boolean;
}

export interface ChangePasswordRequest {
  currentPassword: string;
  newPassword: string;
}

export interface ChangeUsernameRequest {
  currentPassword: string;
  newUsername: string;
}

export interface Regenerate2faRequest {
  password: string;
  totpCode: string;
}

export interface TotpSetupResponse {
  secret: string;
  qrCodeUri: string;
  recoveryCodes: string[];
}

export interface PlexPinResponse {
  pinId: number;
  authUrl: string;
}

export interface PlexPinStatus {
  completed: boolean;
  plexUsername?: string;
}

@Injectable({ providedIn: 'root' })
export class AccountApi {
  private http = inject(HttpClient);

  getInfo(): Observable<AccountInfo> {
    return this.http.get<AccountInfo>('/api/account');
  }

  changePassword(request: ChangePasswordRequest): Observable<void> {
    return this.http.put<void>('/api/account/password', request);
  }

  changeUsername(request: ChangeUsernameRequest): Observable<void> {
    return this.http.put<void>('/api/account/username', request);
  }

  regenerate2fa(request: Regenerate2faRequest): Observable<TotpSetupResponse> {
    return this.http.post<TotpSetupResponse>('/api/account/2fa/regenerate', request);
  }

  enable2fa(password: string): Observable<TotpSetupResponse> {
    return this.http.post<TotpSetupResponse>('/api/account/2fa/enable', { password });
  }

  verifyEnable2fa(code: string): Observable<void> {
    return this.http.post<void>('/api/account/2fa/enable/verify', { code });
  }

  disable2fa(password: string, totpCode: string): Observable<void> {
    return this.http.post<void>('/api/account/2fa/disable', { password, totpCode });
  }

  getApiKey(): Observable<{ apiKey: string }> {
    return this.http.get<{ apiKey: string }>('/api/account/api-key');
  }

  regenerateApiKey(): Observable<{ apiKey: string }> {
    return this.http.post<{ apiKey: string }>('/api/account/api-key/regenerate', {});
  }

  linkPlex(password: string): Observable<PlexPinResponse> {
    return this.http.post<PlexPinResponse>(
      '/api/account/plex/link',
      {},
      { headers: currentPasswordHeaders(password) },
    );
  }

  verifyPlexLink(pinId: number, password: string): Observable<PlexPinStatus> {
    return this.http.post<PlexPinStatus>(
      '/api/account/plex/link/verify',
      { pinId },
      { headers: currentPasswordHeaders(password) },
    );
  }

  unlinkPlex(): Observable<void> {
    return this.http.delete<void>('/api/account/plex/link');
  }

  getOidcConfig(): Observable<OidcConfig> {
    return this.http.get<OidcConfig>('/api/account/oidc');
  }

  updateOidcConfig(config: Partial<OidcConfig>): Observable<void> {
    return this.http.put<void>('/api/account/oidc', config);
  }

  unlinkOidc(): Observable<void> {
    return this.http.delete<void>('/api/account/oidc/link');
  }
}
