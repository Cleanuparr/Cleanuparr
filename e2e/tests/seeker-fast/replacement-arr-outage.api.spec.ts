import { test, expect } from '../fixtures/base';
import { loginAndGetToken } from '../helpers/app-api';
import type { CleanuparrApi } from '../helpers/api';
import { applyArrDefaults, arrCommandTriggerStub } from '../helpers/mocks/arr-stubs';
import type { Mapping, MockServers } from '../helpers/mocks/wiremock-client';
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
  waitForSearchEvent,
  type RemovableQueueRecord,
} from '../helpers/seeker-fast';
import { listSearchEvents } from '../helpers/seeker-live';

test.describe('Seeker: replacement search when the arr rejects the command', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  async function arrangeQueuedReplacement(
    api: CleanuparrApi,
    mocks: MockServers,
    token: string,
    instanceName: string,
    apiKey: string,
    record: RemovableQueueRecord,
    commandStubs: Mapping[],
  ): Promise<string> {
    await applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      importFailedQueueStub(apiKey, record),
      arrQueueDeleteStubFor(record.id),
      ...commandStubs,
    ]);

    const instanceId = await createRadarrInstance(api, {
      name: instanceName,
      apiKey,
    });
    await configureSeekerInstances(api, { [instanceId]: {} }, { proactiveSearchEnabled: false });
    await configureQueueCleanerForRemoval(api);
    await runQueueCleanerRemoval(api, token);

    expect(await pendingReplacementSearches(api)).toBe(1);
    return instanceId;
  }

  test('keeps the queued search through a 503 and sends it on a later run', async ({ api, mocks }) => {
    const token = await loginAndGetToken();
    const apiKey = 'e2e-replacement-outage';
    const record = {
      id: 7301,
      title: 'Outage Replacement Movie',
      downloadId: 'e2e-replacement-outage-1',
      movieId: 801,
    };
    const scenario = 'replacement-command-outage';
    const generalConfig = await api.general.getJsonConfig();

    try {
      // Retries would turn one Seeker run into several attempts and skip the failure.
      await api.general.patch({ httpMaxRetries: 0 });

      const instanceId = await arrangeQueuedReplacement(
        api,
        mocks,
        token,
        'E2E Radarr replacement outage',
        apiKey,
        record,
        [
          {
            request: { method: 'POST', urlPath: '/api/v3/command' },
            response: { status: 503, jsonBody: { message: 'unavailable' } },
            scenarioName: scenario,
            requiredScenarioState: 'Started',
            newScenarioState: 'accepted',
            priority: 1,
          },
          {
            ...arrCommandTriggerStub(COMMAND_ID),
            scenarioName: scenario,
            requiredScenarioState: 'accepted',
            priority: 1,
          },
        ],
      );

      await triggerSeekerAndWait(api);

      expect(await pendingReplacementSearches(api)).toBe(1);
      expect(await listSearchEvents(api, instanceId)).toHaveLength(0);
      expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(1);

      await triggerSeekerAndWait(api);

      await expect.poll(() => pendingReplacementSearches(api), { timeout: 30_000 }).toBe(0);
      await waitForSearchEvent(api, instanceId, record.title);
      const commands = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
      expect(commands).toHaveLength(2);
      expect(commands.every((command) => (command.body ?? '').includes(String(record.movieId)))).toBe(true);
    } finally {
      await api.general.patch(generalConfig);
    }
  });

  test('drops the queued search when the arr answers 401', async ({ api, mocks }) => {
    const token = await loginAndGetToken();
    const apiKey = 'e2e-replacement-unauthorized';
    const record = {
      id: 7302,
      title: 'Unauthorized Replacement Movie',
      downloadId: 'e2e-replacement-unauthorized-1',
      movieId: 802,
    };
    const generalConfig = await api.general.getJsonConfig();

    try {
      await api.general.patch({ httpMaxRetries: 0 });

      const instanceId = await arrangeQueuedReplacement(
        api,
        mocks,
        token,
        'E2E Radarr replacement unauthorized',
        apiKey,
        record,
        [
          {
            request: { method: 'POST', urlPath: '/api/v3/command' },
            response: { status: 401, jsonBody: { message: 'Unauthorized' } },
            priority: 1,
          },
        ],
      );

      await triggerSeekerAndWait(api);

      await expect.poll(() => pendingReplacementSearches(api), { timeout: 30_000 }).toBe(0);
      expect(await listSearchEvents(api, instanceId)).toHaveLength(0);
      expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(1);
    } finally {
      await api.general.patch(generalConfig);
    }
  });
});
