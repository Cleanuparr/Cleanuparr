import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { ArrStubs } from '../helpers/mocks';

test.describe.serial('Seeker — config', () => {
  test('returns default seeker config', async ({ api }) => {
    const res = await api.seeker.getConfig();
    expect(res.status).toBe(200);

    const body = await res.json();
    expect(body).toHaveProperty('searchEnabled');
    expect(body).toHaveProperty('searchInterval');
    expect(body).toHaveProperty('proactiveSearchEnabled');
    expect(body).toHaveProperty('selectionStrategy');
    expect(body).toHaveProperty('useRoundRobin');
    expect(body).toHaveProperty('postReleaseGraceHours');
    expect(body).toHaveProperty('instances');
    expect(Array.isArray(body.instances)).toBe(true);

    expect(body).not.toHaveProperty('monitoredOnly');
    expect(body).not.toHaveProperty('useCutoff');
    expect(body).not.toHaveProperty('useCustomFormatScore');
  });

  test('lists Whisparr v2 and v3 instances', async ({ api, mocks }) => {
    await mocks.arr.stub(ArrStubs.arrHealthStub());

    const created: string[] = [];
    try {
      for (const version of [2, 3]) {
        const res = await api.arr.createInstance('whisparr', {
          name: `whisparr-v${version}-e2e`,
          url: TEST_CONFIG.mocks.arrUrl,
          apiKey: 'e2e-test-key',
          version,
          enabled: true,
        });
        expect(res.status).toBeLessThan(300);
        created.push((await res.json()).id);
      }

      const [v2Id, v3Id] = created;
      const config = await (await api.seeker.getConfig()).json();
      const listed = config.instances.map((i: { arrInstanceId: string }) => i.arrInstanceId);

      expect(listed).toContain(v2Id);
      expect(listed).toContain(v3Id);

      const versionOf = (id: string) =>
        config.instances.find((i: { arrInstanceId: string }) => i.arrInstanceId === id).instanceVersion;
      expect(versionOf(v2Id)).toBe(2);
      expect(versionOf(v3Id)).toBe(3);
    } finally {
      for (const id of created) {
        await api.arr.deleteInstance('whisparr', id);
      }
    }
  });

  test('lists a Lidarr instance', async ({ api, mocks }) => {
    await mocks.arr.stub(ArrStubs.arrHealthStub());

    const res = await api.arr.createInstance('lidarr', {
      name: 'lidarr-e2e',
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'e2e-test-key',
      version: 3,
      enabled: true,
    });
    expect(res.status).toBeLessThan(300);
    const id = (await res.json()).id;

    try {
      const config = await (await api.seeker.getConfig()).json();
      const listed = config.instances.map((i: { arrInstanceId: string }) => i.arrInstanceId);

      expect(listed).toContain(id);
    } finally {
      await api.arr.deleteInstance('lidarr', id);
    }
  });

  test('lists a Chaptarr instance', async ({ api, mocks }) => {
    await mocks.arr.stub(ArrStubs.arrHealthStub());

    const res = await api.arr.createInstance('chaptarr', {
      name: 'chaptarr-e2e',
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'e2e-test-key',
      version: 0.9,
      enabled: true,
    });
    expect(res.status).toBeLessThan(300);
    const id = (await res.json()).id;

    try {
      const config = await (await api.seeker.getConfig()).json();
      const listed = config.instances.map((i: { arrInstanceId: string }) => i.arrInstanceId);

      expect(listed).toContain(id);
    } finally {
      await api.arr.deleteInstance('chaptarr', id);
    }
  });

  test('lists a Sportarr instance', async ({ api, mocks }) => {
    await mocks.arr.stub(ArrStubs.arrHealthStub());

    const res = await api.arr.createInstance('sportarr', {
      name: 'sportarr-e2e',
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'e2e-test-key',
      version: 4,
      enabled: true,
    });
    expect(res.status).toBeLessThan(300);
    const id = (await res.json()).id;

    try {
      const config = await (await api.seeker.getConfig()).json();
      const listed = config.instances.map((i: { arrInstanceId: string }) => i.arrInstanceId);

      expect(listed).toContain(id);
    } finally {
      await api.arr.deleteInstance('sportarr', id);
    }
  });

  test('updates seeker config', async ({ api }) => {
    const current = await (await api.seeker.getConfig()).json();

    const updateRes = await api.seeker.updateConfig({
      ...current,
      searchEnabled: false,
      searchInterval: 5,
    });
    expect(updateRes.status).toBe(200);

    const updated = await (await api.seeker.getConfig()).json();
    expect(updated.searchEnabled).toBe(false);
    expect(updated.searchInterval).toBe(5);

    await api.seeker.updateConfig({
      ...updated,
      searchEnabled: current.searchEnabled,
      searchInterval: current.searchInterval,
    });
  });

  test('rejects invalid search interval (not a divisor of 60)', async ({ api }) => {
    const current = await (await api.seeker.getConfig()).json();
    const res = await api.seeker.updateConfig({ ...current, searchInterval: 7 });
    expect(res.status).toBe(400);
    expect((await res.json()).detail).toContain('Invalid search interval');

    const after = await (await api.seeker.getConfig()).json();
    expect(after.searchInterval).toBe(current.searchInterval);
    expect(after.searchEnabled).toBe(current.searchEnabled);
  });

  test('round-trips quiet hours', async ({ api }) => {
    const current = await (await api.seeker.getConfig()).json();
    expect(current).toHaveProperty('quietHoursEnabled');
    expect(current).toHaveProperty('quietHoursStart');
    expect(current).toHaveProperty('quietHoursEnd');

    const updateRes = await api.seeker.updateConfig({
      ...current,
      quietHoursEnabled: true,
      quietHoursStart: '22:30',
      quietHoursEnd: '06:15',
    });
    expect(updateRes.status).toBe(200);

    const updated = await (await api.seeker.getConfig()).json();
    expect(updated.quietHoursEnabled).toBe(true);
    expect(updated.quietHoursStart).toBe('22:30:00');
    expect(updated.quietHoursEnd).toBe('06:15:00');

    await api.seeker.updateConfig({
      ...updated,
      quietHoursEnabled: current.quietHoursEnabled,
      quietHoursStart: current.quietHoursStart,
      quietHoursEnd: current.quietHoursEnd,
    });
  });

  test('rejects quiet hours with equal start and end', async ({ api }) => {
    const current = await (await api.seeker.getConfig()).json();
    const res = await api.seeker.updateConfig({
      ...current,
      searchEnabled: true,
      proactiveSearchEnabled: true,
      quietHoursEnabled: true,
      quietHoursStart: '08:00',
      quietHoursEnd: '08:00',
    });
    expect(res.status).toBe(400);
  });

  test('returns search stats summary with zero counts initially', async ({ api }) => {
    const res = await api.seeker.getSearchStatsSummary();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(body).toMatchObject({
      totalSearchesAllTime: 0,
      searchesLast7Days: 0,
      searchesLast30Days: 0,
      uniqueItemsSearched: 0,
      pendingReplacementSearches: 0,
      enabledInstances: 0,
      perInstanceStats: [],
    });
  });

  test('returns empty CF scores list initially', async ({ api }) => {
    const res = await api.seeker.listCustomFormatScores();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(body.items).toEqual([]);
    expect(body.totalCount).toBe(0);
  });

  test('returns CF score stats with zero values initially', async ({ api }) => {
    const res = await api.seeker.getCustomFormatScoreStats();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(body).toMatchObject({
      totalTracked: 0,
      belowCutoff: 0,
      atOrAboveCutoff: 0,
      monitored: 0,
      unmonitored: 0,
      recentUpgrades: 0,
      perInstanceStats: [],
    });
  });
});
