import { randomBytes } from 'node:crypto';
import { test, expect, TEST_CONFIG, CleanuparrApi, farFutureCron } from '../fixtures/base';
import type { ArrType } from '../helpers/api/arr';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  clearDownloadClients,
  deleteClient,
  deleteRule,
  enableDownloadCleaner,
  restoreDownloadCleaner,
  runCleanup,
} from '../helpers/download-cleaner';
import {
  stubArrQueue,
  stubQbitMock,
} from '../helpers/queue-check';
import { webhookPayloads } from '../helpers/webhook';

const ARR_TYPES: ArrType[] = ['sonarr', 'radarr', 'lidarr', 'readarr', 'chaptarr', 'whisparr', 'sportarr', 'lazylibrarian'];
const ARR_EXTERNAL_URL = 'https://sonarr.example.com/';
const CLIENT_EXTERNAL_URL = 'https://client.example.com/';

async function deleteAllArrInstances(api: CleanuparrApi): Promise<void> {
  for (const type of ARR_TYPES) {
    const config = (await (await api.arr.getConfig(type)).json()) as { instances?: Array<{ id: string }> };
    for (const instance of config.instances ?? []) {
      await api.arr.deleteInstance(type, instance.id);
    }
  }
}

function uniqueHash(): string {
  return randomBytes(20).toString('hex');
}

