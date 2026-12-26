import { test, expect } from '../fixtures/base';
import { loginAndGetToken } from '../helpers/app-api';
import {
  applyArrDefaults,
  arrCommandTriggerStub,
  arrMoviesStub,
  arrQualityProfilesStub,
  arrWantedStub,
} from '../helpers/mocks/arr-stubs';
import {
  COMMAND_ID,
  arrQueueDeleteStubFor,
  configureQueueCleanerForRemoval,
  configureSeekerInstances,
  createRadarrInstance,
  importFailedQueueStub,
  runQueueCleanerRemoval,
  teardownSearchableInstances,
  triggerSeekerAndWait,
  waitForSearchEvent,
} from '../helpers/seeker-fast';
import { listSearchEvents } from '../helpers/seeker-live';

test.describe('Seeker: proactive search disabled', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('skips the eligible item but still runs a queued replacement search', async ({ api, mocks }) => {
    const token = await loginAndGetToken();
    const apiKey = 'e2e-proactive-disabled';
    const movieTitle = 'Proactive Disabled Candidate';
    const record = {
      id: 7201,
      title: 'Replacement While Proactive Disabled',
      downloadId: 'e2e-proactive-disabled-1',
      movieId: 503,
    };

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      arrCommandTriggerStub(COMMAND_ID),
      arrMoviesStub([{ id: 511, title: movieTitle }]),
      arrWantedStub('missing', [{ id: 511 }]),
      arrWantedStub('cutoff', []),
      arrQualityProfilesStub(),
      importFailedQueueStub(apiKey, record),
      arrQueueDeleteStubFor(record.id),
    ]);

    const instanceId = await createRadarrInstance(api, {
      name: 'E2E Radarr proactive disabled',
      apiKey,
    });
    await configureSeekerInstances(api, { [instanceId]: {} }, { proactiveSearchEnabled: false });
    await configureQueueCleanerForRemoval(api);
    await runQueueCleanerRemoval(api, token);

    await triggerSeekerAndWait(api);

    const replacement = await waitForSearchEvent(api, instanceId, record.title);
    expect(replacement.searchType).toBe('Replacement');

    await triggerSeekerAndWait(api);

    const events = await listSearchEvents(api, instanceId);
    expect(events.some((event) => event.itemTitle === movieTitle)).toBe(false);

    const commands = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
    expect(commands).toHaveLength(1);
    expect(commands[0].body ?? '').toContain(String(record.movieId));
  });
});
