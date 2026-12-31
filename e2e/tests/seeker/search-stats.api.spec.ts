import { test, expect } from '../fixtures/base';

test.describe('Seeker — search stats', () => {
  test('GET /summary returns object with counters', async ({ api }) => {
    const res = await api.seeker.getSearchStatsSummary();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(Object.keys(body).sort()).toEqual([
      'enabledInstances',
      'pendingReplacementSearches',
      'perInstanceStats',
      'searchesLast30Days',
      'searchesLast7Days',
      'totalSearchesAllTime',
      'uniqueItemsSearched',
    ]);
    for (const key of [
      'enabledInstances',
      'pendingReplacementSearches',
      'searchesLast30Days',
      'searchesLast7Days',
      'totalSearchesAllTime',
      'uniqueItemsSearched',
    ]) {
      expect(Number.isInteger(body[key])).toBe(true);
      expect(body[key]).toBeGreaterThanOrEqual(0);
    }
    expect(Array.isArray(body.perInstanceStats)).toBe(true);
    expect(body.perInstanceStats).toHaveLength(body.enabledInstances);
    expect(body.totalSearchesAllTime).toBeGreaterThanOrEqual(body.searchesLast30Days);
    expect(body.searchesLast30Days).toBeGreaterThanOrEqual(body.searchesLast7Days);
  });

  test('GET /events returns paginated array', async ({ api }) => {
    const res = await api.seeker.getSearchEvents({ page: '1', pageSize: '10' });
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(Object.keys(body).sort()).toEqual(['items', 'page', 'pageSize', 'totalCount', 'totalPages']);
    expect(Array.isArray(body.items)).toBe(true);
    expect(body.items.length).toBeLessThanOrEqual(10);
    expect(body.page).toBe(1);
    expect(body.pageSize).toBe(10);
    expect(Number.isInteger(body.totalCount)).toBe(true);
    expect(body.totalPages).toBe(Math.ceil(body.totalCount / 10));
  });

  test('GET /events validates searchStatus filter values', async ({ api }) => {
    const invalid = await api.seeker.getSearchEvents({ searchStatus: 'NotAStatus' });
    expect(invalid.status).toBe(400);

    const filtered = await api.seeker.getSearchEvents({
      searchStatus: 'Completed',
      instanceId: '00000000-0000-0000-0000-000000000000',
    });
    expect(filtered.status).toBe(200);
    const body = await filtered.json();
    expect(body.items).toEqual([]);
    expect(body.totalCount).toBe(0);
    expect(body.totalPages).toBe(0);
  });

  test('GET requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.seeker.getSearchStatsSummary();
    expect(res.status).toBe(401);
  });
});
