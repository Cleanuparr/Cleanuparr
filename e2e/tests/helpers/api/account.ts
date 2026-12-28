import { currentPasswordHeaders } from '../current-password';
import { ApiClient } from './client';

export class AccountApi {
  constructor(private readonly client: ApiClient) {}

  get(): Promise<Response> {
    return this.client.get('/api/account');
  }

  changePassword(currentPassword: string, newPassword: string): Promise<Response> {
    return this.client.put('/api/account/password', { currentPassword, newPassword });
  }

  changeUsername(currentPassword: string, newUsername: string): Promise<Response> {
    return this.client.put('/api/account/username', { currentPassword, newUsername });
  }

  regenerate2fa(password: string, totpCode: string): Promise<Response> {
    return this.client.post('/api/account/2fa/regenerate', { password, totpCode });
  }

  enable2fa(password: string): Promise<Response> {
    return this.client.post('/api/account/2fa/enable', { password });
  }

  enable2faVerify(code: string): Promise<Response> {
    return this.client.post('/api/account/2fa/enable/verify', { code });
  }

  disable2fa(password: string, totpCode: string): Promise<Response> {
    return this.client.post('/api/account/2fa/disable', { password, totpCode });
  }

  getApiKey(): Promise<Response> {
    return this.client.request('/api/account/api-key', { headers: currentPasswordHeaders() });
  }

  regenerateApiKey(): Promise<Response> {
    return this.client.request('/api/account/api-key/regenerate', {
      method: 'POST',
      headers: currentPasswordHeaders(),
    });
  }

  getOidcConfig(): Promise<Response> {
    return this.client.get('/api/account/oidc');
  }

  updateOidcConfig(config: Record<string, unknown>): Promise<Response> {
    return this.client.request('/api/account/oidc', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json', ...currentPasswordHeaders() },
      body: JSON.stringify(config),
    });
  }

  unlinkPlex(password?: string): Promise<Response> {
    return this.client.request('/api/account/plex/link', {
      method: 'DELETE',
      headers: currentPasswordHeaders(password),
    });
  }

  unlinkOidc(password?: string): Promise<Response> {
    return this.client.request('/api/account/oidc/link', {
      method: 'DELETE',
      headers: currentPasswordHeaders(password),
    });
  }

  async patchOidcConfig(updates: Record<string, unknown>): Promise<void> {
    const current = await (await this.getOidcConfig()).json();
    const res = await this.updateOidcConfig({ ...current, ...updates });
    if (!res.ok) {
      throw new Error(`Failed to patch OIDC config: ${res.status} ${await res.text()}`);
    }
  }
}
