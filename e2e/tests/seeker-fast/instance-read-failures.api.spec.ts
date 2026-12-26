import { test, expect } from '../fixtures/base';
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
  requestApiKey,
  teardownSearchableInstances,
  triggerSeekerAndWait,
  waitForSearchEvent,
} from '../helpers/seeker-fast';
import { listSearchEvents } from '../helpers/seeker-live';

test.describe('Seeker: instance read failures', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  function sharedSearchStubs(movieId: number, title: string) {
    return [
      arrMoviesStub([{ id: movieId, title }]),
      arrWantedStub('missing', [{ id: movieId }]),
      arrWantedStub('cutoff', []),
      arrQualityProfilesStub(),
      arrCommandTriggerStub(COMMAND_ID),
    ];
  }

  test('skips an instance whose queue read fails and searches the healthy instance', async ({ api, mocks }) => {
    const failingKey = 'e2e-queue-failure';
    const healthyKey = 'e2e-queue-healthy';
    const title = 'Healthy Queue Movie';

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      ...sharedSearchStubs(521, title),
      {
        request: {
          method: 'GET',
          urlPath: '/api/v3/queue',
          headers: { 'X-Api-Key': { equalTo: failingKey } },
        },
        response: { status: 500, jsonBody: { message: 'queue read failed' } },
        priority: 1,
      },
    ]);

    const failingId = await createRadarrInstance(api, {
      name: 'E2E Radarr failing queue',
      apiKey: failingKey,
    });
    const healthyId = await createRadarrInstance(api, {
      name: 'E2E Radarr healthy queue',
      apiKey: healthyKey,
    });
    await configureSeekerInstances(api, { [failingId]: {}, [healthyId]: {} }, { useRoundRobin: false });

    await triggerSeekerAndWait(api);

    const event = await waitForSearchEvent(api, healthyId, title);
    expect(event.searchReason).toBe('Missing');
    expect(await listSearchEvents(api, failingId)).toHaveLength(0);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(1);

    const queueReads = await mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/queue' });
    expect(queueReads.some((request) => requestApiKey(request) === failingKey)).toBe(true);
  });

  test('skips an instance whose grab-history read fails and searches the healthy instance', async ({ api, mocks }) => {
    const failingKey = 'e2e-history-failure';
    const healthyKey = 'e2e-history-healthy';
    const title = 'Healthy History Movie';

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      ...sharedSearchStubs(522, title),
      {
        request: {
          method: 'GET',
          urlPath: '/api/v3/history/since',
          headers: { 'X-Api-Key': { equalTo: failingKey } },
        },
        response: { status: 500, jsonBody: { message: 'history read failed' } },
        priority: 1,
      },
      arrStubForApiKey(
        {
          request: { method: 'GET', urlPath: '/api/v3/history/since' },
          response: { status: 200, jsonBody: [] },
        },
        healthyKey,
      ),
    ]);

    const failingId = await createRadarrInstance(api, {
      name: 'E2E Radarr failing history',
      apiKey: failingKey,
    });
    const healthyId = await createRadarrInstance(api, {
      name: 'E2E Radarr healthy history',
      apiKey: healthyKey,
    });
    await configureSeekerInstances(
      api,
      {
        [failingId]: { recentGrabWindowHours: 24 },
        [healthyId]: { recentGrabWindowHours: 24 },
      },
      { useRoundRobin: false },
    );

    await triggerSeekerAndWait(api);

    const event = await waitForSearchEvent(api, healthyId, title);
    expect(event.searchReason).toBe('Missing');
    expect(await listSearchEvents(api, failingId)).toHaveLength(0);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(1);

    const historyReads = await mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/history/since' });
    expect(historyReads.some((request) => requestApiKey(request) === failingKey)).toBe(true);
  });
});
