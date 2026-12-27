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

test.describe('Seeker: post release grace', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('skips an item released inside the grace window and searches one released before it', async ({ api, mocks }) => {
    const graceKey = 'e2e-release-grace-inside';
    const releasedKey = 'e2e-release-grace-before';
    const insideTitle = 'Released Inside Grace';
    const beforeTitle = 'Released Before Grace';
    const now = Date.now();
    const insideDate = new Date(now - 60 * 60 * 1000).toISOString();
    const beforeDate = new Date(now - 48 * 60 * 60 * 1000).toISOString();

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      arrCommandTriggerStub(COMMAND_ID),
      arrStubForApiKey(
        arrMoviesStub([{ id: 561, title: insideTitle, status: 'released', digitalRelease: insideDate }]),
        graceKey,
      ),
      arrStubForApiKey(arrWantedStub('missing', [{ id: 561 }]), graceKey),
      arrStubForApiKey(arrWantedStub('cutoff', []), graceKey),
      arrStubForApiKey(arrQualityProfilesStub(), graceKey),
      arrStubForApiKey(
        arrMoviesStub([{ id: 562, title: beforeTitle, status: 'released', digitalRelease: beforeDate }]),
        releasedKey,
      ),
      arrStubForApiKey(arrWantedStub('missing', [{ id: 562 }]), releasedKey),
      arrStubForApiKey(arrWantedStub('cutoff', []), releasedKey),
      arrStubForApiKey(arrQualityProfilesStub(), releasedKey),
    ]);

    const graceId = await createRadarrInstance(api, {
      name: 'E2E Radarr release grace inside',
      apiKey: graceKey,
    });
    const releasedId = await createRadarrInstance(api, {
      name: 'E2E Radarr release grace before',
      apiKey: releasedKey,
    });
    await configureSeekerInstances(
      api,
      {
        [graceId]: { radarrReleaseGate: 'ReleaseDate' },
        [releasedId]: { radarrReleaseGate: 'ReleaseDate' },
      },
      { postReleaseGraceHours: 24, useRoundRobin: false },
    );

    await triggerSeekerAndWait(api);

    const event = await waitForSearchEvent(api, releasedId, beforeTitle);
    expect(event.searchReason).toBe('Missing');
    expect(await listSearchEvents(api, graceId)).toHaveLength(0);

    const commands = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
    expect(commands).toHaveLength(1);
    expect(commands[0].body ?? '').toContain('562');
  });
});
