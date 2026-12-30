import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { loginAndGetToken } from '../helpers/app-api';
import { applyArrDefaults, arrCommandTriggerStub } from '../helpers/mocks/arr-stubs';
import {
  COMMAND_ID,
  arrQueueDeleteStubFor,
  configureQueueCleanerForRemoval,
  configureSeekerInstances,
  createRadarrInstance,
  importFailedQueueStub,
  pendingReplacementSearches,
  runQueueCleanerRemoval,
  teardownSearchableInstances,
  triggerSeekerAndWait,
} from '../helpers/seeker-fast';
import { listSearchEvents } from '../helpers/seeker-live';

test.describe('Seeker: replacement search for a disabled instance', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('drops the queue entry without searching when the arr instance is disabled', async ({ api, mocks }) => {
    const token = await loginAndGetToken();
    const apiKey = 'e2e-replacement-disabled';
    const instanceName = 'E2E Radarr disabled replacement';
    const record = {
      id: 7201,
      title: 'Replacement On Disabled Instance',
      downloadId: 'e2e-replacement-disabled-1',
      movieId: 503,
    };

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      arrCommandTriggerStub(COMMAND_ID),
      importFailedQueueStub(apiKey, record),
      arrQueueDeleteStubFor(record.id),
    ]);

    const instanceId = await createRadarrInstance(api, {
      name: instanceName,
      apiKey,
    });
    await configureSeekerInstances(api, { [instanceId]: {} }, { proactiveSearchEnabled: false });
    await configureQueueCleanerForRemoval(api);
    await runQueueCleanerRemoval(api, token);

    expect(await pendingReplacementSearches(api)).toBe(1);

    const disabled = await api.arr.updateInstance('radarr', instanceId, {
      name: instanceName,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey,
      version: 5,
      enabled: false,
    });
    expect(disabled.ok, `disable arr instance: ${disabled.status}`).toBe(true);

    await triggerSeekerAndWait(api);

    await expect.poll(() => pendingReplacementSearches(api), { timeout: 30_000 }).toBe(0);
    expect(await listSearchEvents(api, instanceId)).toHaveLength(0);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(0);

    const restored = await api.arr.updateInstance('radarr', instanceId, {
      name: instanceName,
      url: TEST_CONFIG.mocks.arrUrl,
      apiKey,
      version: 5,
      enabled: true,
    });
    expect(restored.ok, `enable arr instance: ${restored.status}`).toBe(true);
  });
});
