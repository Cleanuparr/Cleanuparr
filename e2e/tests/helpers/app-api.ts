import { TEST_CONFIG } from './test-config';

const API = TEST_CONFIG.appUrl;

interface TokenResponse {
  accessToken: string;
  refreshToken: string;
  expiresIn: number;
}

interface LoginResponse {
  requiresTwoFactor: boolean;
  loginToken?: string;
  tokens?: TokenResponse;
}

export async function waitForApp(timeoutMs = 90_000): Promise<void> {
  const start = Date.now();

  while (Date.now() - start < timeoutMs) {
    try {
      const res = await fetch(`${API}/health`);
      if (res.ok) return;
    } catch {
      // Not ready yet
    }
    await new Promise((r) => setTimeout(r, 2000));
  }
  throw new Error(`App did not become ready within ${timeoutMs}ms`);
}

export async function loginAndGetToken(): Promise<string> {
  const res = await fetch(`${API}/api/auth/login`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({
      username: TEST_CONFIG.adminUsername,
      password: TEST_CONFIG.adminPassword,
    }),
  });
  if (!res.ok) throw new Error(`Login failed: ${res.status}`);

  const data: LoginResponse = await res.json();
  if (data.requiresTwoFactor || !data.tokens) {
    throw new Error('Unexpected 2FA requirement in E2E test');
  }
  return data.tokens.accessToken;
}

export async function updateOidcConfig(
  accessToken: string,
  updates: Partial<{
    enabled: boolean;
    providerName: string;
    issuerUrl: string;
    clientId: string;
    clientSecret: string;
    scopes: string;
    exclusiveMode: boolean;
  }>,
): Promise<void> {
  const getRes = await fetch(`${API}/api/account/oidc`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
  if (!getRes.ok) throw new Error(`Failed to get OIDC config: ${getRes.status}`);

  const currentConfig = await getRes.json();

  const putRes = await fetch(`${API}/api/account/oidc`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify({ ...currentConfig, ...updates }),
  });
  if (!putRes.ok) {
    const body = await putRes.text();
    throw new Error(`Failed to update OIDC config: ${putRes.status} ${body}`);
  }
}

// --- Seeker API helpers ---

export async function getSearchStatsSummary(accessToken: string): Promise<Response> {
  return fetch(`${API}/api/seeker/search-stats/summary`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
}

export async function getSearchEvents(accessToken: string): Promise<Response> {
  return fetch(`${API}/api/seeker/search-stats/events`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
}

// --- Arr Instance helpers ---

export async function createArrInstance(
  accessToken: string,
  type: 'sonarr' | 'radarr',
  instance: { name: string; url: string; apiKey: string; version: number },
): Promise<Response> {
  return fetch(`${API}/api/configuration/${type}/instances`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(instance),
  });
}

export async function deleteArrInstance(
  accessToken: string,
  type: 'sonarr' | 'radarr',
  instanceId: string,
): Promise<Response> {
  return fetch(`${API}/api/configuration/${type}/instances/${instanceId}`, {
    method: 'DELETE',
    headers: { Authorization: `Bearer ${accessToken}` },
  });
}

// --- Download Cleaner API helpers ---

export async function getDownloadCleanerConfig(accessToken: string): Promise<Response> {
  return fetch(`${API}/api/configuration/download_cleaner`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
}

export async function updateDownloadCleanerConfig(
  accessToken: string,
  config: Record<string, unknown>,
): Promise<Response> {
  return fetch(`${API}/api/configuration/download_cleaner`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(config),
  });
}

export async function createSeedingRule(
  accessToken: string,
  downloadClientId: string,
  rule: Record<string, unknown>,
): Promise<Response> {
  return fetch(`${API}/api/seeding-rules/${downloadClientId}`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(rule),
  });
}

export async function updateSeedingRule(
  accessToken: string,
  ruleId: string,
  rule: Record<string, unknown>,
): Promise<Response> {
  return fetch(`${API}/api/seeding-rules/${ruleId}`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(rule),
  });
}

