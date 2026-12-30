import { createHmac } from 'node:crypto';
import { HubConnectionState, type HubConnection } from '@microsoft/signalr';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { buildHubConnection } from '../helpers/api/signalr';
import { readAppConfigFile } from '../helpers/test-lifecycle';

function base64Url(value: string): string {
  return Buffer.from(value).toString('base64url');
}

function signAccessToken(signingKey: Buffer, expiresAtSeconds: number): string {
  const now = Math.floor(Date.now() / 1000);
  const header = base64Url(JSON.stringify({ alg: 'HS256', typ: 'JWT' }));
  const payload = base64Url(
    JSON.stringify({
      iss: 'Cleanuparr',
      aud: 'Cleanuparr',
      nbf: now - 60,
      exp: expiresAtSeconds,
      nameid: '00000000-0000-0000-0000-000000000000',
      unique_name: TEST_CONFIG.adminUsername,
      token_type: 'access',
    }),
  );
  const signature = createHmac('sha256', signingKey)
    .update(`${header}.${payload}`)
    .digest('base64url');
  return `${header}.${payload}.${signature}`;
}

function connectionClosed(connection: HubConnection, timeoutMs: number): Promise<void> {
  return new Promise<void>((resolve, reject) => {
    const timer = setTimeout(
      () => reject(new Error('The live connection stayed open after the token expired.')),
      timeoutMs,
    );
    connection.onclose(() => {
      clearTimeout(timer);
      resolve();
    });
  });
}

test.describe('Auth: live connections end with their access token', () => {
  test('the hub closes a live connection when its token expires', async () => {
    test.setTimeout(90_000);

    const signingKey = readAppConfigFile('jwt-key.bin');
    const expiresAt = Math.floor(Date.now() / 1000) + 10;
    const token = signAccessToken(signingKey, expiresAt);
    const connection = buildHubConnection({ accessToken: token, hubUrl: '/api/hubs/app' });

    try {
      await connection.start();
      expect(connection.state).toBe(HubConnectionState.Connected);

      const closed = connectionClosed(connection, 25_000);
      await connection.invoke('GetRecentLogs');
      await closed;
      expect(connection.state).toBe(HubConnectionState.Disconnected);

      await expect
        .poll(
          async () => {
            const response = await fetch(`${TEST_CONFIG.appUrl}/api/configuration/general`, {
              headers: { Authorization: `Bearer ${token}` },
            });
            return response.status;
          },
          { timeout: 60_000, intervals: [500, 1000] },
        )
        .toBe(401);
    } finally {
      await connection.stop().catch(() => undefined);
    }
  });
});
