import type { HubConnection } from '@microsoft/signalr';
import { test, expect } from '../fixtures/base';
import { buildHubConnection, waitForEvent } from '../helpers/api/signalr';
import { adminTokens } from '../helpers/test-lifecycle';
import {
  arrangeSearchableInstance,
  teardownSearchableInstances,
  triggerSeekerAndWait,
} from '../helpers/seeker-fast';
import { updateInstance } from '../helpers/seeker-live';

function connect(): HubConnection {
  return buildHubConnection({
    accessToken: adminTokens().accessToken,
    hubUrl: '/api/hubs/app',
  });
}

test.describe('SignalR — Seeker pushes', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('pushes EventReceived and SearchStatsUpdated for a Seeker run', async ({ api, mocks }) => {
    test.setTimeout(60_000);

    const title = `SignalR Push Search ${Date.now()}`;
    const instanceId = await arrangeSearchableInstance(api, mocks, title, []);
    expect(instanceId).toBeTruthy();

    const connection = connect();
    await connection.start();

    try {
      const eventPromise = waitForEvent<Record<string, unknown>>(
        connection,
        'EventReceived',
        (payload) => payload.eventType === 'SearchTriggered' && payload.itemTitle === title,
      );
      const statsPromise = waitForEvent(connection, 'SearchStatsUpdated');

      await triggerSeekerAndWait(api);

      const event = await eventPromise;
      expect(event).toMatchObject({
        eventType: 'SearchTriggered',
        severity: 'Information',
        itemTitle: title,
        searchType: 'Proactive',
        searchReason: 'Missing',
        isDryRun: false,
      });
      await statsPromise;
    } finally {
      await connection.stop();
    }
  });

  test('pushes CfScoresUpdated when a score sync starts', async ({ api, mocks }) => {
    test.setTimeout(60_000);

    const title = `SignalR Push CF ${Date.now()}`;
    const instanceId = await arrangeSearchableInstance(api, mocks, title, []);
    expect(instanceId).toBeTruthy();

    const connection = connect();
    await connection.start();

    try {
      const updatedPromise = waitForEvent(connection, 'CfScoresUpdated');
      await updateInstance(api, instanceId, { useCustomFormatScore: true });
      await updatedPromise;
    } finally {
      await connection.stop();
    }
  });
});
