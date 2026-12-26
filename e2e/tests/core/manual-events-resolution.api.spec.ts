import { test, expect, TEST_CONFIG, CleanuparrApi } from '../fixtures/base';
import { adminTokens } from '../helpers/test-lifecycle';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { buildDownloadClientPayload } from '../helpers/api/download-client';
import { ArrStubs, DownloadClientStubs, type MockServers } from '../helpers/mocks';

interface ManualEventEntry {
  id: string;
  type: string;
  severity: string;
  itemTitle?: string;
  itemHash?: string;
  isResolved: boolean;
  resolvedAt?: string | null;
}

interface CreatedEvents {
  titles: string[];
  events: ManualEventEntry[];
}

let api: CleanuparrApi;
let originalConfig: Record<string, unknown>;
let sonarrId: string | undefined;
let clientId: string | undefined;

async function createSearchNotTriggeredEvents(
  eventsApi: CleanuparrApi,
  mocks: MockServers,
  prefix: string,
): Promise<CreatedEvents> {
  const suffix = `${Date.now()}-${Math.random().toString(36).slice(2, 7)}`;
  const titles = [`${prefix}-one-${suffix}`, `${prefix}-two-${suffix}`];
  const hashes = [
    `E2E-${prefix.toUpperCase()}-ONE-${suffix}`.replace(/[^A-Za-z0-9_-]/g, ''),
    `E2E-${prefix.toUpperCase()}-TWO-${suffix}`.replace(/[^A-Za-z0-9_-]/g, ''),
  ];

  await ArrStubs.applyArrDefaults(mocks.arr);
  await mocks.arr.stub(
    ArrStubs.arrQueueStub([
      { id: 6101, title: titles[0], status: 'warning', downloadId: hashes[0], protocol: 'usenet' },
      { id: 6102, title: titles[1], status: 'warning', downloadId: hashes[1], protocol: 'usenet' },
    ]),
  );
  await mocks.arr.stub(ArrStubs.arrQueueDeleteStub());
  await mocks.downloadClient.stub(DownloadClientStubs.sabQueueStub([]));
  await mocks.downloadClient.stub(
    DownloadClientStubs.sabHistoryStub([
      { nzo_id: hashes[0], status: 'Failed', fail_message: 'Download failed' },
      { nzo_id: hashes[1], status: 'Failed', fail_message: 'Download failed' },
    ]),
  );

  const trigger = await eventsApi.jobs.trigger('QueueCleaner');
  expect(trigger.status).toBeLessThan(300);

  await expect
    .poll(
      async () => {
        const body = await (await eventsApi.manualEvents.list({ search: prefix, pageSize: 100 })).json();
        const items: ManualEventEntry[] = body.items ?? [];
        return titles.every((title) => items.some((event) => event.itemTitle === title));
      },
      { timeout: 20_000, intervals: [500] },
    )
    .toBe(true);

  const body = await (await eventsApi.manualEvents.list({ search: prefix, pageSize: 100 })).json();
  const items: ManualEventEntry[] = body.items ?? [];
  const events = items.filter((event) => titles.includes(event.itemTitle ?? ''));
  return { titles, events };
}

