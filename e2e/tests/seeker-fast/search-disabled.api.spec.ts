import { test, expect } from '../fixtures/base';
import { loginAndGetToken } from '../helpers/app-api';
import { ArrStubs } from '../helpers/mocks';
import { arrCommandTriggerStub } from '../helpers/mocks/arr-stubs';
import {
  COMMAND_ID,
  arrQueueDeleteStubFor,
  arrangeSearchableInstance,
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

test.describe('Seeker: search disabled', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('skips an eligible item while search is disabled, then searches it once enabled', async ({ api, mocks }) => {
    const title = 'Disabled Search Item';
    const instanceId = await arrangeSearchableInstance(api, mocks, title, []);

    const config = await (await api.seeker.getConfig()).json();
    const disabled = await api.seeker.updateConfig({ ...config, searchEnabled: false });
    expect(disabled.ok, `disable search: ${disabled.status}`).toBe(true);

    await triggerSeekerAndWait(api);

    expect(await listSearchEvents(api, instanceId)).toHaveLength(0);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(0);

    const enabled = await api.seeker.updateConfig({ ...config, searchEnabled: true });
    expect(enabled.ok, `enable search: ${enabled.status}`).toBe(true);

    await triggerSeekerAndWait(api);

    const event = await waitForSearchEvent(api, instanceId, title);
    expect(event.searchType).toBe('Proactive');
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(1);
  });

  test('holds a queued replacement search while disabled, then runs it once enabled', async ({ api, mocks }) => {
    const token = await loginAndGetToken();
    const apiKey = 'e2e-disabled-replacement';
    const record = {
      id: 7301,
      title: 'Replacement While Search Disabled',
      downloadId: 'e2e-disabled-replacement-1',
      movieId: 504,
    };

    await ArrStubs.applyArrDefaults(mocks.arr);
    await mocks.arr.stubMany([
      arrCommandTriggerStub(COMMAND_ID),
      importFailedQueueStub(apiKey, record),
      arrQueueDeleteStubFor(record.id),
    ]);

    const instanceId = await createRadarrInstance(api, {
      name: 'E2E Radarr disabled replacement',
      apiKey,
    });
    await configureSeekerInstances(api, { [instanceId]: {} }, { proactiveSearchEnabled: false });
    await configureQueueCleanerForRemoval(api);
    await runQueueCleanerRemoval(api, token);

    expect(await pendingReplacementSearches(api)).toBe(1);

    const config = await (await api.seeker.getConfig()).json();
    const disabled = await api.seeker.updateConfig({ ...config, searchEnabled: false });
    expect(disabled.ok, `disable search: ${disabled.status}`).toBe(true);

    await triggerSeekerAndWait(api);

    expect(await pendingReplacementSearches(api)).toBe(1);
    expect(await listSearchEvents(api, instanceId)).toHaveLength(0);
    expect(await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' })).toHaveLength(0);

    const enabled = await api.seeker.updateConfig({ ...config, searchEnabled: true });
    expect(enabled.ok, `enable search: ${enabled.status}`).toBe(true);

    await triggerSeekerAndWait(api);

    const event = await waitForSearchEvent(api, instanceId, record.title);
    expect(event.searchType).toBe('Replacement');
    expect(event.searchReason).toBe('Replacement');
    expect(await pendingReplacementSearches(api)).toBe(0);

    const commands = await mocks.arr.findRequests({ method: 'POST', urlPath: '/api/v3/command' });
    expect(commands).toHaveLength(1);
    expect(commands[0].body ?? '').toContain(String(record.movieId));
  });
});
