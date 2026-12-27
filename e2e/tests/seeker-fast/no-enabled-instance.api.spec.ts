import { test, expect, TEST_CONFIG } from '../fixtures/base';
import {
  applyArrDefaults,
  arrCommandTriggerStub,
  arrMoviesStub,
  arrQualityProfilesStub,
  arrWantedStub,
} from '../helpers/mocks/arr-stubs';
import {
  COMMAND_ID,
  configureSeekerInstances,
  createRadarrInstance,
  teardownSearchableInstances,
  triggerSeekerAndWait,
  waitForSearchEvent,
} from '../helpers/seeker-fast';
import { listSearchEvents } from '../helpers/seeker-live';

test.describe('Seeker: no enabled instance', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('finishes without searching when no instance is enabled, then searches once it is', async ({ api, mocks }) => {
    const title = 'Eligible Once Enabled';
    const apiKey = 'e2e-seeker-no-enabled';

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      arrCommandTriggerStub(COMMAND_ID),
      arrMoviesStub([{ id: 531, title }]),
      arrWantedStub('missing', [{ id: 531 }]),
      arrWantedStub('cutoff', []),
      arrQualityProfilesStub(),
    ]);

    const instanceId = await createRadarrInstance(api, {
      name: 'E2E Radarr seeker disabled',
      apiKey,
      enabled: false,
    });
    await configureSeekerInstances(api, { [instanceId]: {} });

    await triggerSeekerAndWait(api);

    const job = await (await api.jobs.get('Seeker')).json();
    expect(job.lastRunStatus).toBe('Completed');
    expect(job.lastRunError ?? null).toBeNull();
    expect(await listSearchEvents(api, instanceId)).toHaveLength(0);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(0);

    const enabled = await api.arr.updateInstance('radarr', instanceId, {
      name: 'E2E Radarr seeker disabled',
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey,
      version: 5,
      enabled: true,
    });
    expect(enabled.ok, `enable arr instance: ${enabled.status}`).toBe(true);

    await triggerSeekerAndWait(api);

    const event = await waitForSearchEvent(api, instanceId, title);
    expect(event.searchType).toBe('Proactive');
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(1);
  });
});