test.describe.serial('Core: manual event resolution', () => {
  test.beforeAll(async () => {
    api = new CleanuparrApi({ token: adminTokens().accessToken });
    originalConfig = await api.queueCleaner.getJsonConfig();

    const updated = await api.queueCleaner.updateConfig({
      ...originalConfig,
      processNoContentId: true,
    });
    if (!updated.ok) {
      throw new Error(`queue cleaner updateConfig: ${updated.status} ${await updated.text()}`);
    }

    const suffix = `${Date.now()}-${Math.random().toString(36).slice(2, 7)}`;
    const instance = await api.arr.createInstance('sonarr', {
      name: `manual-events-sonarr-${suffix}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'e2e-key',
      version: 3,
      enabled: true,
    });
    if (!instance.ok) {
      throw new Error(`sonarr createInstance: ${instance.status} ${await instance.text()}`);
    }
    sonarrId = (await instance.json()).id;

    const client = await api.downloadClient.create(
      buildDownloadClientPayload('sabnzbd', {
        name: `manual-events-sab-${suffix}`,
        host: TEST_CONFIG.mocks.downloadClientUrl,
        apiKey: 'e2e-key',
      }),
    );
    if (!client.ok) {
      throw new Error(`sab create: ${client.status} ${await client.text()}`);
    }
    clientId = (await client.json()).id;
  });

  test.afterAll(async () => {
    if (sonarrId) {
      await api.arr.deleteInstance('sonarr', sonarrId);
    }
    if (clientId) {
      await api.downloadClient.delete(clientId);
    }
    await api.client.post('/api/ManualEvents/resolve_all');
    await api.queueCleaner.updateConfig(originalConfig);
  });

  test('POST /api/ManualEvents/{id}/resolve resolves only the named event', async ({ mocks }) => {
    const { events } = await createSearchNotTriggeredEvents(api, mocks, 'manual-resolve');
    expect(events).toHaveLength(2);

    const first = events[0];
    const second = events[1];
    expect(first.type).toBe('SearchNotTriggered');
    expect(first.severity).toBe('Warning');
    expect(first.isResolved).toBe(false);

    const resolved = await api.manualEvents.resolve(first.id);
    expect(resolved.status).toBe(200);

    const firstAfter: ManualEventEntry = await (await api.manualEvents.get(first.id)).json();
    expect(firstAfter.isResolved).toBe(true);
    expect(firstAfter.resolvedAt).toBeTruthy();

    const secondAfter: ManualEventEntry = await (await api.manualEvents.get(second.id)).json();
    expect(secondAfter.isResolved).toBe(false);
    expect(secondAfter.resolvedAt ?? null).toBeNull();

    const cleanup = await api.manualEvents.resolve(second.id);
    expect(cleanup.status).toBe(200);
  });

  test('POST /api/ManualEvents/resolve_all resolves every unresolved event', async ({ mocks }) => {
    const { events } = await createSearchNotTriggeredEvents(api, mocks, 'manual-resolve-all');
    expect(events).toHaveLength(2);

    const statsBefore: { unresolvedEvents: number } = await (await api.manualEvents.stats()).json();
    expect(statsBefore.unresolvedEvents).toBeGreaterThanOrEqual(2);

    const res = await api.client.post('/api/ManualEvents/resolve_all');
    expect(res.status).toBe(200);
    const body: { resolvedCount: number } = await res.json();
    expect(body.resolvedCount).toBeGreaterThanOrEqual(2);

    for (const event of events) {
      const after: ManualEventEntry = await (await api.manualEvents.get(event.id)).json();
      expect(after.isResolved).toBe(true);
      expect(after.resolvedAt).toBeTruthy();
    }

    const statsAfter: { unresolvedEvents: number } = await (await api.manualEvents.stats()).json();
    expect(statsAfter.unresolvedEvents).toBe(0);
  });

  test('suppresses duplicate unresolved manual events and resolved events within the cooldown', async ({ mocks }) => {
    const token = await loginAndGetToken();
    const suffix = `${Date.now()}-${Math.random().toString(36).slice(2, 7)}`;
    const prefix = `manual-duplicate-${suffix}`;
    const titleA = `${prefix}-a`;
    const titleB = `${prefix}-b`;
    const titleC = `${prefix}-c`;
    const hashA = `E2E-MANUAL-DUPLICATE-A-${suffix}`.replace(/[^A-Za-z0-9_-]/g, '');
    const hashB = `E2E-MANUAL-DUPLICATE-B-${suffix}`.replace(/[^A-Za-z0-9_-]/g, '');
    const hashC = `E2E-MANUAL-DUPLICATE-C-${suffix}`.replace(/[^A-Za-z0-9_-]/g, '');

    const listEvents = async (): Promise<ManualEventEntry[]> => {
      const body = await (await api.manualEvents.list({ search: prefix, pageSize: 100 })).json();
      return (body.items ?? []) as ManualEventEntry[];
    };

    const stage = async (records: Array<{ id: number; title: string; downloadId: string }>): Promise<void> => {
      await mocks.arr.resetMappings();
      await ArrStubs.applyArrDefaults(mocks.arr);
      await mocks.arr.stub(
        ArrStubs.arrQueueStub(
          records.map((record) => ({ ...record, status: 'warning', protocol: 'usenet' })),
        ),
      );
      await mocks.arr.stub(ArrStubs.arrQueueDeleteStub());
      await mocks.downloadClient.resetMappings();
      await mocks.downloadClient.stub(DownloadClientStubs.sabQueueStub([]));
      await mocks.downloadClient.stub(
        DownloadClientStubs.sabHistoryStub(
          records.map((record) => ({
            nzo_id: record.downloadId,
            status: 'Failed',
            fail_message: 'Download failed',
          })),
        ),
      );
    };

    await stage([{ id: 6201, title: titleA, downloadId: hashA }]);
    await runJob(token, 'QueueCleaner');
    await expect.poll(async () => (await listEvents()).some((event) => event.itemTitle === titleA)).toBe(true);

    await stage([
      { id: 6201, title: titleA, downloadId: hashA },
      { id: 6202, title: titleB, downloadId: hashB },
    ]);
    await runJob(token, 'QueueCleaner');
    await expect.poll(async () => (await listEvents()).some((event) => event.itemTitle === titleB)).toBe(true);

    const afterSecondRun = await listEvents();
    const aEvents = afterSecondRun.filter((event) => event.itemTitle === titleA);
    const bEvents = afterSecondRun.filter((event) => event.itemTitle === titleB);
    expect(aEvents).toHaveLength(1);
    expect(bEvents).toHaveLength(1);
    expect(aEvents[0].type).toBe('SearchNotTriggered');
    expect(aEvents[0].severity).toBe('Warning');
    expect(aEvents[0].isResolved).toBe(false);
    expect(aEvents[0].resolvedAt ?? null).toBeNull();

    const resolved = await api.manualEvents.resolve(aEvents[0].id);
    expect(resolved.status).toBe(200);

    await stage([
      { id: 6201, title: titleA, downloadId: hashA },
      { id: 6202, title: titleB, downloadId: hashB },
      { id: 6203, title: titleC, downloadId: hashC },
    ]);
    await runJob(token, 'QueueCleaner');
    await expect.poll(async () => (await listEvents()).some((event) => event.itemTitle === titleC)).toBe(true);

    const afterResolvedRun = await listEvents();
    expect(afterResolvedRun.filter((event) => event.itemTitle === titleA)).toHaveLength(1);
    expect(afterResolvedRun.filter((event) => event.itemTitle === titleB)).toHaveLength(1);
    expect(afterResolvedRun.filter((event) => event.itemTitle === titleC)).toHaveLength(1);
    expect(afterResolvedRun.find((event) => event.itemTitle === titleA)?.isResolved).toBe(true);
  });
});
