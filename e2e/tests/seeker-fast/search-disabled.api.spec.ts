import { test, expect } from '../fixtures/base';
import {
  arrangeSearchableInstance,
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
});
