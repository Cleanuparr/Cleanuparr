import { generateKeyPairSync, sign } from 'node:crypto';
import { createServer, IncomingMessage, ServerResponse } from 'node:http';
import type { AddressInfo } from 'node:net';
import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';

const PROVIDER_CLIENT_ID = 'e2e-oidc-client';

interface OidcStartResponse {
  authorizationUrl: string;
}

interface FakeProvider {
  issuerUrl: string;
  setNonce(nonce: string): void;
  waitForTokenRequest(): Promise<void>;
  releaseToken(): void;
  close(): Promise<void>;
}

let adminToken = '';
let originalOidc: Record<string, unknown> = {};
let subject = 'e2e-oidc-subject';

function base64Url(value: Buffer | string): string {
  return Buffer.from(value).toString('base64url');
}

function readBody(req: IncomingMessage): Promise<string> {
  return new Promise<string>((resolve, reject) => {
    const chunks: Buffer[] = [];
    req.on('data', (chunk) => chunks.push(Buffer.from(chunk)));
    req.on('end', () => resolve(Buffer.concat(chunks).toString('utf8')));
    req.on('error', reject);
  });
}

function sendJson(res: ServerResponse, body: unknown): void {
  const payload = JSON.stringify(body);
  res.writeHead(200, {
    'Content-Type': 'application/json',
    'Content-Length': Buffer.byteLength(payload),
  });
  res.end(payload);
}

async function startFakeProvider(): Promise<FakeProvider> {
  const { privateKey, publicKey } = generateKeyPairSync('rsa', { modulusLength: 2048 });
  const publicJwk: Record<string, unknown> = {
    ...(publicKey.export({ format: 'jwk' }) as Record<string, unknown>),
    kid: 'e2e-key',
    alg: 'RS256',
    use: 'sig',
  };

  let issuerUrl = '';
  let nonce = '';
  let resolveTokenRequested: (() => void) | null = null;
  const tokenRequested = new Promise<void>((resolve) => {
    resolveTokenRequested = resolve;
  });
  let releaseTokenRequested: (() => void) | null = null;
  const tokenReleased = new Promise<void>((resolve) => {
    releaseTokenRequested = resolve;
  });

  function buildIdToken(): string {
    const now = Math.floor(Date.now() / 1000);
    const header = base64Url(JSON.stringify({ alg: 'RS256', typ: 'JWT', kid: 'e2e-key' }));
    const payload = base64Url(
      JSON.stringify({
        iss: issuerUrl,
        sub: subject,
        aud: PROVIDER_CLIENT_ID,
        exp: now + 300,
        iat: now,
        nonce,
        preferred_username: 'e2euser',
        email: 'e2e@example.test',
      }),
    );
    const signature = sign('RSA-SHA256', Buffer.from(`${header}.${payload}`), privateKey);
    return `${header}.${payload}.${base64Url(signature)}`;
  }

  async function handle(req: IncomingMessage, res: ServerResponse): Promise<void> {
    const url = new URL(req.url ?? '/', issuerUrl);
    if (req.method === 'GET' && url.pathname === '/.well-known/openid-configuration') {
      sendJson(res, {
        issuer: issuerUrl,
        authorization_endpoint: `${issuerUrl}/authorize`,
        token_endpoint: `${issuerUrl}/token`,
        jwks_uri: `${issuerUrl}/jwks`,
        response_types_supported: ['code'],
        subject_types_supported: ['public'],
        id_token_signing_alg_values_supported: ['RS256'],
      });
      return;
    }

    if (req.method === 'GET' && url.pathname === '/jwks') {
      sendJson(res, { keys: [publicJwk] });
      return;
    }

    if (req.method === 'POST' && url.pathname === '/token') {
      await readBody(req);
      resolveTokenRequested?.();
      await tokenReleased;
      sendJson(res, {
        access_token: 'e2e-access-token',
        token_type: 'Bearer',
        expires_in: 3600,
        id_token: buildIdToken(),
      });
      return;
    }

    res.writeHead(404);
    res.end();
  }

  const server = createServer((req, res) => {
    handle(req, res).catch((error: unknown) => {
      res.writeHead(500);
      res.end(String(error));
    });
  });

  await new Promise<void>((resolve, reject) => {
    server.once('error', reject);
    server.listen(0, () => resolve());
  });

  const address = server.address() as AddressInfo;
  issuerUrl = `http://localhost:${address.port}`;

  return {
    issuerUrl,
    setNonce(value: string): void {
      nonce = value;
    },
    waitForTokenRequest(): Promise<void> {
      return tokenRequested;
    },
    releaseToken(): void {
      releaseTokenRequested?.();
    },
    close(): Promise<void> {
      return new Promise<void>((resolve) => {
        server.close(() => resolve());
        server.closeAllConnections();
      });
    },
  };
}

async function configureFakeProvider(api: CleanuparrApi, provider: FakeProvider): Promise<void> {
  await api.account.patchOidcConfig({
    enabled: true,
    issuerUrl: provider.issuerUrl,
    clientId: PROVIDER_CLIENT_ID,
    clientSecret: TEST_CONFIG.clientSecret,
    scopes: 'openid profile email',
    providerName: 'E2E Provider',
    redirectUrl: '',
    exclusiveMode: false,
  });
}

