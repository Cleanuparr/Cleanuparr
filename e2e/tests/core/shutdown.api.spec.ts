import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { createServer } from 'node:net';
import { test, expect, TEST_CONFIG, CleanuparrApi, farFutureCron } from '../fixtures/base';
import { ensureAdminAccount, waitForApp } from '../helpers/api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { qbitLoginOkStub } from '../helpers/mocks/download-client-stubs';
import { appImage } from '../helpers/test-lifecycle';

const STOP_TIMEOUT_SECONDS = 10;
const SHUTDOWN_MESSAGE = 'Stopped because Cleanuparr is shutting down';

function docker(args: string[]): string {
  return execFileSync('docker', args, {
    encoding: 'utf8',
    env: process.env,
    stdio: ['ignore', 'pipe', 'pipe'],
  }).trim();
}

async function freePort(): Promise<number> {
  return new Promise((resolve, reject) => {
    const server = createServer();
    server.on('error', reject);
    server.listen(0, '127.0.0.1', () => {
      const address = server.address();
      const port = typeof address === 'object' && address ? address.port : 0;
      server.close(() => resolve(port));
    });
  });
}

function startContainer(name: string, volume: string, port: number): void {
  docker([
    'run',
    '-d',
    '--name',
    name,
    '--network',
    'host',
    '-v',
    `${volume}:/config`,
    '-e',
    `PORT=${port}`,
    '-e',
    `HTTP_PORTS=${port}`,
    '-e',
    'PUID=0',
    '-e',
    'PGID=0',
    appImage(),
  ]);
}

function stopContainer(name: string): { elapsedMs: number; exitCode: number } {
  const startedAt = Date.now();
  execFileSync('docker', ['stop', '--time', String(STOP_TIMEOUT_SECONDS), name], {
    env: process.env,
    stdio: 'ignore',
  });
  const elapsedMs = Date.now() - startedAt;
  const exitCode = Number(docker(['inspect', '--format', '{{.State.ExitCode}}', name]));
  return { elapsedMs, exitCode };
}

async function waitForHealthyBaseUrl(baseUrl: string, path = '/health/ready', timeoutMs = 60_000): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    try {
      const res = await fetch(`${baseUrl}${path}`);
      if (res.ok && (await res.text()).trim() === 'healthy') {
        return;
      }
    } catch {
      // Not reachable yet.
    }
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
  throw new Error(`${baseUrl}${path} did not become healthy within ${timeoutMs}ms`);
}

async function createAdmin(baseUrl: string): Promise<CleanuparrApi> {
  const api = new CleanuparrApi({ baseUrl });
  await waitForApp(api.client);
  await ensureAdminAccount(api);
  await loginAdmin(api);
  return api;
}

async function loginAdmin(api: CleanuparrApi): Promise<void> {
  const tokens = await api.auth.loginAndCaptureTokens(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
  api.setToken(tokens.accessToken);
}

async function waitForWireMockRequests(
  find: () => Promise<Array<unknown>>,
  minimum: number,
  timeoutMs = 30_000,
): Promise<void> {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    if ((await find()).length >= minimum) {
      return;
    }
    await new Promise((resolve) => setTimeout(resolve, 250));
  }
  throw new Error(`WireMock did not receive ${minimum} request(s) within ${timeoutMs}ms`);
}

function removeThrowaway(name: string, volume: string): void {
  try {
    execFileSync('docker', ['rm', '-f', name], { stdio: 'ignore', env: process.env });
  } catch {
  }
  try {
    execFileSync('docker', ['volume', 'rm', '-f', volume], { stdio: 'ignore', env: process.env });
  } catch {
  }
}