test.describe.serial('Removal notifications carry external URLs', () => {
  let token: string;
  let admin: CleanuparrApi;

  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
  });

  test('Queue item removal notification carries the arr instance external URL', async ({ mocks }, testInfo) => {
    test.setTimeout(120_000);
    const suffix = Date.now().toString(36);
    const hookPath = `/hook-external-arr-${suffix}`;
    const hash = uniqueHash();
    const title = `external-arr-${suffix}`;
    const originalQc = await admin.queueCleaner.getJsonConfig();
    let arrId: string | undefined;
    let clientId: string | undefined;
    let ruleId: string | undefined;
    let providerId: string | undefined;

    try {
      await deleteAllArrInstances(admin);
      await clearDownloadClients(token);

      const arrRes = await admin.arr.createInstance('sonarr', {
        name: `external-arr-${suffix}`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: 'external-url-key',
        version: 4,
        enabled: true,
        externalUrl: ARR_EXTERNAL_URL,
      });
      expect(arrRes.status, `create sonarr instance: ${arrRes.status}`).toBeLessThan(300);
      arrId = (await arrRes.json()).id as string;

      const clientRes = await admin.downloadClient.create(buildDownloadClientPayload('qbittorrent', {
        name: `external-arr-client-${suffix}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
      }));
      expect(clientRes.status, `create download client: ${clientRes.status}`).toBeLessThan(300);
      clientId = (await clientRes.json()).id as string;

      const configRes = await admin.queueCleaner.updateConfig({
        ...originalQc,
        enabled: true,
        cronExpression: farFutureCron(),
        useAdvancedScheduling: true,
        ignoredDownloads: [],
        processNoContentId: false,
        downloadingMetadataMaxStrikes: 0,
        failedImport: { ...(originalQc.failedImport as Record<string, unknown>), maxStrikes: 0 },
        errored: { ...(originalQc.errored as Record<string, unknown>), maxStrikes: 0 },
      });
      expect(configRes.ok, `queue cleaner config update: ${configRes.status}`).toBe(true);

      const ruleRes = await admin.queueCleaner.createRule('stall', {
        name: `external-arr-stall-${suffix}`,
        enabled: true,
        maxStrikes: 3,
        privacyType: 'Both',
        contentType: 'All',
        minCompletionPercentage: 0,
        maxCompletionPercentage: 100,
        deletePrivateTorrentsFromClient: false,
        changeCategory: false,
        resetStrikesOnProgress: false,
        minimumProgress: null,
      });
      expect(ruleRes.status, `create stall rule: ${ruleRes.status}`).toBeLessThan(300);
      ruleId = (await ruleRes.json()).id as string;

      await stubQbitMock(mocks.downloadClient, [
        { hash, name: title, state: 'stalledDL', progress: 0.5, size: 1000, downloaded: 500 },
      ]);
      await stubArrQueue(mocks, [
        { id: 9501, title, downloadId: hash, seriesId: 1, episodeId: 1 },
      ]);
      await mocks.notify.stub({
        request: { method: 'POST', urlPath: hookPath },
        response: { status: 200 },
      });

      const providerRes = await admin.notifications.create('webhook', {
        name: `external-arr-hook-${suffix}`,
        url: `${TEST_CONFIG.mocks.notifyUrl}${hookPath}`,
        method: 'Post',
        headers: [],
        isEnabled: true,
        onQueueItemDeleted: true,
      });
      expect(providerRes.status, `create webhook provider: ${providerRes.status}`).toBeLessThan(300);
      providerId = (await providerRes.json()).id as string;

      for (let run = 0; run < 3; run++) {
        await runJob(token, 'QueueCleaner');
      }

      await expect.poll(
        async () => (await webhookPayloads(mocks.notify, hookPath)).find((payload) => payload.eventType === 'queueItemDeleted')?.data.url,
        { message: 'the queue removal notification never arrived', timeout: 30_000, intervals: [500] },
      ).toBe(ARR_EXTERNAL_URL);
    } finally {
      await runCleanup(testInfo, [
        async () => {
          const res = await admin.queueCleaner.updateConfig(originalQc);
          expect(res.ok, `restore queue cleaner config: ${res.status}`).toBe(true);
        },
        async () => {
          if (ruleId) {
            const res = await admin.queueCleaner.deleteRule('stall', ruleId);
            expect([200, 204, 404]).toContain(res.status);
          }
        },
        async () => {
          if (providerId) {
            await admin.notifications.delete(providerId);
          }
        },
        () => deleteClient(token, clientId),
        async () => {
          if (arrId) {
            await admin.arr.deleteInstance('sonarr', arrId);
          }
        },
      ]);
    }
  });

  test('Download cleaned notification carries the download client external URL', async ({ mocks }, testInfo) => {
    test.setTimeout(120_000);
    const suffix = Date.now().toString(36);
    const hookPath = `/hook-external-client-${suffix}`;
    const hash = uniqueHash();
    const category = `external-client-${suffix}`;
    const previousCleaner = await enableDownloadCleaner(token);
    let clientId: string | undefined;
    let ruleId: string | undefined;
    let providerId: string | undefined;

    try {
      await deleteAllArrInstances(admin);
      await clearDownloadClients(token);

      const clientRes = await admin.downloadClient.create(buildDownloadClientPayload('qbittorrent', {
        name: `external-client-${suffix}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        externalUrl: CLIENT_EXTERNAL_URL,
      }));
      expect(clientRes.status, `create download client: ${clientRes.status}`).toBeLessThan(300);
      clientId = (await clientRes.json()).id as string;

      await mocks.downloadClient.stubMany([
        {
          priority: 1,
          request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
          response: {
            status: 200,
            jsonBody: [{
              hash,
              name: 'external-client-torrent',
              size: 1000,
              progress: 1,
              dlspeed: 0,
              upspeed: 0,
              ratio: 2,
              state: 'uploading',
              category,
              tags: '',
              save_path: '/downloads',
              seeding_time: 3600,
              downloaded: 1000,
              num_complete: 0,
            }],
          },
        },
        {
          priority: 1,
          request: { method: 'GET', urlPath: '/api/v2/torrents/properties' },
          response: { status: 200, jsonBody: { save_path: '/downloads', total_size: 1000, is_private: false } },
        },
        {
          priority: 1,
          request: { method: 'GET', urlPath: '/api/v2/torrents/trackers' },
          response: { status: 200, jsonBody: [] },
        },
        {
          priority: 1,
          request: { method: 'POST', urlPath: '/api/v2/torrents/delete' },
          response: { status: 200, body: '' },
        },
      ]);
      await mocks.notify.stub({
        request: { method: 'POST', urlPath: hookPath },
        response: { status: 200 },
      });

      const ruleRes = await admin.downloadCleaner.createSeedingRule(clientId as string, {
        name: `external-client-rule-${suffix}`,
        categories: [category],
        trackerPatterns: [],
        tagsAny: [],
        tagsAll: [],
        privacyType: 'Both',
        maxRatio: 1.5,
        minSeedTime: 0,
        maxSeedTime: -1,
        minSeeders: 0,
        maxInactiveDays: -1,
        action: 'Delete',
        deleteSourceFiles: false,
      });
      expect(ruleRes.status, `create seeding rule: ${ruleRes.status}`).toBe(201);
      ruleId = (await ruleRes.json()).id as string;

      const providerRes = await admin.notifications.create('webhook', {
        name: `external-client-hook-${suffix}`,
        url: `${TEST_CONFIG.mocks.notifyUrl}${hookPath}`,
        method: 'Post',
        headers: [],
        isEnabled: true,
        onDownloadCleaned: true,
      });
      expect(providerRes.status, `create webhook provider: ${providerRes.status}`).toBeLessThan(300);
      providerId = (await providerRes.json()).id as string;

      await runJob(token, 'DownloadCleaner');

      await expect.poll(
        async () => (await webhookPayloads(mocks.notify, hookPath)).find((payload) => payload.eventType === 'downloadCleaned')?.data.url,
        { message: 'the download cleaned notification never arrived', timeout: 30_000, intervals: [500] },
      ).toBe(CLIENT_EXTERNAL_URL);
    } finally {
      await runCleanup(testInfo, [
        () => restoreDownloadCleaner(token, previousCleaner),
        async () => {
          if (ruleId) {
            const res = await admin.downloadCleaner.deleteSeedingRule(ruleId);
            expect([200, 204, 404]).toContain(res.status);
          }
        },
        async () => {
          if (providerId) {
            await admin.notifications.delete(providerId);
          }
        },
        () => deleteClient(token, clientId),
      ]);
    }
  });
});
