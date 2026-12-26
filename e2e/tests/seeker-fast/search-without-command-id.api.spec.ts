import { test, expect } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken } from '../helpers/app-api';
import {
  applyArrDefaults,
  arrMoviesStub,
  arrQualityProfilesStub,
  arrWantedStub,
} from '../helpers/mocks/arr-stubs';
import type { Mapping } from '../helpers/mocks/wiremock-client';
import {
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
} from '../helpers/seeker-fast';
import { listSearchEvents } from '../helpers/seeker-live';

function arrCommandWithoutIdStub(): Mapping {
  return {
    request: { method: 'POST', urlPath: '/api/v3/command' },
    response: { status: 201, jsonBody: { name: 'MoviesSearch', status: 'queued' } },
  };
}

async function searchEventMessage(api: CleanuparrApi, title: string): Promise<string> {
  const res = await api.events.list({
    eventType: 'SearchTriggered',
    search: title,
    page: 1,
    pageSize: 50,
  });
  const body = (await res.json()) as { items?: Array<{ itemTitle?: string | null; message?: string }> };
  const row = (body.items ?? []).find((event) => event.itemTitle === title);
  return row?.message ?? '';
}

test.describe('Seeker: search without a command id', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('records a proactive search once with no status and does not repeat it in the same cycle', async ({ api, mocks }) => {
    const title = 'No Command Id Proactive';
    const apiKey = 'e2e-no-command-id-proactive';

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      arrCommandWithoutIdStub(),
      arrMoviesStub([{ id: 551, title }]),
      arrWantedStub('missing', [{ id: 551 }]),
      arrWantedStub('cutoff', []),
      arrQualityProfilesStub(),
    ]);

    const instanceId = await createRadarrInstance(api, {
      name: 'E2E Radarr no command id proactive',
      apiKey,
    });
    await configureSeekerInstances(api, { [instanceId]: {} });

    await triggerSeekerAndWait(api);

    const event = await waitForSearchEvent(api, instanceId, title);
    expect(event.searchType).toBe('Proactive');
    expect(event.searchStatus).toBeNull();
    expect(event.itemTitle).toBe(title);
    expect(await searchEventMessage(api, title)).toContain(title);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(1);

    await triggerSeekerAndWait(api);

    expect(await listSearchEvents(api, instanceId)).toHaveLength(1);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(1);
  });

  test('records a replacement search once with no status and clears the queue entry', async ({ api, mocks }) => {
    const token = await loginAndGetToken();
    const title = 'No Command Id Replacement';
    const apiKey = 'e2e-no-command-id-replacement';
    const record = {
      id: 7501,
      title,
      downloadId: 'e2e-no-command-id-replacement-1',
      movieId: 505,
    };

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stub(arrCommandWithoutIdStub());
    await configureQueueCleanerForRemoval(api);

    const instanceId = await createRadarrInstance(api, {
      name: 'E2E Radarr no command id replacement',
      apiKey,
    });
    await configureSeekerInstances(api, { [instanceId]: {} }, { proactiveSearchEnabled: false });
    await mocks.arr.stub(importFailedQueueStub(apiKey, record));
    await mocks.arr.stub(arrQueueDeleteStubFor(record.id));
    await runQueueCleanerRemoval(api, token);

    await triggerSeekerAndWait(api);

    const event = await waitForSearchEvent(api, instanceId, title);
    expect(event.searchType).toBe('Replacement');
    expect(event.searchStatus).toBeNull();
    expect(event.itemTitle).toBe(title);
    expect(await searchEventMessage(api, title)).toContain(title);
    expect(await pendingReplacementSearches(api)).toBe(0);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(1);

    await triggerSeekerAndWait(api);

    expect(await listSearchEvents(api, instanceId)).toHaveLength(1);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(1);
  });
});
