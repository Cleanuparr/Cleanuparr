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
  configureSeekerInstances,
  createRadarrInstance,
  requestApiKey,
  teardownSearchableInstances,
  triggerSeekerAndWait,
  waitForSearchEvent,
} from '../helpers/seeker-fast';
import { listSearchEvents } from '../helpers/seeker-live';

test.describe('Seeker: unsupported arr version', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('skips the unsupported arr without a search and searches the supported instance', async ({ api, mocks }) => {
    const unsupportedKey = 'e2e-unsupported-v4';
    const supportedKey = 'e2e-supported-v5';
    const title = 'Supported Version Movie';
    const wantedMissing = arrWantedStub('missing', [{ id: 541 }]);

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      arrCommandTriggerStub(COMMAND_ID),
      arrMoviesStub([{ id: 541, title }]),
      wantedMissing,
      arrWantedStub('cutoff', []),
      arrQualityProfilesStub(),
      {
        ...wantedMissing,
        request: {
          ...wantedMissing.request,
          headers: { 'X-Api-Key': { equalTo: unsupportedKey } },
        },
        response: { status: 404, jsonBody: { message: 'Not Found' } },
        priority: 1,
      },
    ]);

    const unsupportedId = await createRadarrInstance(api, {
      name: 'E2E Radarr unsupported version',
      apiKey: unsupportedKey,
      version: 4,
    });
    const supportedId = await createRadarrInstance(api, {
      name: 'E2E Radarr supported version',
      apiKey: supportedKey,
      version: 5,
    });
    await configureSeekerInstances(api, { [unsupportedId]: {}, [supportedId]: {} }, { useRoundRobin: false });

    await triggerSeekerAndWait(api);

    const event = await waitForSearchEvent(api, supportedId, title);
    expect(event.searchReason).toBe('Missing');
    expect(await listSearchEvents(api, unsupportedId)).toHaveLength(0);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(1);

    const wantedReads = await mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/wanted/missing' });
    expect(wantedReads.some((request) => requestApiKey(request) === unsupportedKey)).toBe(true);
  });
});