test.describe('Core: shutdown', () => {
  test('stops within the docker timeout while a client health check is waiting', async ({ mocks }) => {
    test.setTimeout(120_000);

    const suffix = randomUUID().slice(0, 8);
    const name = `cleanuparr-shutdown-health-${suffix}`;
    const volume = `cleanuparr-shutdown-health-${suffix}`;
    const port = await freePort();
    const baseUrl = `http://127.0.0.1:${port}`;
    docker(['volume', 'create', volume]);

    try {
      startContainer(name, volume, port);
      const api = await createAdmin(baseUrl);

      await mocks.downloadClient.stub({
        request: { method: 'POST', urlPath: '/api/v2/auth/login' },
        response: {
          status: 200,
          body: 'Ok.',
          headers: { 'Content-Type': 'text/plain', 'Set-Cookie': 'SID=slow; Path=/' },
          fixedDelayMilliseconds: 20_000,
        },
      });

      const created = await api.downloadClient.create(
        buildDownloadClientPayload('qbittorrent', {
          name: `slow-health-${suffix}`,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          username: 'admin',
          password: 'admin',
        }),
      );
      expect(created.status).toBeLessThan(300);

      stopContainer(name);
      const findLogins = () => mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/auth/login' });
      const loginsAfterStop = (await findLogins()).length;
      docker(['start', name]);

      await waitForWireMockRequests(findLogins, loginsAfterStop + 1);

      const { elapsedMs, exitCode } = stopContainer(name);
      expect(elapsedMs, `docker stop took ${elapsedMs}ms`).toBeLessThan(10_000);
      expect(exitCode).not.toBe(137);

      docker(['start', name]);
      await waitForHealthyBaseUrl(baseUrl, '/health/ready');
      const liveness = await fetch(`${baseUrl}/health`);
      expect((await liveness.text()).trim()).toBe('healthy');
    } finally {
      removeThrowaway(name, volume);
    }
  });

  test('stops within the docker timeout while a job is waiting on a slow arr', async ({ mocks }) => {
    test.setTimeout(120_000);

    const suffix = randomUUID().slice(0, 8);
    const name = `cleanuparr-shutdown-job-${suffix}`;
    const volume = `cleanuparr-shutdown-job-${suffix}`;
    const port = await freePort();
    const baseUrl = `http://127.0.0.1:${port}`;
    docker(['volume', 'create', volume]);

    try {
      startContainer(name, volume, port);
      const api = await createAdmin(baseUrl);

      await mocks.arr.stubMany([
        {
          request: { method: 'GET', urlPath: '/api/v3/qualityprofile' },
          response: {
            status: 200,
            jsonBody: [{ id: 7, name: 'Slow profile', upgradeAllowed: true, cutoffFormatScore: 100 }],
          },
        },
        {
          request: { method: 'GET', urlPath: '/api/v3/movie' },
          response: { status: 200, jsonBody: [], fixedDelayMilliseconds: 30_000 },
        },
      ]);

      const instance = await api.arr.createInstance('radarr', {
        name: `slow-job-radarr-${suffix}`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: `slow-job-key-${suffix}`,
        version: 5,
        enabled: true,
      });
      expect(instance.status).toBeLessThan(300);
      const instanceId = (await instance.json()).id as string;

      const seekerConfig = await (await api.seeker.getConfig()).json();
      const updated = await api.seeker.updateConfig({
        ...seekerConfig,
        searchEnabled: true,
        proactiveSearchEnabled: false,
        instances: seekerConfig.instances.map((entry: { arrInstanceId: string }) =>
          entry.arrInstanceId === instanceId
            ? { ...entry, enabled: true, useCustomFormatScore: true, recentGrabWindowHours: 0 }
            : entry,
        ),
      });
      expect(updated.ok, `seeker config update: ${updated.status} ${await updated.text()}`).toBe(true);

      const findMovies = () => mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/movie' });
      const baseline = (await findMovies()).length;

      const trigger = await api.jobs.trigger('CustomFormatScoreSyncer');
      expect(trigger.status).toBe(200);

      await waitForWireMockRequests(findMovies, baseline + 1);

      const { elapsedMs, exitCode } = stopContainer(name);
      expect(elapsedMs, `docker stop took ${elapsedMs}ms`).toBeLessThan(10_000);
      expect(exitCode).not.toBe(137);

      docker(['start', name]);
      await waitForHealthyBaseUrl(baseUrl, '/health/ready');

      const restartedApi = new CleanuparrApi({ baseUrl });
      await waitForApp(restartedApi.client);
      await loginAdmin(restartedApi);

      const jobRes = await restartedApi.jobs.get('CustomFormatScoreSyncer');
      expect(jobRes.status).toBe(200);
      const job = (await jobRes.json()) as { lastRunStatus?: string | null; lastRunError?: string | null };
      expect(job.lastRunStatus).toBe('Failed');
      expect(job.lastRunError).toBe(SHUTDOWN_MESSAGE);
    } finally {
      removeThrowaway(name, volume);
    }
  });

  test('stops within the docker timeout while the download cleaner waits on a slow torrent list', async ({ mocks }) => {
    test.setTimeout(120_000);

    const suffix = randomUUID().slice(0, 8);
    const name = `cleanuparr-shutdown-cleaner-${suffix}`;
    const volume = `cleanuparr-shutdown-cleaner-${suffix}`;
    const port = await freePort();
    const baseUrl = `http://127.0.0.1:${port}`;
    docker(['volume', 'create', volume]);

    try {
      startContainer(name, volume, port);
      const api = await createAdmin(baseUrl);

      await mocks.downloadClient.stubMany([
        qbitLoginOkStub(),
        {
          request: { method: 'GET', urlPath: '/api/v2/app/webapiVersion' },
          response: { status: 200, body: '2.11.4', headers: { 'Content-Type': 'text/plain' } },
        },
        {
          request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
          response: { status: 200, jsonBody: [], fixedDelayMilliseconds: 30_000 },
        },
      ]);

      const created = await api.downloadClient.create(
        buildDownloadClientPayload('qbittorrent', {
          name: `slow-list-${suffix}`,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          username: 'admin',
          password: 'admin',
        }),
      );
      expect(created.status).toBeLessThan(300);
      const clientId = (await created.json()).id as string;

      // The job skips clients without an enabled cleanup setting.
      const rule = await api.downloadCleaner.createSeedingRule(clientId, {
        name: `slow-list-rule-${suffix}`,
        categories: ['slow-list'],
        trackerPatterns: [],
        tagsAny: [],
        tagsAll: [],
        privacyType: 'Both',
        maxRatio: 1,
        minSeedTime: 0,
        maxSeedTime: -1,
        deleteSourceFiles: false,
      });
      expect(rule.status, `createSeedingRule: ${rule.status}`).toBe(201);

      const cleanerConfig = await (await api.downloadCleaner.getConfig()).json();
      const updated = await api.downloadCleaner.updateConfig({ ...cleanerConfig, enabled: true });
      expect(updated.ok, `download cleaner config update: ${updated.status} ${await updated.text()}`).toBe(true);

      const findLists = () => mocks.downloadClient.findRequests({ method: 'GET', urlPath: '/api/v2/torrents/info' });
      const baseline = (await findLists()).length;

      const trigger = await api.jobs.trigger('DownloadCleaner');
      expect(trigger.status).toBe(200);

      await waitForWireMockRequests(findLists, baseline + 1);

      const { elapsedMs, exitCode } = stopContainer(name);
      expect(elapsedMs, `docker stop took ${elapsedMs}ms`).toBeLessThan(10_000);
      expect(exitCode).not.toBe(137);

      docker(['start', name]);
      const restartedApi = new CleanuparrApi({ baseUrl });
      await waitForApp(restartedApi.client);
      await loginAdmin(restartedApi);

      const jobRes = await restartedApi.jobs.get('DownloadCleaner');
      expect(jobRes.status).toBe(200);
      const job = (await jobRes.json()) as { lastRunStatus?: string | null; lastRunError?: string | null };
      expect(job.lastRunStatus).toBe('Failed');
      expect(job.lastRunError).toBe(SHUTDOWN_MESSAGE);
    } finally {
      removeThrowaway(name, volume);
    }
  });

  test('stops within the docker timeout while the malware blocker waits on a slow blocklist', async ({ mocks }) => {
    test.setTimeout(120_000);

    const suffix = randomUUID().slice(0, 8);
    const name = `cleanuparr-shutdown-malware-${suffix}`;
    const volume = `cleanuparr-shutdown-malware-${suffix}`;
    const port = await freePort();
    const baseUrl = `http://127.0.0.1:${port}`;
    docker(['volume', 'create', volume]);

    try {
      startContainer(name, volume, port);
      const api = await createAdmin(baseUrl);

      await mocks.downloadClient.stubMany([
        qbitLoginOkStub(),
        {
          request: { method: 'GET', urlPath: '/api/v2/app/webapiVersion' },
          response: { status: 200, body: '2.11.4', headers: { 'Content-Type': 'text/plain' } },
        },
      ]);

      const created = await api.downloadClient.create(
        buildDownloadClientPayload('qbittorrent', {
          name: `slow-blocklist-${suffix}`,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          username: 'admin',
          password: 'admin',
        }),
      );
      expect(created.status).toBeLessThan(300);

      const blocklistPath = `/slow-blocklist-${suffix}`;
      await mocks.blocklist.stub({
        request: { method: 'GET', urlPath: blocklistPath },
        response: {
          status: 200,
          body: '*.exe\n',
          headers: { 'Content-Type': 'text/plain' },
          fixedDelayMilliseconds: 30_000,
        },
      });

      const config = (await (await api.malwareBlocker.getConfig()).json()) as Record<string, unknown>;
      const disabled = (key: string) => ({
        ...((config[key] as Record<string, unknown>) ?? {}),
        enabled: false,
      });
      const updated = await api.malwareBlocker.updateConfig({
        ...config,
        enabled: true,
        useAdvancedScheduling: true,
        cronExpression: farFutureCron(),
        sonarr: {
          ...((config.sonarr as Record<string, unknown>) ?? {}),
          enabled: true,
          blocklistPath: `${TEST_CONFIG.mocks.blocklistUrl}${blocklistPath}`,
          blocklistType: 'Blacklist',
        },
        radarr: disabled('radarr'),
        lidarr: disabled('lidarr'),
        readarr: disabled('readarr'),
        whisparr: disabled('whisparr'),
        sportarr: disabled('sportarr'),
        lazyLibrarian: disabled('lazyLibrarian'),
        chaptarr: disabled('chaptarr'),
      });
      expect(updated.ok, `malware blocker config update: ${updated.status} ${await updated.text()}`).toBe(true);

      const findBlocklist = () => mocks.blocklist.findRequests({ method: 'GET', urlPath: blocklistPath });
      const baseline = (await findBlocklist()).length;

      const trigger = await api.jobs.trigger('MalwareBlocker');
      expect(trigger.status).toBe(200);

      await waitForWireMockRequests(findBlocklist, baseline + 1);

      const { elapsedMs, exitCode } = stopContainer(name);
      expect(elapsedMs, `docker stop took ${elapsedMs}ms`).toBeLessThan(10_000);
      expect(exitCode).not.toBe(137);

      docker(['start', name]);
      const restartedApi = new CleanuparrApi({ baseUrl });
      await waitForApp(restartedApi.client);
      await loginAdmin(restartedApi);

      const jobRes = await restartedApi.jobs.get('MalwareBlocker');
      expect(jobRes.status).toBe(200);
      const job = (await jobRes.json()) as { lastRunStatus?: string | null; lastRunError?: string | null };
      expect(job.lastRunStatus).toBe('Failed');
      expect(job.lastRunError).toBe(SHUTDOWN_MESSAGE);
    } finally {
      removeThrowaway(name, volume);
    }
  });

  test('stops within the docker timeout while blacklist sync waits on a slow blacklist', async ({ mocks }) => {
    test.setTimeout(120_000);

    const suffix = randomUUID().slice(0, 8);
    const name = `cleanuparr-shutdown-blacklist-${suffix}`;
    const volume = `cleanuparr-shutdown-blacklist-${suffix}`;
    const port = await freePort();
    const baseUrl = `http://127.0.0.1:${port}`;
    docker(['volume', 'create', volume]);

    try {
      startContainer(name, volume, port);
      const api = await createAdmin(baseUrl);

      const blocklistPath = `/slow-blacklist-${suffix}`;
      await mocks.blocklist.stub({
        request: { method: 'GET', urlPath: blocklistPath },
        response: {
          status: 200,
          body: '*.exe\n',
          headers: { 'Content-Type': 'text/plain' },
          fixedDelayMilliseconds: 30_000,
        },
      });

      const findBlocklist = () => mocks.blocklist.findRequests({ method: 'GET', urlPath: blocklistPath });
      const baseline = (await findBlocklist()).length;

      const config = (await (await api.blacklistSync.getConfig()).json()) as Record<string, unknown>;
      const updated = await api.blacklistSync.updateConfig({
        ...config,
        enabled: true,
        cronExpression: farFutureCron(),
        blacklistPath: `${TEST_CONFIG.mocks.blocklistUrl}${blocklistPath}`,
      });
      expect(updated.ok, `blacklist sync config update: ${updated.status} ${await updated.text()}`).toBe(true);

      await waitForWireMockRequests(findBlocklist, baseline + 1);

      const { elapsedMs, exitCode } = stopContainer(name);
      expect(elapsedMs, `docker stop took ${elapsedMs}ms`).toBeLessThan(10_000);
      expect(exitCode).not.toBe(137);

      docker(['start', name]);
      const restartedApi = new CleanuparrApi({ baseUrl });
      await waitForApp(restartedApi.client);
      await loginAdmin(restartedApi);

      const jobRes = await restartedApi.jobs.get('BlacklistSynchronizer');
      expect(jobRes.status).toBe(200);
      const job = (await jobRes.json()) as { lastRunStatus?: string | null; lastRunError?: string | null };
      expect(job.lastRunStatus).toBe('Failed');
      expect(job.lastRunError).toBe(SHUTDOWN_MESSAGE);
    } finally {
      removeThrowaway(name, volume);
    }
  });

  test('stops within the docker timeout while blacklist sync waits on a slow client login', async ({ mocks }) => {
    test.setTimeout(120_000);

    const suffix = randomUUID().slice(0, 8);
    const name = `cleanuparr-shutdown-blacklist-login-${suffix}`;
    const volume = `cleanuparr-shutdown-blacklist-login-${suffix}`;
    const port = await freePort();
    const baseUrl = `http://127.0.0.1:${port}`;
    docker(['volume', 'create', volume]);

    try {
      startContainer(name, volume, port);
      const api = await createAdmin(baseUrl);

      const blocklistPath = `/blacklist-login-${suffix}`;
      await mocks.blocklist.stub({
        request: { method: 'GET', urlPath: blocklistPath },
        response: {
          status: 200,
          body: '*.exe\n',
          headers: { 'Content-Type': 'text/plain' },
        },
      });

      await mocks.downloadClient.stub({
        request: { method: 'POST', urlPath: '/api/v2/auth/login' },
        response: {
          status: 200,
          body: 'Ok.',
          headers: { 'Content-Type': 'text/plain', 'Set-Cookie': 'SID=slow; Path=/' },
          fixedDelayMilliseconds: 30_000,
        },
      });
      const created = await api.downloadClient.create(
        buildDownloadClientPayload('qbittorrent', {
          name: `slow-login-${suffix}`,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          username: 'admin',
          password: 'admin',
        }),
      );
      expect(created.status).toBeLessThan(300);

      const findLogins = () => mocks.downloadClient.findRequests({ method: 'POST', urlPath: '/api/v2/auth/login' });
      const baseline = (await findLogins()).length;

      const config = (await (await api.blacklistSync.getConfig()).json()) as Record<string, unknown>;
      const updated = await api.blacklistSync.updateConfig({
        ...config,
        enabled: true,
        cronExpression: farFutureCron(),
        blacklistPath: `${TEST_CONFIG.mocks.blocklistUrl}${blocklistPath}`,
      });
      expect(updated.ok, `blacklist sync config update: ${updated.status} ${await updated.text()}`).toBe(true);

      await waitForWireMockRequests(findLogins, baseline + 1);

      const { elapsedMs, exitCode } = stopContainer(name);
      expect(elapsedMs, `docker stop took ${elapsedMs}ms`).toBeLessThan(10_000);
      expect(exitCode).not.toBe(137);

      docker(['start', name]);
      const restartedApi = new CleanuparrApi({ baseUrl });
      await waitForApp(restartedApi.client);
      await loginAdmin(restartedApi);

      const jobRes = await restartedApi.jobs.get('BlacklistSynchronizer');
      expect(jobRes.status).toBe(200);
      const job = (await jobRes.json()) as { lastRunStatus?: string | null; lastRunError?: string | null };
      expect(job.lastRunStatus).toBe('Failed');
      expect(job.lastRunError).toBe(SHUTDOWN_MESSAGE);
    } finally {
      removeThrowaway(name, volume);
    }
  });
});
