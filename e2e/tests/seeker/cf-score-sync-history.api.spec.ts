import { test, expect, TEST_CONFIG } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import type { Mapping, MockServers } from '../helpers/mocks';

interface CfScoreItem {
  id: string;
  arrInstanceId: string;
  externalItemId: number;
  episodeId: number;
  itemType: string;
  title: string;
  fileId: number;
  currentScore: number;
  cutoffScore: number;
  qualityProfileName: string;
  isBelowCutoff: boolean;
  isMonitored: boolean;
  lastSyncedAt: string;
  lastUpgradedAt: string | null;
}

interface CfUpgradeItem {
  arrInstanceId: string;
  externalItemId: number;
  episodeId: number;
  itemType: string;
  title: string;
  previousScore: number;
  newScore: number;
  cutoffScore: number;
  upgradedAt: string;
}

interface CfHistoryEntry {
  score: number;
  cutoffScore: number;
  recordedAt: string;
}

interface CfInstanceStat {
  instanceId: string;
  totalTracked: number;
  belowCutoff: number;
  atOrAboveCutoff: number;
  monitored: number;
  unmonitored: number;
  recentUpgrades: number;
}

interface CfStats {
  totalTracked: number;
  belowCutoff: number;
  atOrAboveCutoff: number;
  monitored: number;
  unmonitored: number;
  recentUpgrades: number;
  perInstanceStats: CfInstanceStat[];
}

const PROFILE_NAME = 'E2E CF Profile';
const CUTOFF_SCORE = 100;

async function stageLibrary(mocks: MockServers, score: number | null, movies: Array<{ id: number; title: string }>): Promise<void> {
  await mocks.arr.resetMappings();
  const mappings: Mapping[] = [
    {
      request: { method: 'GET', urlPath: '/api/v3/qualityprofile' },
      response: {
        status: 200,
        jsonBody: [{ id: 7, name: PROFILE_NAME, upgradeAllowed: true, cutoffFormatScore: CUTOFF_SCORE }],
      },
    },
    {
      request: { method: 'GET', urlPath: '/api/v3/movie' },
      response: {
        status: 200,
        jsonBody: movies.map((movie) => ({
          ...movie,
          monitored: true,
          hasFile: true,
          movieFile: { id: 9001 },
          qualityProfileId: 7,
          tags: [],
          status: 'released',
        })),
      },
    },
  ];
  if (score !== null) {
    mappings.push({
      request: { method: 'GET', urlPath: '/api/v3/moviefile' },
      response: { status: 200, jsonBody: [{ id: 9001, customFormatScore: score }] },
    });
  }
  await mocks.arr.stubMany(mappings);
}

async function listScores(api: CleanuparrApi, instanceId: string): Promise<CfScoreItem[]> {
  const body = await (await api.seeker.listCustomFormatScores({ instanceId })).json();
  return (body.items ?? []) as CfScoreItem[];
}

async function listUpgrades(api: CleanuparrApi, instanceId: string): Promise<CfUpgradeItem[]> {
  const body = await (await api.seeker.listCustomFormatScoreUpgrades()).json();
  return ((body.items ?? []) as CfUpgradeItem[]).filter((item) => item.arrInstanceId === instanceId);
}

async function historyEntries(api: CleanuparrApi, instanceId: string, itemId: string): Promise<CfHistoryEntry[]> {
  const body = await (await api.seeker.getCustomFormatScoreHistory(instanceId, itemId)).json();
  return (body.entries ?? []) as CfHistoryEntry[];
}

async function cfStats(api: CleanuparrApi): Promise<CfStats> {
  return (await (await api.seeker.getCustomFormatScoreStats()).json()) as CfStats;
}

