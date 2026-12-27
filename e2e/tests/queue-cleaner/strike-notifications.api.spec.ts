import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import {
  cleanupQueueCheckEnvironment,
  configureQuietQueueCleaner,
  setupQueueCheckEnvironment,
  stubArrQueue,
  stubQbitMock,
  uniqueHash,
  waitForEventCount,
} from '../helpers/queue-check';
import { webhookPayloads } from '../helpers/webhook';

let token: string;
let admin: CleanuparrApi;
let baseline: Record<string, unknown>;
const rules: Array<{ kind: 'stall' | 'slow'; id: string }> = [];

async function createWebhook(
  name: string,
  path: string,
  flags: Record<string, boolean>,
): Promise<string> {
  const res = await admin.notifications.create('webhook', {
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

test.describe.serial('Notifications: queue rule strikes', () => {
  test.beforeAll(async () => {
    token = await loginAndGetToken();
    admin = new CleanuparrApi({ token });
    baseline = await admin.queueCleaner.getJsonConfig();
    await setupQueueCheckEnvironment(admin, { clientName: `qbit-strike-notify-${Date.now()}` });
    await configureQuietQueueCleaner(admin);
  });

  test.afterEach(async () => {
    for (const rule of rules.splice(0)) {
      await admin.queueCleaner.deleteRule(rule.kind, rule.id).catch(() => undefined);
    }
    await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
  });

  test.afterAll(async () => {
    await admin.queueCleaner.updateConfig(baseline).catch(() => undefined);
    await cleanupQueueCheckEnvironment(admin);
  });

  test('a stalled strike notifies only subscribed providers', async ({ mocks }) => {
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const hash = uniqueHash();
    const name = `stalled-notify-${suffix}`;
    const hookPath = `/hook-stalled-${suffix}`;
    const controlPath = `/hook-stalled-control-${suffix}`;
    const ruleName = `stall-rule-${suffix}`;
    const providerIds: string[] = [];

    try {
      await mocks.notify.stubMany([
        { request: { method: 'POST', urlPath: hookPath }, response: { status: 200 } },
        { request: { method: 'POST', urlPath: controlPath }, response: { status: 200 } },
      ]);

      providerIds.push(
        await createWebhook(`stalled-${suffix}`, hookPath, { onStalledStrike: true }),
      );
      providerIds.push(
        await createWebhook(`stalled-control-${suffix}`, controlPath, { onSlowStrike: true }),
      );

      await stubQbitMock(mocks.downloadClient, [
        {
          hash,
          name,
          state: 'stalledDL',
          progress: 0.25,
          size: 100_000,
          downloaded: 25_000,
        },
      ]);
      await stubArrQueue(mocks, [
        { id: 3101, title: name, downloadId: hash, seriesId: 1, episodeId: 1 },
      ]);

      const rule = await admin.queueCleaner.createRule('stall', {
        name: ruleName,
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
      const ruleBody = await rule.text();
      expect(rule.status, ruleBody).toBeLessThan(300);
      rules.push({ kind: 'stall', id: (JSON.parse(ruleBody) as { id: string }).id });

      await runJob(token, 'QueueCleaner');
      await waitForEventCount(admin, 'StalledStrike', hash, 1);

      await expect
        .poll(async () => (await webhookPayloads(mocks.notify, hookPath)).length, {
          message: 'the stalled strike notification was not sent',
          timeout: 15_000,
        })
        .toBeGreaterThan(0);

      const [payload] = await webhookPayloads(mocks.notify, hookPath);
      expect(payload.eventType).toBe('stalledStrike');
      expect(payload.title).toBe('Strike received with reason: Stalled');
      expect(payload.data.strikeType).toBe('Stalled');
      expect(payload.data.strikeCount).toBe('1');
      expect(payload.data.ruleName).toBe(ruleName);
      expect(payload.data.hash).toBe(hash.toLowerCase());

      expect(await webhookPayloads(mocks.notify, controlPath)).toHaveLength(0);
    } finally {
      for (const id of providerIds) {
        await admin.notifications.delete(id).catch(() => undefined);
      }
    }
  });

  test('a slow time strike notifies only subscribed providers', async ({ mocks }) => {
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const hash = uniqueHash();
    const name = `slow-time-notify-${suffix}`;
    const hookPath = `/hook-slow-time-${suffix}`;
    const controlPath = `/hook-slow-time-control-${suffix}`;
    const ruleName = `slow-time-rule-${suffix}`;
    const providerIds: string[] = [];

    try {
      await mocks.notify.stubMany([
        { request: { method: 'POST', urlPath: hookPath }, response: { status: 200 } },
        { request: { method: 'POST', urlPath: controlPath }, response: { status: 200 } },
      ]);

      providerIds.push(await createWebhook(`slow-time-${suffix}`, hookPath, { onSlowStrike: true }));
      providerIds.push(
        await createWebhook(`slow-time-control-${suffix}`, controlPath, {
          onStalledStrike: true,
        }),
      );

      await stubQbitMock(mocks.downloadClient, [
        {
          hash,
          name,
          progress: 0.5,
          downloadSpeed: 1024,
          eta: 7200,
          size: 100_000,
          downloaded: 50_000,
        },
      ]);
      await stubArrQueue(mocks, [
        { id: 3102, title: name, downloadId: hash, seriesId: 1, episodeId: 2 },
      ]);

      const rule = await admin.queueCleaner.createRule('slow', {
        name: ruleName,
        enabled: true,
        maxStrikes: 3,
        privacyType: 'Both',
        contentType: 'All',
        minCompletionPercentage: 0,
        maxCompletionPercentage: 100,
        deletePrivateTorrentsFromClient: false,
        changeCategory: false,
        resetStrikesOnProgress: false,
        minSpeed: '',
        maxTimeHours: 1,
        ignoreAboveSize: null,
        ignoreWhileAltSpeedActive: false,
      });
      const ruleBody = await rule.text();
      expect(rule.status, ruleBody).toBeLessThan(300);
      rules.push({ kind: 'slow', id: (JSON.parse(ruleBody) as { id: string }).id });

      await runJob(token, 'QueueCleaner');
      await waitForEventCount(admin, 'SlowTimeStrike', hash, 1);

      await expect
        .poll(async () => (await webhookPayloads(mocks.notify, hookPath)).length, {
          message: 'the slow time strike notification was not sent',
          timeout: 15_000,
        })
        .toBeGreaterThan(0);

      const [payload] = await webhookPayloads(mocks.notify, hookPath);
      expect(payload.eventType).toBe('slowTimeStrike');
      expect(payload.title).toBe('Strike received with reason: SlowTime');
      expect(payload.data.strikeType).toBe('SlowTime');
      expect(payload.data.strikeCount).toBe('1');
      expect(payload.data.ruleName).toBe(ruleName);
      expect(payload.data.hash).toBe(hash.toLowerCase());

      expect(await webhookPayloads(mocks.notify, controlPath)).toHaveLength(0);
    } finally {
      for (const id of providerIds) {
        await admin.notifications.delete(id).catch(() => undefined);
      }
    }
  });
});
