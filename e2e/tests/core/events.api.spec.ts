import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import { ArrStubs, type MockServers } from '../helpers/mocks';

interface EventItem {
  id: string;
  eventType: string;
  severity: string;
  message: string;
  timestamp: string;
  isDryRun: boolean;
}

async function listEvents(api: CleanuparrApi, query: Record<string, unknown>): Promise<EventItem[]> {
  const res = await api.events.list({ page: 1, pageSize: 100, ...query });
  expect(res.status).toBe(200);
  const body = await res.json();
  return (body.items ?? []) as EventItem[];
}

async function seedArrHealthEvents(
  api: CleanuparrApi,
  mocks: MockServers,
): Promise<{ name: string; instanceId: string }> {
  const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
  const name = `events-filter-${suffix}`;
  const apiKey = `events-filter-key-${suffix}`;
  const created = await api.arr.createInstance('radarr', {
    name,
    url: 'http://localhost:1',
    apiKey,
    version: 3,
    enabled: true,
  });
  expect(created.status).toBeLessThan(300);
  const instanceId = (await created.json()).id as string;

  try {
    await mocks.arr.stub(ArrStubs.arrHealthStub());
    await api.health.checkAll();
    await expect.poll(async () => (await listEvents(api, { search: name })).length, { timeout: 20_000 }).toBe(1);

    const updated = await api.arr.updateInstance('radarr', instanceId, {
      name,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey,
      version: 3,
      enabled: true,
    });
    expect(updated.ok).toBe(true);
    await api.health.checkAll();
    await expect.poll(async () => (await listEvents(api, { search: name })).length, { timeout: 20_000 }).toBe(2);
  } catch (error) {
    await api.arr.deleteInstance('radarr', instanceId).catch(() => undefined);
    throw error;
  }

  return { name, instanceId };
}

test.describe('Core — events', () => {
  test('GET /api/events returns paginated payload', async ({ api }) => {
    const res = await api.events.list({ page: 1, pageSize: 10 });
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(typeof body).toBe('object');
    expect(Array.isArray(body.items) || Array.isArray(body.records)).toBe(true);
  });

  test('GET /types returns string array', async ({ api }) => {
    const res = await api.events.types();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(Array.isArray(body)).toBe(true);
    expect(body.every((s: unknown) => typeof s === 'string')).toBe(true);
  });

  test('GET /severities returns string array', async ({ api }) => {
    const res = await api.events.severities();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(Array.isArray(body)).toBe(true);
  });

  test('GET /api/events filters by severity, event type and search', async ({ api, mocks }) => {
    const { name, instanceId } = await seedArrHealthEvents(api, mocks);
    try {
      const all = await listEvents(api, { search: name });
      expect(all).toHaveLength(2);
      expect(all.map((event) => event.eventType).sort()).toEqual(['ArrRecovered', 'ArrUnreachable']);
      expect(all.every((event) => event.message.includes(name))).toBe(true);
      expect(Date.parse(all[0].timestamp)).toBeGreaterThanOrEqual(Date.parse(all[1].timestamp));

      const warnings = await listEvents(api, { search: name, severity: 'Warning' });
      expect(warnings).toHaveLength(1);
      expect(warnings[0]).toMatchObject({ eventType: 'ArrUnreachable', severity: 'Warning' });

      const infos = await listEvents(api, { search: name, severity: 'Information' });
      expect(infos).toHaveLength(1);
      expect(infos[0]).toMatchObject({ eventType: 'ArrRecovered', severity: 'Information' });

      const unreachable = await listEvents(api, { search: name, eventType: 'ArrUnreachable' });
      expect(unreachable).toHaveLength(1);
      expect(unreachable[0].severity).toBe('Warning');

      const recovered = await listEvents(api, { search: name, eventType: 'ArrRecovered' });
      expect(recovered).toHaveLength(1);
      expect(recovered[0].severity).toBe('Information');
    } finally {
      await api.arr.deleteInstance('radarr', instanceId);
    }
  });

  test('GET /api/events filters by date range', async ({ api, mocks }) => {
    const { name, instanceId } = await seedArrHealthEvents(api, mocks);
    try {
      const now = Date.now();
      const inRange = await listEvents(api, {
        search: name,
        fromDate: new Date(now - 60_000).toISOString(),
        toDate: new Date(now + 60_000).toISOString(),
      });
      expect(inRange).toHaveLength(2);

      const future = await listEvents(api, {
        search: name,
        fromDate: new Date(now + 60_000).toISOString(),
      });
      expect(future).toHaveLength(0);

      const past = await listEvents(api, {
        search: name,
        toDate: new Date(now - 60 * 60 * 1000).toISOString(),
      });
      expect(past).toHaveLength(0);
    } finally {
      await api.arr.deleteInstance('radarr', instanceId);
    }
  });

  test('GET unknown id returns 404', async ({ api }) => {
    const res = await api.events.get('00000000-0000-0000-0000-000000000000');
    expect([404, 400]).toContain(res.status);
  });

  test('GET /api/events requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.events.list();
    expect(res.status).toBe(401);
  });
});
