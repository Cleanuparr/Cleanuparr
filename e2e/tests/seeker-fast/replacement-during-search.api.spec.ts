import { test, expect } from '../fixtures/base';
import { loginAndGetToken } from '../helpers/app-api';
import { applyArrDefaults, arrCommandTriggerStub } from '../helpers/mocks/arr-stubs';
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
} from '../helpers/seeker-fast';
import { listSearchEvents, triggerSeeker } from '../helpers/seeker-live';

const COMMAND_DELAY_MS = 12_000;

interface JobInfo {
  status?: string;
}

test.describe('Seeker: replacement search queued while a search runs', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('searches a second removal of the same item queued during the delayed command', async ({ api, mocks }) => {
    test.setTimeout(120_000);

    const token = await loginAndGetToken();
    const apiKey = 'e2e-replacement-during-search';
    const firstRecord = {
      id: 7201,
      title: 'First Removal Movie',
      downloadId: 'e2e-replacement-during-1',
      movieId: 601,
    };
    const secondRecord = {
      id: 7202,
      title: 'Second Removal Movie',
      downloadId: 'e2e-replacement-during-2',
      movieId: 601,
    };

    await applyArrDefaults(mocks.arr);
    await mocks.arr.stub(arrCommandTriggerStub(COMMAND_ID, COMMAND_DELAY_MS));
    await configureQueueCleanerForRemoval(api);

    const instanceId = await createRadarrInstance(api, {
      name: 'E2E Radarr replacement during search',
      apiKey,
    });
    await configureSeekerInstances(api, { [instanceId]: {} }, { proactiveSearchEnabled: false });

    await mocks.arr.stub({
      ...importFailedQueueStub(apiKey, firstRecord),
      scenarioName: 'replacement-queue',
      requiredScenarioState: 'Started',
      priority: 1,
    });
    await mocks.arr.stub({
      ...importFailedQueueStub(apiKey, secondRecord),
      scenarioName: 'replacement-queue',
      requiredScenarioState: 'after-first-delete',
      priority: 1,
    });
    await mocks.arr.stub({
      ...arrQueueDeleteStubFor(firstRecord.id),
      scenarioName: 'replacement-queue',
      requiredScenarioState: 'Started',
      newScenarioState: 'after-first-delete',
    });
    await mocks.arr.stub(arrQueueDeleteStubFor(secondRecord.id));

    await runQueueCleanerRemoval(api, token);
    expect(await pendingReplacementSearches(api)).toBe(1);

    await triggerSeeker(api);

    const commandPosts = { method: 'POST', urlPath: '/api/v3/command' };
    await expect
      .poll(async () => (await mocks.arr.findRequests(commandPosts)).length, { timeout: 30_000 })
      .toBe(1);

    await runQueueCleanerRemoval(api, token);
    expect(await pendingReplacementSearches(api)).toBe(2);

    const running = (await (await api.jobs.get('Seeker')).json()) as JobInfo;
    expect(running.status, 'the first search ended before the second removal was queued').toBe('Running');

    await expect
      .poll(async () => ((await (await api.jobs.get('Seeker')).json()) as JobInfo).status, { timeout: 30_000 })
      .not.toBe('Running');

    expect(await pendingReplacementSearches(api)).toBe(1);
    await waitForSearchEvent(api, instanceId, firstRecord.title);

    await triggerSeekerAndWait(api);

    await waitForSearchEvent(api, instanceId, secondRecord.title);
    expect(await listSearchEvents(api, instanceId)).toHaveLength(2);
    const commands = await mocks.arr.findRequests(commandPosts);
    expect(commands).toHaveLength(2);
    expect(commands.every((command) => (command.body ?? '').includes(String(firstRecord.movieId)))).toBe(true);
  });
});
