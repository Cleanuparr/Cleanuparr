import { randomUUID } from 'node:crypto';
import { rmSync } from 'node:fs';
import { join } from 'node:path';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { CleanuparrApi } from '../helpers/api';
import type { ArrType } from '../helpers/api/arr';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import {
  createSeedingRule,
  deleteSeedingRule,
  loginAndGetToken,
  runJob,
  updateUnlinkedConfig,
} from '../helpers/app-api';
import {
  HOST_DOWNLOADS,
  clearDownloadClients,
  enableDownloadCleaner,
  restoreDownloadCleaner,
} from '../helpers/download-cleaner';
import { writeFileShared } from '../helpers/shared-volume';
import { webhookPayloads } from '../helpers/webhook';

const ARR_TYPES: ArrType[] = [
  'sonarr',
  'radarr',
  'lidarr',
  'readarr',
  'chaptarr',
  'whisparr',
  'sportarr',
  'lazylibrarian',
];

async function deleteAllArrInstances(api: CleanuparrApi): Promise<void> {
  for (const type of ARR_TYPES) {
    const config = (await (await api.arr.getConfig(type)).json()) as {
      instances?: Array<{ id: string }>;
    };
    for (const instance of config.instances ?? []) {
      await api.arr.deleteInstance(type, instance.id);
    }
  }
}

async function createWebhook(
  api: CleanuparrApi,
  name: string,
  path: string,
  flags: Record<string, boolean>,
): Promise<string> {
  const res = await api.notifications.create('webhook', {
    name,
    url: `${TEST_CONFIG.mocks.notifyUrl}${path}`,
    method: 'Post',
    headers: [],
    isEnabled: true,
    ...flags,
  });
  const body = await res.text();
  expect(res.status, body).toBeLessThan(300);
  return (JSON.parse(body) as { id: string }).id;
}

