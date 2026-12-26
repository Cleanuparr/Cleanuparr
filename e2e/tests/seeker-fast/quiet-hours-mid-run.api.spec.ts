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

  test('searches the first instance and stops the delayed one once quiet hours start', async ({ api, mocks }) => {
    const controlKey = 'e2e-quiet-control';
    const delayedKey = 'e2e-quiet-delayed';
    const controlTitle = 'Before Quiet Hours';
    const delayedTitle = 'After Quiet Hours Begin';
    const delayedMovies = {
      ...arrStubForApiKey(arrMoviesStub([{ id: 572, title: delayedTitle }]), delayedKey),
    };
    delayedMovies.response = {
      ...delayedMovies.response,
      fixedDelayMilliseconds: 14_000,
    };

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      arrCommandTriggerStub(COMMAND_ID),
      arrStubForApiKey(arrMoviesStub([{ id: 571, title: controlTitle }]), controlKey),
      arrStubForApiKey(arrWantedStub('missing', [{ id: 571 }]), controlKey),
      arrStubForApiKey(arrWantedStub('cutoff', []), controlKey),
      arrStubForApiKey(arrQualityProfilesStub(), controlKey),
      delayedMovies,
      arrStubForApiKey(arrWantedStub('missing', [{ id: 572 }]), delayedKey),
      arrStubForApiKey(arrWantedStub('cutoff', []), delayedKey),
      arrStubForApiKey(arrQualityProfilesStub(), delayedKey),
    ]);

    const controlId = await createRadarrInstance(api, {
      name: 'E2E Radarr quiet control',
      apiKey: controlKey,
    });
    const delayedId = await createRadarrInstance(api, {
      name: 'E2E Radarr quiet delayed',
      apiKey: delayedKey,
    });

    const startMs = Date.now() + 10_000;
    await configureSeekerInstances(
      api,
      { [controlId]: {}, [delayedId]: {} },
      {
        useRoundRobin: false,
        quietHoursEnabled: true,
        quietHoursStart: utcTime(startMs),
        quietHoursEnd: utcTime(startMs + 60 * 60 * 1000),
      },
    );

    await triggerSeekerAndWait(api);

    const event = await waitForSearchEvent(api, controlId, controlTitle);
    expect(event.searchType).toBe('Proactive');
    expect(await listSearchEvents(api, delayedId)).toHaveLength(0);

    const commands = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
    expect(commands).toHaveLength(1);
    expect(commands[0].body ?? '').toContain('571');
  });
});