test.describe('Seeker: custom format score sync history', () => {
  test('records initial and upgraded scores, then removes an item that left the library', async ({ api, mocks }) => {
    test.setTimeout(120_000);

    const baseline = await (await api.seeker.getConfig()).json();
    const created = await api.arr.createInstance('radarr', {
      name: `cf-sync-history-${Date.now()}`,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey: 'cf-sync-history-key',
      version: 5,
      enabled: true,
      });
    expect(created.status).toBeLessThan(300);
    const instanceId = (await created.json()).id as string;

    try {
      const current = await (await api.seeker.getConfig()).json();
      const instances = current.instances.map((instance: { arrInstanceId: string }) =>
        instance.arrInstanceId === instanceId
          ? {
              ...instance,
              enabled: true,
              monitoredOnly: true,
              recentGrabWindowHours: 0,
              useCustomFormatScore: true,
              minCycleTimeDays: 0,
            }
          : instance,
      );
      const updated = await api.seeker.updateConfig({
        ...current,
        proactiveSearchEnabled: false,
        instances,
      });
      expect(updated.ok, `seeker config update: ${updated.status}`).toBe(true);

      const token = await loginAndGetToken();

      await stageLibrary(mocks, 10, [{ id: 801, title: 'E2E CF Movie' }]);
      await runJob(token, 'CustomFormatScoreSyncer');

      const initialItems = await listScores(api, instanceId);
      expect(initialItems).toHaveLength(1);
      expect(initialItems[0]).toMatchObject({
        arrInstanceId: instanceId,
        externalItemId: 801,
        episodeId: 0,
        itemType: 'Radarr',
        title: 'E2E CF Movie',
        fileId: 9001,
        currentScore: 10,
        cutoffScore: CUTOFF_SCORE,
        qualityProfileName: PROFILE_NAME,
        isBelowCutoff: true,
        isMonitored: true,
        lastUpgradedAt: null,
      });
      expect(initialItems[0].lastSyncedAt).toBeTruthy();

      const initialHistory = await historyEntries(api, instanceId, '801');
      expect(initialHistory).toHaveLength(1);
      expect(initialHistory[0]).toMatchObject({ score: 10, cutoffScore: CUTOFF_SCORE });
      expect(initialHistory[0].recordedAt).toBeTruthy();
      expect(await listUpgrades(api, instanceId)).toHaveLength(0);

      const initialStats = await cfStats(api);
      expect(initialStats.perInstanceStats.find((stat) => stat.instanceId === instanceId)).toMatchObject({
        totalTracked: 1,
        belowCutoff: 1,
        atOrAboveCutoff: 0,
        monitored: 1,
        unmonitored: 0,
        recentUpgrades: 0,
      });
      const initialInstances = await (await api.seeker.listCustomFormatScoreInstances()).json();
      expect(
        initialInstances.instances.find((instance: { id: string }) => instance.id === instanceId),
      ).toMatchObject({ itemType: 'Radarr', qualityProfiles: [PROFILE_NAME] });

      await new Promise((resolve) => setTimeout(resolve, 50));
      await stageLibrary(mocks, 150, [{ id: 801, title: 'E2E CF Movie' }]);
      await runJob(token, 'CustomFormatScoreSyncer');

      const raisedItems = await listScores(api, instanceId);
      expect(raisedItems).toHaveLength(1);
      expect(raisedItems[0]).toMatchObject({
        currentScore: 150,
        cutoffScore: CUTOFF_SCORE,
        isBelowCutoff: false,
      });
      expect(raisedItems[0].lastUpgradedAt).toBeTruthy();

      const raisedHistory = await historyEntries(api, instanceId, '801');
      expect(raisedHistory).toHaveLength(2);
      expect(raisedHistory[0].score).toBe(150);
      expect(raisedHistory[1].score).toBe(10);
      expect(Date.parse(raisedHistory[0].recordedAt)).toBeGreaterThan(Date.parse(raisedHistory[1].recordedAt));

      const upgrades = await listUpgrades(api, instanceId);
      expect(upgrades).toHaveLength(1);
      expect(upgrades[0]).toMatchObject({
        externalItemId: 801,
        episodeId: 0,
        itemType: 'Radarr',
        title: 'E2E CF Movie',
        previousScore: 10,
        newScore: 150,
        cutoffScore: CUTOFF_SCORE,
      });
      expect(upgrades[0].upgradedAt).toBeTruthy();

      const hugePage = { page: '2147483647', pageSize: '50' };
      const hugeScores = await (await api.seeker.listCustomFormatScores({ instanceId, ...hugePage })).json();
      expect(hugeScores).toMatchObject({ items: [], totalCount: 1 });
      const hugeUpgrades = await (await api.seeker.listCustomFormatScoreUpgrades({ instanceId, ...hugePage })).json();
      expect(hugeUpgrades).toMatchObject({ items: [], totalCount: 1 });

      const raisedStats = await cfStats(api);
      expect(raisedStats.perInstanceStats.find((stat) => stat.instanceId === instanceId)).toMatchObject({
        totalTracked: 1,
        belowCutoff: 0,
        atOrAboveCutoff: 1,
        recentUpgrades: 1,
      });

      await new Promise((resolve) => setTimeout(resolve, 50));
      await stageLibrary(mocks, null, []);
      await runJob(token, 'CustomFormatScoreSyncer');

      expect(await listScores(api, instanceId)).toHaveLength(0);
      expect(await historyEntries(api, instanceId, '801')).toHaveLength(0);
      expect(await listUpgrades(api, instanceId)).toHaveLength(0);

      const removedStats = await cfStats(api);
      expect(removedStats.perInstanceStats.find((stat) => stat.instanceId === instanceId)).toBeUndefined();
      const removedInstances = await (await api.seeker.listCustomFormatScoreInstances()).json();
      expect(
        removedInstances.instances.some((instance: { id: string }) => instance.id === instanceId),
      ).toBe(false);
    } finally {
      await api.arr.deleteInstance('radarr', instanceId);
      const restore = await api.seeker.updateConfig(baseline);
      expect(restore.ok).toBe(true);
    }
  });
});
