import { test, expect } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import {
  applyArrDefaults,
  arrCommandTriggerStub,
  arrMoviesStub,
  arrQualityProfilesStub,
  arrWantedStub,
} from '../helpers/mocks/arr-stubs';
import {
  COMMAND_ID,
  arrStubForApiKey,
  configureSeekerInstances,
  createRadarrInstance,
  teardownSearchableInstances,
  triggerSeekerAndWait,
  waitForSearchEvent,
} from '../helpers/seeker-fast';

interface InstanceSearchStat {
  itemsTracked: number;
  totalSearchCount: number;
}

async function instanceStats(api: CleanuparrApi, instanceId: string): Promise<InstanceSearchStat | undefined> {
  const body = (await (await api.seeker.getSearchStatsSummary()).json()) as {
    perInstanceStats: Array<InstanceSearchStat & { instanceId: string }>;
  };
  return body.perInstanceStats.find((stat) => stat.instanceId === instanceId);
}

test.describe('Seeker: stale search history cleanup', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('removes history for an item no longer in the library while searching the current one', async ({ api, mocks }) => {
    const apiKey = 'e2e-stale-history';
    const staleTitle = 'Stale History Item';
    const freshTitle = 'Fresh History Item';

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      arrCommandTriggerStub(COMMAND_ID),
      arrStubForApiKey(arrMoviesStub([{ id: 581, title: staleTitle }]), apiKey, 5),
      arrStubForApiKey(arrWantedStub('missing', [{ id: 581 }]), apiKey, 5),
      arrStubForApiKey(arrWantedStub('cutoff', []), apiKey, 5),
      arrStubForApiKey(arrQualityProfilesStub(), apiKey, 5),
    ]);

    const instanceId = await createRadarrInstance(api, {
      name: 'E2E Radarr stale history',
      apiKey,
    });
    await configureSeekerInstances(api, { [instanceId]: {} });

    await triggerSeekerAndWait(api);
    await waitForSearchEvent(api, instanceId, staleTitle);
    expect((await instanceStats(api, instanceId))?.itemsTracked).toBe(1);

    await mocks.arr.stubMany([
      arrStubForApiKey(arrMoviesStub([{ id: 582, title: freshTitle }]), apiKey),
      arrStubForApiKey(arrWantedStub('missing', [{ id: 582 }]), apiKey),
    ]);

    await triggerSeekerAndWait(api);
    await waitForSearchEvent(api, instanceId, freshTitle);

    const stats = await instanceStats(api, instanceId);
    expect(stats?.itemsTracked).toBe(1);
    expect(stats?.totalSearchCount).toBe(1);
  });
});