export async function deleteSeedingRule(accessToken: string, ruleId: string): Promise<Response> {
  return fetch(`${API}/api/seeding-rules/${ruleId}`, {
    method: 'DELETE',
    headers: { Authorization: `Bearer ${accessToken}` },
  });
}

export async function createNotificationProvider(
  accessToken: string,
  type: string,
  provider: Record<string, unknown>,
): Promise<Response> {
  return fetch(`${API}/api/configuration/notification_providers/${type}`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(provider),
  });
}

export async function deleteNotificationProvider(accessToken: string, providerId: string): Promise<Response> {
  return fetch(`${API}/api/configuration/notification_providers/${providerId}`, {
    method: 'DELETE',
    headers: { Authorization: `Bearer ${accessToken}` },
  });
}

export async function getUnlinkedConfig(accessToken: string, downloadClientId: string): Promise<Response> {
  return fetch(`${API}/api/unlinked-config/${downloadClientId}`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
}

export async function updateUnlinkedConfig(
  accessToken: string,
  downloadClientId: string,
  config: Record<string, unknown>,
): Promise<Response> {
  return fetch(`${API}/api/unlinked-config/${downloadClientId}`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(config),
  });
}

export async function getDeadTorrentConfig(accessToken: string, downloadClientId: string): Promise<Response> {
  return fetch(`${API}/api/dead-torrent-config/${downloadClientId}`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
}

export async function updateDeadTorrentConfig(
  accessToken: string,
  downloadClientId: string,
  config: Record<string, unknown>,
): Promise<Response> {
  return fetch(`${API}/api/dead-torrent-config/${downloadClientId}`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(config),
  });
}

export async function reorderSeedingRules(
  accessToken: string,
  downloadClientId: string,
  orderedIds: string[],
): Promise<Response> {
  return fetch(`${API}/api/seeding-rules/${downloadClientId}/reorder`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify({ orderedIds }),
  });
}

// --- Download Client helpers ---

export async function createDownloadClient(
  accessToken: string,
  client: Record<string, unknown>,
): Promise<Response> {
  return fetch(`${API}/api/configuration/download_client`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(client),
  });
}

export async function testDownloadClient(
  accessToken: string,
  client: Record<string, unknown>,
): Promise<Response> {
  return fetch(`${API}/api/configuration/download_client/test`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(client),
  });
}

export async function deleteDownloadClient(accessToken: string, clientId: string): Promise<Response> {
  return fetch(`${API}/api/configuration/download_client/${clientId}`, {
    method: 'DELETE',
    headers: { Authorization: `Bearer ${accessToken}` },
  });
}

export async function listDownloadClients(accessToken: string): Promise<Array<{ id: string; name: string; typeName: string }>> {
  const res = await fetch(`${API}/api/configuration/download_client`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
  if (!res.ok) {
    throw new Error(`Failed to list download clients: ${res.status}`);
  }
  const body = await res.json();
  return body.clients ?? [];
}

// --- Orphaned files cleanup helpers ---

export interface OrphanedFilesConfigRequest {
  enabled: boolean;
  scanDirectories: string[];
  orphanedDirectory: string;
  excludePatterns?: string[];
  minFileAgeHours?: number;
  purgeAfterHours?: number | null;
}

export async function updateOrphanedFilesConfig(
  accessToken: string,
  downloadClientId: string,
  config: OrphanedFilesConfigRequest,
): Promise<Response> {
  return fetch(`${API}/api/orphaned-files-config/${downloadClientId}`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(config),
  });
}

// --- Malware Blocker helpers ---

export async function getMalwareBlockerConfig(accessToken: string): Promise<Response> {
  return fetch(`${API}/api/configuration/malware_blocker`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
}

export async function updateMalwareBlockerConfig(
  accessToken: string,
  config: Record<string, unknown>,
): Promise<Response> {
  return fetch(`${API}/api/configuration/malware_blocker`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(config),
  });
}

// --- Job triggering ---

export async function triggerJob(
  accessToken: string,
  jobType: 'QueueCleaner' | 'MalwareBlocker' | 'DownloadCleaner' | 'BlacklistSynchronizer' | 'CustomFormatScoreSyncer',
): Promise<Response> {
  return fetch(`${API}/api/jobs/${jobType}/trigger`, {
    method: 'POST',
    headers: { Authorization: `Bearer ${accessToken}` },
  });
}