test.describe.serial('Notifications: download cleaner events', () => {
  let token: string;
  let admin: CleanuparrApi;
  let previousCleaner: Awaited<ReturnType<typeof enableDownloadCleaner>>;

  test.beforeAll(async () => {
    test.setTimeout(120_000);
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    await deleteAllArrInstances(admin);
    await clearDownloadClients(token);
    previousCleaner = await enableDownloadCleaner(token);
  });

  test.afterAll(async () => {
    await restoreDownloadCleaner(token, previousCleaner);
    await clearDownloadClients(token);
  });

  test('stopping a torrent and changing an unlinked category notify only subscribed providers', async ({ mocks }) => {
    test.setTimeout(120_000);

    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const stopHash = `${suffix.replace(/[^a-f0-9]/gi, '').toLowerCase()}a1`.padEnd(40, '1').slice(0, 40);
    const unlinkedHash = `${suffix.replace(/[^a-f0-9]/gi, '').toLowerCase()}b2`.padEnd(40, '2').slice(0, 40);
    const stopCategory = `notify-stop-${suffix}`;
    const unlinkedCategory = `notify-unlinked-${suffix}`;
    const targetCategory = `notify-target-${suffix}`;
    const hookPath = `/hook-cleaner-${suffix}`;
    const controlPath = `/hook-cleaner-control-${suffix}`;
    const fileName = `notify-unlinked-${suffix}.bin`;
    const hostFilePath = join(HOST_DOWNLOADS, fileName);
    const providerIds: string[] = [];
    let clientId: string | undefined;
    let ruleId: string | undefined;

    writeFileShared(hostFilePath, 'e2e');

    try {
      await mocks.downloadClient.stubMany([
        {
          request: { method: 'GET', urlPath: '/api/v2/torrents/info' },
          response: {
            status: 200,
            jsonBody: [
              {
                hash: stopHash,
                name: 'stop-notify-torrent',
                size: 1000,
                progress: 1,
                dlspeed: 0,
                upspeed: 0,
                ratio: 0.5,
                eta: 0,
                state: 'uploading',
                category: stopCategory,
                tags: '',
                save_path: '/downloads',
                downloaded: 1000,
                total_size: 1000,
                seeding_time: 1000,
                num_complete: 0,
              },
              {
                hash: unlinkedHash,
                name: 'unlinked-notify-torrent',
                size: 1000,
                progress: 1,
                dlspeed: 0,
                upspeed: 0,
                ratio: 0,
                eta: 0,
                state: 'uploading',
                category: unlinkedCategory,
                tags: '',
                save_path: '/downloads',
                downloaded: 1000,
                total_size: 1000,
                seeding_time: 1000,
                num_complete: 0,
              },
            ],
          },
          priority: 1,
        },
        {
          request: { method: 'GET', urlPath: '/api/v2/torrents/properties' },
          response: {
            status: 200,
            jsonBody: { save_path: '/downloads', total_size: 1000, is_private: false },
          },
          priority: 1,
        },
        {
          request: { method: 'GET', urlPath: '/api/v2/torrents/trackers' },
          response: {
            status: 200,
            jsonBody: [
              {
                url: 'http://tracker.invalid/announce',
                status: 2,
                num_peers: 0,
                num_seeds: 0,
                msg: '',
              },
            ],
          },
          priority: 1,
        },
        {
          request: { method: 'GET', urlPath: '/api/v2/torrents/files' },
          response: {
            status: 200,
            jsonBody: [{ name: fileName, size: 1, progress: 1, priority: 1, index: 0 }],
          },
          priority: 1,
        },
        {
          request: { method: 'GET', urlPath: '/api/v2/torrents/categories' },
          response: { status: 200, jsonBody: {} },
          priority: 1,
        },
        {
          request: { method: 'GET', urlPath: '/api/v2/app/webapiVersion' },
          response: { status: 200, body: '2.9.0', headers: { 'Content-Type': 'text/plain' } },
          priority: 1,
        },
        {
          request: { method: 'POST', urlPathPattern: '/api/v2/torrents/.*' },
          response: { status: 200, body: '' },
          priority: 1,
        },
      ]);

      await mocks.notify.stubMany([
        { request: { method: 'POST', urlPath: hookPath }, response: { status: 200 } },
        { request: { method: 'POST', urlPath: controlPath }, response: { status: 200 } },
      ]);

      providerIds.push(
        await createWebhook(admin, `cleaner-${suffix}`, hookPath, {
          onDownloadStopped: true,
          onCategoryChanged: true,
        }),
      );
      providerIds.push(
        await createWebhook(admin, `cleaner-control-${suffix}`, controlPath, {
          onDownloadCleaned: true,
        }),
      );

      const clientRes = await admin.downloadClient.create(
        buildDownloadClientPayload('qbittorrent', {
          name: `notify-cleaner-client-${suffix}`,
          host: TEST_CONFIG.mocks.downloadClientUrl,
          downloadDirectorySource: '/downloads',
          downloadDirectoryTarget: '/e2e-downloads',
          enabled: true,
        }),
      );
      expect(clientRes.status).toBeLessThan(300);
      const createdClientId = (await clientRes.json()).id as string;
      clientId = createdClientId;

      const ruleRes = await createSeedingRule(token, createdClientId, {
        name: `notify-stop-rule-${suffix}`,
        categories: [stopCategory],
        trackerPatterns: [],
        tagsAny: [],
        tagsAll: [],
        privacyType: 'Both',
        maxRatio: -1,
        minSeedTime: 0,
        maxSeedTime: 0,
        minSeeders: 0,
        maxInactiveDays: -1,
        action: 'Stop',
        deleteSourceFiles: false,
      });
      expect(ruleRes.status).toBe(201);
      ruleId = (await ruleRes.json()).id;

      const unlinked = await updateUnlinkedConfig(token, createdClientId, {
        enabled: true,
        targetCategory,
        useTag: false,
        recheckHardLinksBeforeCleanup: false,
        ignoredRootDirs: [],
        categories: [unlinkedCategory],
      });
      expect(unlinked.ok).toBe(true);

      await runJob(token, 'DownloadCleaner');

      await expect
        .poll(
          async () => {
            const payloads = await webhookPayloads(mocks.notify, hookPath);
            return (
              payloads.some((p) => p.eventType === 'downloadStopped') &&
              payloads.some((p) => p.eventType === 'categoryChanged')
            );
          },
          { message: 'download cleaner notifications were not sent', timeout: 30_000 },
        )
        .toBe(true);

      const payloads = await webhookPayloads(mocks.notify, hookPath);

      const stopped = payloads.find((p) => p.eventType === 'downloadStopped');
      expect(stopped?.title).toBe(
        'Stopped item in download client with reason: MaxSeedTimeReached',
      );
      expect(stopped?.data.hash).toBe(stopHash);
      expect(stopped?.data.category).toBe(stopCategory.toLowerCase());
      expect(stopped?.data.ratio).toBe('0.5');
      expect(stopped?.description).toContain('stop-notify-torrent');

      const changed = payloads.find((p) => p.eventType === 'categoryChanged');
      expect(changed?.title).toBe('Category changed');
      expect(changed?.description).toBe('unlinked-notify-torrent');
      expect(changed?.data.hash).toBe(unlinkedHash);
      expect(changed?.data.oldCategory).toBe(unlinkedCategory);
      expect(changed?.data.newCategory).toBe(targetCategory);

      expect(await webhookPayloads(mocks.notify, controlPath)).toHaveLength(0);
    } finally {
      for (const id of providerIds) {
        await admin.notifications.delete(id).catch(() => undefined);
      }
      if (ruleId) {
        await deleteSeedingRule(token, ruleId).catch(() => undefined);
      }
      if (clientId) {
        await admin.downloadClient.delete(clientId).catch(() => undefined);
      }
      rmSync(hostFilePath, { force: true });
    }
  });
});