async function startLogin(api: CleanuparrApi): Promise<{ state: string; nonce: string }> {
  const response = await api.client.post('/api/auth/oidc/start');
  expect(response.status).toBe(200);
  const body = (await response.json()) as OidcStartResponse;
  const url = new URL(body.authorizationUrl);
  const state = url.searchParams.get('state');
  const nonce = url.searchParams.get('nonce');
  expect(state).toBeTruthy();
  expect(nonce).toBeTruthy();
  return { state: state!, nonce: nonce! };
}

function callbackUrl(state: string): string {
  return `${TEST_CONFIG.appUrl}/api/auth/oidc/callback?code=e2e-code&state=${encodeURIComponent(state)}`;
}

test.describe.serial('OIDC: settings change during callback', () => {
  test.beforeAll(async () => {
    const api = new CleanuparrApi();
    const tokens = await api.auth.loginAndCaptureTokens(
      TEST_CONFIG.adminUsername,
      TEST_CONFIG.adminPassword,
    );
    adminToken = tokens.accessToken;
    api.setToken(adminToken);
    const response = await api.account.getOidcConfig();
    expect(response.status).toBe(200);
    originalOidc = (await response.json()) as Record<string, unknown>;
    if (typeof originalOidc.authorizedSubject === 'string' && originalOidc.authorizedSubject) {
      subject = originalOidc.authorizedSubject;
    }
  });

  test.afterAll(async () => {
    try {
      const api = new CleanuparrApi({ token: adminToken });
      await api.account.patchOidcConfig({
        ...originalOidc,
        clientSecret: TEST_CONFIG.clientSecret,
      });
    } catch {
      // best-effort cleanup
    }
  });

  test('logs in when settings stay unchanged during the token request', async () => {
    const api = new CleanuparrApi({ token: adminToken });
    const provider = await startFakeProvider();
    try {
      await configureFakeProvider(api, provider);
      const { state, nonce } = await startLogin(api);
      provider.setNonce(nonce);

      const callbackPromise = fetch(callbackUrl(state), { redirect: 'manual' });
      await provider.waitForTokenRequest();
      provider.releaseToken();
      const response = await callbackPromise;

      expect(response.status).toBe(302);
      const location = response.headers.get('location') ?? '';
      expect(location).toContain('/auth/oidc/callback?code=');
      expect(location).not.toContain('oidc_error');
      const code = new URL(location, TEST_CONFIG.appUrl).searchParams.get('code');
      expect(code).toBeTruthy();
      const exchange = await api.client.post('/api/auth/oidc/exchange', { code });
      expect(exchange.status).toBe(200);
    } finally {
      await provider.close();
    }
  });

  test('rejects login when the issuer URL changes during the token request', async () => {
    const api = new CleanuparrApi({ token: adminToken });
    const provider = await startFakeProvider();
    try {
      await configureFakeProvider(api, provider);
      const { state, nonce } = await startLogin(api);
      provider.setNonce(nonce);

      const callbackPromise = fetch(callbackUrl(state), { redirect: 'manual' });
      try {
        await provider.waitForTokenRequest();
        await api.account.patchOidcConfig({
          issuerUrl: `${provider.issuerUrl}/changed`,
          clientSecret: TEST_CONFIG.clientSecret,
        });
      } finally {
        provider.releaseToken();
      }
      const response = await callbackPromise;

      expect(response.status).toBe(302);
      const location = response.headers.get('location') ?? '';
      expect(location).toContain('oidc_error=unauthorized');
      expect(location).not.toContain('code=');
    } finally {
      await provider.close();
    }
  });

  test('rejects login when the client ID changes during the token request', async () => {
    const api = new CleanuparrApi({ token: adminToken });
    const provider = await startFakeProvider();
    try {
      await configureFakeProvider(api, provider);
      const { state, nonce } = await startLogin(api);
      provider.setNonce(nonce);

      const callbackPromise = fetch(callbackUrl(state), { redirect: 'manual' });
      try {
        await provider.waitForTokenRequest();
        await api.account.patchOidcConfig({ clientId: 'changed-client' });
      } finally {
        provider.releaseToken();
      }
      const response = await callbackPromise;

      expect(response.status).toBe(302);
      const location = response.headers.get('location') ?? '';
      expect(location).toContain('oidc_error=unauthorized');
      expect(location).not.toContain('code=');
    } finally {
      await provider.close();
    }
  });

  test('rejects login when OIDC is disabled during the token request', async () => {
    const api = new CleanuparrApi({ token: adminToken });
    const provider = await startFakeProvider();
    try {
      await configureFakeProvider(api, provider);
      const { state, nonce } = await startLogin(api);
      provider.setNonce(nonce);

      const callbackPromise = fetch(callbackUrl(state), { redirect: 'manual' });
      try {
        await provider.waitForTokenRequest();
        await api.account.patchOidcConfig({ enabled: false });
      } finally {
        provider.releaseToken();
      }
      const response = await callbackPromise;

      expect(response.status).toBe(302);
      const location = response.headers.get('location') ?? '';
      expect(location).toContain('oidc_error=unauthorized');
      expect(location).not.toContain('code=');
    } finally {
      await provider.close();
    }
  });
});
