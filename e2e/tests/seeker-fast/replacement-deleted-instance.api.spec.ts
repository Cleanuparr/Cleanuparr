import { test, expect } from '../fixtures/base';
import { loginAndGetToken, runJob } from '../helpers/app-api';
import { applyArrDefaults, arrCommandTriggerStub } from '../helpers/mocks/arr-stubs';
import {
  COMMAND_ID,
  arrQueueDeleteStubFor,
  configureQueueCleanerForRemoval,
  configureSeekerInstances,
  createRadarrInstance,
  importFailedQueueStub,
  pendingReplacementSearches,
  requestApiKey,
  runQueueCleanerRemoval,
  teardownSearchableInstances,
  triggerSeekerAndWait,
  waitForPendingReplacementSearches,
  waitForSearchEvent,
} from '../helpers/seeker-fast';
import { listSearchEvents } from '../helpers/seeker-live';

test.describe('Seeker: replacement search for a deleted instance', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('drops the deleted instance entry and searches the next queued replacement', async ({ api, mocks }) => {
    test.setTimeout(60_000);

    const token = await loginAndGetToken();
    const deletedKey = 'e2e-replacement-deleted';
    const healthyKey = 'e2e-replacement-healthy';
    const deletedRecord = {
      id: 7101,
      title: 'Replacement On Deleted Instance',
      downloadId: 'e2e-replacement-deleted-1',
      movieId: 501,
    };
    const healthyRecord = {
      id: 7102,
      title: 'Replacement On Healthy Instance',
      downloadId: 'e2e-replacement-healthy-1',
      movieId: 502,
    };

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stub(arrCommandTriggerStub(COMMAND_ID));
    await configureQueueCleanerForRemoval(api);

    const deletedInstanceId = await createRadarrInstance(api, {
      name: 'E2E Radarr deleted replacement',
      apiKey: deletedKey,
    });
    await configureSeekerInstances(api, { [deletedInstanceId]: {} }, { proactiveSearchEnabled: false });
    await mocks.arr.stub(importFailedQueueStub(deletedKey, deletedRecord));
    await mocks.arr.stub(arrQueueDeleteStubFor(deletedRecord.id, 6_000));

    await runJob(token, 'QueueCleaner');
    await runJob(token, 'QueueCleaner');

    const queueReads = async (): Promise<number> => {
      const requests = await mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/queue' });
      return requests.filter((request) => requestApiKey(request) === deletedKey).length;
    };

    const beforeThirdRun = await queueReads();
    const triggered = await api.jobs.trigger('QueueCleaner');
    expect(triggered.status).toBeLessThan(300);
    await expect.poll(queueReads, { timeout: 20_000 }).toBeGreaterThan(beforeThirdRun);

    // Deleting an instance purges its queued searches, so the delete lands while the removal still waits on the delayed queue delete.
    const deleted = await api.arr.deleteInstance('radarr', deletedInstanceId);
    expect(deleted.status).toBe(204);
    await waitForPendingReplacementSearches(api, 1);

    const healthyInstanceId = await createRadarrInstance(api, {
      name: 'E2E Radarr healthy replacement',
      apiKey: healthyKey,
    });
    await configureSeekerInstances(api, { [healthyInstanceId]: {} }, { proactiveSearchEnabled: false });
    await mocks.arr.stub(importFailedQueueStub(healthyKey, healthyRecord));
    await mocks.arr.stub(arrQueueDeleteStubFor(healthyRecord.id));

    await runQueueCleanerRemoval(api, token);

    await triggerSeekerAndWait(api);

    expect(await pendingReplacementSearches(api)).toBe(1);
    expect(await listSearchEvents(api, deletedInstanceId)).toHaveLength(0);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(0);

    await triggerSeekerAndWait(api);

    expect(await pendingReplacementSearches(api)).toBe(0);
    const event = await waitForSearchEvent(api, healthyInstanceId, healthyRecord.title);
    expect(event.searchType).toBe('Replacement');
    expect(event.searchReason).toBe('Replacement');
    expect(event.itemTitle).toBe(healthyRecord.title);

    const commands = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
    expect(commands).toHaveLength(1);
    expect(commands[0].body ?? '').toContain(String(healthyRecord.movieId));
  });
});
