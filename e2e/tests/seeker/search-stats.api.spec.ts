import { test, expect } from '../fixtures/base';

test.describe('Seeker — search stats', () => {
  test('GET /summary returns object with counters', async ({ api }) => {
    const res = await api.seeker.getSearchStatsSummary();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(typeof body).toBe('object');
  });

  test('GET /events returns paginated array', async ({ api }) => {
    const res = await api.seeker.getSearchEvents({ page: '1', pageSize: '10' });
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(Array.isArray(body) || Array.isArray(body.items) || Array.isArray(body.records)).toBe(true);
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
  });

  test('GET /events answers a huge page with no items and real totals', async ({ api }) => {
    const baseline = await (await api.seeker.getSearchEvents({ page: '1', pageSize: '50' })).json();
    const huge = await api.seeker.getSearchEvents({ page: '2147483647', pageSize: '50' });
    expect(huge.status).toBe(200);
    const body = await huge.json();
    expect(body.items).toEqual([]);
    expect(body.totalCount).toBe(baseline.totalCount);
  });

  test('GET requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.seeker.getSearchStatsSummary();
    expect(res.status).toBe(401);
  });
});