async function countFinishedRuns(accessToken: string, jobType: string): Promise<number> {
  const res = await fetch(`${API}/api/v2/stats?hours=24`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
  if (!res.ok) {
    throw new Error(`Could not read the job stats: ${res.status}`);
  }

  const stats = (await res.json()) as {
    jobs: { byType: Record<string, { completed: number; failed: number } | undefined> };
  };
  const runs = stats.jobs.byType[jobType];
  return (runs?.completed ?? 0) + (runs?.failed ?? 0);
}

/**
 * Triggers a job and waits until that run finished.
 * An item the job must leave alone is only proven safe once the run is over.
 */
export async function runJob(
  accessToken: string,
  jobType: Parameters<typeof triggerJob>[1],
  timeoutMs = 60_000,
): Promise<void> {
  const before = await countFinishedRuns(accessToken, jobType);
  const trigger = await triggerJob(accessToken, jobType);
  if (!trigger.ok) {
    throw new Error(`Could not trigger ${jobType}: ${trigger.status}`);
  }

  const deadline = Date.now() + timeoutMs;
  while ((await countFinishedRuns(accessToken, jobType)) === before) {
    if (Date.now() > deadline) {
      throw new Error(`${jobType} did not finish within ${timeoutMs} ms`);
    }
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
}

// --- General config / auth-bypass helpers ---

export async function getGeneralConfig(accessToken: string): Promise<Record<string, unknown>> {
  const res = await fetch(`${API}/api/configuration/general`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
  if (!res.ok) {
    throw new Error(`Failed to GET general config: ${res.status}`);
  }
  return res.json();
}

export async function updateGeneralConfig(
  accessToken: string,
  config: Record<string, unknown>,
): Promise<void> {
  const res = await fetch(`${API}/api/configuration/general`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify(config),
  });
  if (!res.ok) {
    const body = await res.text();
    throw new Error(`Failed to PUT general config: ${res.status} ${body}`);
  }
}

interface AuthBypassOptions {
  disableAuthForLocalAddresses: boolean;
  trustForwardedHeaders: boolean;
  trustedNetworks: string[];
}

export async function setAuthBypass(
  accessToken: string,
  opts: AuthBypassOptions,
): Promise<void> {
  const current = await getGeneralConfig(accessToken);
  await updateGeneralConfig(accessToken, {
    ...current,
    auth: {
      disableAuthForLocalAddresses: opts.disableAuthForLocalAddresses,
      trustForwardedHeaders: opts.trustForwardedHeaders,
      trustedNetworks: opts.trustedNetworks,
    },
  });
}

export async function configureOidc(accessToken: string): Promise<void> {
  const putRes = await fetch(`${API}/api/account/oidc`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${accessToken}`,
    },
    body: JSON.stringify({
      enabled: true,
      issuerUrl: `${TEST_CONFIG.keycloakUrl}/realms/${TEST_CONFIG.realm}`,
      clientId: TEST_CONFIG.clientId,
      clientSecret: TEST_CONFIG.clientSecret,
      scopes: 'openid profile email',
      providerName: TEST_CONFIG.oidcProviderName,
    }),
  });
  if (!putRes.ok) {
    const body = await putRes.text();
    throw new Error(`Failed to configure OIDC: ${putRes.status} ${body}`);
  }
}

export interface OidcConfigSnapshot {
  enabled: boolean;
  issuerUrl: string;
  clientId: string;
  clientSecret: string;
  scopes: string;
  providerName: string;
  redirectUrl: string;
  exclusiveMode: boolean;
}

export async function getOidcConfig(accessToken: string): Promise<OidcConfigSnapshot> {
  const res = await fetch(`${API}/api/account/oidc`, {
    headers: { Authorization: `Bearer ${accessToken}` },
  });
  if (!res.ok) {
    throw new Error(`Failed to GET OIDC config: ${res.status}`);
  }
  return res.json();
}

