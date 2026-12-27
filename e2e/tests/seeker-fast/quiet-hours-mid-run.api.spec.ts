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

/** The app container runs on UTC, and TimeOnly takes seconds. */
function utcTime(epochMs: number): string {
  const date = new Date(epochMs);
  const hours = String(date.getUTCHours()).padStart(2, '0');
  const minutes = String(date.getUTCMinutes()).padStart(2, '0');
  const seconds = String(date.getUTCSeconds()).padStart(2, '0');
  return `${hours}:${minutes}:${seconds}`;
}

test.describe('Seeker: quiet hours beginning during a run', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('searches the first instance and stops the second once quiet hours start', async ({ api, mocks }) => {
    // The Seeker picks the order, so both instances are slow and either one can go first.
    // The first library arrives before quiet hours start, the second one after.
    const libraryDelayMs = 10_000;
    const quietAfterMs = 15_000;
    const cases = [
      { apiKey: 'e2e-quiet-a', movieId: 571, title: 'Quiet Hours Movie A' },
      { apiKey: 'e2e-quiet-b', movieId: 572, title: 'Quiet Hours Movie B' },
    ];

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stub(arrCommandTriggerStub(COMMAND_ID));

    const instances: Array<{ id: string; apiKey: string; movieId: number; title: string }> = [];
    for (const item of cases) {
      const movies = arrStubForApiKey(arrMoviesStub([{ id: item.movieId, title: item.title }]), item.apiKey);
      await mocks.arr.stubMany([
        { ...movies, response: { ...movies.response, fixedDelayMilliseconds: libraryDelayMs } },
        arrStubForApiKey(arrWantedStub('missing', [{ id: item.movieId }]), item.apiKey),
        arrStubForApiKey(arrWantedStub('cutoff', []), item.apiKey),
        arrStubForApiKey(arrQualityProfilesStub(), item.apiKey),
      ]);
      const id = await createRadarrInstance(api, { name: `E2E Radarr ${item.apiKey}`, apiKey: item.apiKey });
      instances.push({ ...item, id });
    }

    const startMs = Date.now() + quietAfterMs;
    await configureSeekerInstances(
      api,
      Object.fromEntries(instances.map((instance) => [instance.id, {}])),
      {
        useRoundRobin: false,
        quietHoursEnabled: true,
        quietHoursStart: utcTime(startMs),
        quietHoursEnd: utcTime(startMs + 60 * 60 * 1000),
      },
    );

    await triggerSeekerAndWait(api);

    const libraryReads = await mocks.arr.findRequests({ method: 'GET', urlPath: '/api/v3/movie' });
    const readKeys = libraryReads.map(requestApiKey);
    for (const { apiKey } of instances) {
      expect(readKeys, `${apiKey} was skipped before its library was read`).toContain(apiKey);
    }

    const commands = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
    expect(commands).toHaveLength(1);

    const searchedKey = requestApiKey(commands[0]);
    const searched = instances.find((instance) => instance.apiKey === searchedKey)!;
    const stopped = instances.find((instance) => instance.apiKey !== searchedKey)!;
    expect(commands[0].body ?? '').toContain(String(searched.movieId));

    const event = await waitForSearchEvent(api, searched.id, searched.title);
    expect(event.searchType).toBe('Proactive');
    expect(await listSearchEvents(api, stopped.id)).toHaveLength(0);
  });
});
