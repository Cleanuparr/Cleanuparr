import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { CleanuparrApi } from '../helpers/api';
import { triggerSeeker } from '../helpers/seeker-live';
import {
  COMMAND_ID,
  arrangeSearchableInstance,
  teardownSearchableInstances,
  waitForSearchEvent,
} from '../helpers/seeker-fast';
import { arrCommandListStub } from '../helpers/mocks/arr-stubs';
import { stubArrQueue, uniqueHash } from '../helpers/queue-check';
import { webhookPayloads } from '../helpers/webhook';

async function createWebhook(
  api: CleanuparrApi,
  name: string,
  path: string,
  flags: Record<string, boolean>,
): Promise<string> {
  const res = await api.notifications.create('webhook', {
    name,
    url: `${TEST_CONFIG.mocks.notifyUrl}${path}`,
    method: 'Post',
    headers: [],
    isEnabled: true,
    ...flags,
  });
  const body = await res.text();
  expect(res.status, body).toBeLessThan(300);
  return (JSON.parse(body) as { id: string }).id;
}

test.describe('Notifications: seeker search events', () => {
  let providerIds: string[] = [];

  test.afterEach(async ({ api }) => {
    for (const id of providerIds) {
      await api.notifications.delete(id).catch(() => undefined);
    }
    providerIds = [];
    await teardownSearchableInstances(api);
  });

  test('search triggered and item grabbed notify only subscribed providers', async ({
    api,
    mocks,
  }) => {
    test.setTimeout(90_000);
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const hookPath = `/hook-seeker-${suffix}`;
    const controlPath = `/hook-seeker-control-${suffix}`;
    const title = `Search Notify ${suffix}`;
    const grabbedTitle = `Radarr Grabbed ${suffix}`;
    const grabbedHash = uniqueHash();

    await mocks.notify.stubMany([
      { request: { method: 'POST', urlPath: hookPath }, response: { status: 200 } },
      { request: { method: 'POST', urlPath: controlPath }, response: { status: 200 } },
    ]);

    providerIds.push(
      await createWebhook(api, `seeker-${suffix}`, hookPath, {
        onSearchTriggered: true,
        onSearchItemGrabbed: true,
      }),
    );
    providerIds.push(
      await createWebhook(api, `seeker-control-${suffix}`, controlPath, {
        onStalledStrike: true,
      }),
    );

    const instanceId = await arrangeSearchableInstance(api, mocks, title, [
      arrCommandListStub([{ id: COMMAND_ID, status: 'started' }]),
    ]);
    await triggerSeeker(api);
    await waitForSearchEvent(api, instanceId, title);

    // The Seeker skips a movie the queue already holds, so the grab shows up after the search.
    await stubArrQueue(mocks, [
      { id: 9101, title: grabbedTitle, downloadId: grabbedHash, movieId: 1 },
    ]);
    await mocks.arr.stub(arrCommandListStub([{ id: COMMAND_ID, status: 'completed' }]));

    await expect
      .poll(
        async () => {
          const payloads = await webhookPayloads(mocks.notify, hookPath);
          return (
            payloads.some((p) => p.eventType === 'searchTriggered') &&
            payloads.some((p) => p.eventType === 'searchItemGrabbed')
          );
        },
        { message: 'seeker notifications were not sent', timeout: 45_000 },
      )
      .toBe(true);

    const payloads = await webhookPayloads(mocks.notify, hookPath);

    const triggered = payloads.find((p) => p.eventType === 'searchTriggered');
    expect(triggered?.title).toBe('Search triggered');
    expect(triggered?.data.item).toBe(title);

    const grabbed = payloads.find((p) => p.eventType === 'searchItemGrabbed');
    expect(grabbed?.title).toBe('Download grabbed');
    expect(grabbed?.data.item).toBe(title);
    expect(grabbed?.data.grabbed).toBe(grabbedTitle);

    expect(await webhookPayloads(mocks.notify, controlPath)).toHaveLength(0);
  });
});
