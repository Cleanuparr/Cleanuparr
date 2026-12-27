import { ApiClient } from './client';

export interface TokenResponse {
  accessToken: string;
  refreshToken: string;
  expiresIn: number;
}

export interface LoginResponse {
  requiresTwoFactor: boolean;
  loginToken?: string;
  tokens?: TokenResponse;
}

export class AuthApi {
  constructor(private readonly client: ApiClient) {}

  status(): Promise<Response> {
    return this.client.get('/api/auth/status');
  }

  setupAccount(username: string, password: string): Promise<Response> {
    return this.client.post('/api/auth/setup/account', { username, password });
  }

  setupGenerateTwoFactor(setupToken?: string): Promise<Response> {
    return this.postSetupStep('/api/auth/setup/2fa/generate', setupToken);
  }

  setupVerifyTwoFactor(code: string, setupToken?: string): Promise<Response> {
    return this.postSetupStep('/api/auth/setup/2fa/verify', setupToken, { code });
  }

  setupPlexPin(setupToken?: string): Promise<Response> {
    return this.postSetupStep('/api/auth/setup/plex/pin', setupToken);
  }

  setupPlexVerify(pinId: number, setupToken?: string): Promise<Response> {
    return this.postSetupStep('/api/auth/setup/plex/verify', setupToken, { pinId });
  }

  private postSetupStep(path: string, setupToken?: string, body: unknown = {}): Promise<Response> {
    const headers: Record<string, string> = { 'Content-Type': 'application/json' };
    if (setupToken) {
      headers['X-Setup-Token'] = setupToken;
    }
    return this.client.request(path, { method: 'POST', headers, body: JSON.stringify(body) });
  }

  setupComplete(): Promise<Response> {
    return this.client.post('/api/auth/setup/complete');
  }

  login(username: string, password: string): Promise<Response> {
    return this.client.post('/api/auth/login', { username, password });
  }

  loginTwoFactor(loginToken: string, code: string, isRecoveryCode = false): Promise<Response> {
    return this.client.post('/api/auth/login/2fa', { loginToken, code, isRecoveryCode });
  }

  refresh(refreshToken: string): Promise<Response> {
    return this.client.post('/api/auth/refresh', { refreshToken });
  }

  logout(refreshToken: string): Promise<Response> {
    return this.client.post('/api/auth/logout', { refreshToken });
  }

  async loginAndCaptureTokens(username: string, password: string): Promise<TokenResponse> {
    const res = await this.login(username, password);
    if (!res.ok) {
      throw new Error(`Login failed: ${res.status} ${await res.text()}`);
    }
    const data: LoginResponse = await res.json();
    if (data.requiresTwoFactor || !data.tokens) {
      throw new Error('Unexpected 2FA requirement in admin login flow');
    }
    return data.tokens;
  }
}
