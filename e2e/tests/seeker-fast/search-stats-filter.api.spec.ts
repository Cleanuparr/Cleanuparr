import { randomUUID } from 'node:crypto';
import { test, expect } from '../fixtures/base';
import type { CleanuparrApi } from '../helpers/api';
import type { Mapping } from '../helpers/mocks';
import { arrCommandListStub } from '../helpers/mocks/arr-stubs';
import {
  COMMAND_ID,
  arrangeSearchableInstance,
  teardownSearchableInstances,
  triggerSeekerAndWait,
} from '../helpers/seeker-fast';
import { listSearchEvents } from '../helpers/seeker-live';

interface SearchEventRow {
  id: string;
  itemTitle: string;
  searchStatus: string | null;
  searchType: string;
  searchReason: string;
}

function commandWithoutIdStub(): Mapping {
  return {
    request: { method: 'POST', urlPath: '/api/v3/command' },
    response: { status: 201, jsonBody: { name: 'MoviesSearch', status: 'queued' } },
    priority: 1,
  };
}

async function filteredEvents(
  api: CleanuparrApi,
  query: Record<string, string>,
): Promise<SearchEventRow[]> {
  const res = await api.seeker.getSearchEvents({ page: '1', pageSize: '50', ...query });
  expect(res.status).toBe(200);
  const body = await res.json();
  return (body.items ?? []) as SearchEventRow[];
}

test.describe('Seeker: search stats event filters', () => {
  test.afterEach(async ({ api }) => {
    await teardownSearchableInstances(api);
  });

  test('filters events by searchStatus and instanceId with matching and nonmatching rows', async ({ api, mocks }) => {
    test.setTimeout(90_000);

    const marker = `stats-filter-${Date.now()}-${randomUUID().slice(0, 8)}`;
    const titleA = `Completed Row ${marker}`;
    const titleB = `Untracked Row ${marker}`;

    const instanceA = await arrangeSearchableInstance(api, mocks, titleA, [
      arrCommandListStub([{ id: COMMAND_ID, status: 'completed' }]),
    ]);
    await triggerSeekerAndWait(api);
    await expect
      .poll(async () => (await listSearchEvents(api, instanceA)).find((event) => event.itemTitle === titleA)?.searchStatus, {
        timeout: 30_000,
      })
      .toBe('Completed');
    const completedA = await filteredEvents(api, { search: marker, instanceId: instanceA });
    expect(completedA).toHaveLength(1);
    expect(completedA[0]).toMatchObject({ itemTitle: titleA, searchStatus: 'Completed', searchType: 'Proactive' });

    await mocks.arr.resetMappings();
    const instanceB = await arrangeSearchableInstance(api, mocks, titleB, [commandWithoutIdStub()]);
    await triggerSeekerAndWait(api);
    await expect
      .poll(async () => (await listSearchEvents(api, instanceB)).some((event) => event.itemTitle === titleB), {
        timeout: 30_000,
      })
      .toBe(true);
    const eventB = (await listSearchEvents(api, instanceB)).find((event) => event.itemTitle === titleB);
    expect(eventB?.searchStatus ?? null).toBeNull();

    const allForMarker = await filteredEvents(api, { search: marker });
    expect(allForMarker).toHaveLength(2);
    expect(allForMarker.map((event) => event.itemTitle).sort()).toEqual([titleA, titleB].sort());
    expect(allForMarker.every((event) => event.searchType === 'Proactive')).toBe(true);
    expect(allForMarker.every((event) => event.searchReason === 'Missing')).toBe(true);

    const hugePage = await (await api.seeker.getSearchEvents({ search: marker, page: '2147483647', pageSize: '50' })).json();
    expect(hugePage).toMatchObject({ items: [], totalCount: 2 });

    const onlyA = await filteredEvents(api, { search: marker, instanceId: instanceA });
    expect(onlyA).toHaveLength(1);
    expect(onlyA[0].itemTitle).toBe(titleA);

    const onlyB = await filteredEvents(api, { search: marker, instanceId: instanceB });
    expect(onlyB).toHaveLength(1);
    expect(onlyB[0].itemTitle).toBe(titleB);

    const completed = await filteredEvents(api, { search: marker, searchStatus: 'Completed' });
    expect(completed).toHaveLength(1);
    expect(completed[0].itemTitle).toBe(titleA);

    const failed = await filteredEvents(api, { search: marker, searchStatus: 'Failed' });
    expect(failed).toHaveLength(0);

    const completedOnB = await filteredEvents(api, {
      search: marker,
      searchStatus: 'Completed',
      instanceId: instanceB,
    });
    expect(completedOnB).toHaveLength(0);
  });
});
