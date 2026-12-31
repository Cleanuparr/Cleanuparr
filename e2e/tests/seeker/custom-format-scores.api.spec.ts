import { test, expect } from '../fixtures/base';

interface PaginatedBody {
  items: unknown[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
}

function expectPaginated(body: PaginatedBody, page: number, pageSize: number): void {
  expect(Object.keys(body).sort()).toEqual(['items', 'page', 'pageSize', 'totalCount', 'totalPages']);
  expect(Array.isArray(body.items)).toBe(true);
  expect(body.items.length).toBeLessThanOrEqual(pageSize);
  expect(body.page).toBe(page);
  expect(body.pageSize).toBe(pageSize);
  expect(Number.isInteger(body.totalCount)).toBe(true);
  expect(body.totalPages).toBe(Math.ceil(body.totalCount / pageSize));
}

test.describe('Seeker — custom format scores', () => {
  test('GET /api/seeker/cf-scores returns paginated payload', async ({ api }) => {
    const res = await api.seeker.listCustomFormatScores();
    expect(res.status).toBe(200);
    expectPaginated(await res.json(), 1, 50);
  });

  test('GET /upgrades returns paginated payload', async ({ api }) => {
    const res = await api.seeker.listCustomFormatScoreUpgrades();
    expect(res.status).toBe(200);
    expectPaginated(await res.json(), 1, 50);
  });

  test('GET /instances returns instances array wrapper', async ({ api }) => {
    const res = await api.seeker.listCustomFormatScoreInstances();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(Object.keys(body)).toEqual(['instances']);
    expect(Array.isArray(body.instances)).toBe(true);
    for (const instance of body.instances) {
      expect(typeof instance.id).toBe('string');
      expect(typeof instance.name).toBe('string');
      expect(typeof instance.itemType).toBe('string');
      expect(Array.isArray(instance.qualityProfiles)).toBe(true);
    }
  });

  test('GET /stats returns aggregate object', async ({ api }) => {
    const res = await api.seeker.getCustomFormatScoreStats();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(Object.keys(body).sort()).toEqual([
      'atOrAboveCutoff',
      'belowCutoff',
      'monitored',
      'perInstanceStats',
      'recentUpgrades',
      'totalTracked',
      'unmonitored',
    ]);
    for (const key of ['atOrAboveCutoff', 'belowCutoff', 'monitored', 'recentUpgrades', 'totalTracked', 'unmonitored']) {
      expect(Number.isInteger(body[key])).toBe(true);
    }
    expect(body.totalTracked).toBe(body.belowCutoff + body.atOrAboveCutoff);
    expect(body.totalTracked).toBe(body.monitored + body.unmonitored);
    expect(Array.isArray(body.perInstanceStats)).toBe(true);
  });

  test('history returns empty entries for unknown instance + item', async ({ api }) => {
    const res = await api.seeker.getCustomFormatScoreHistory(
      '00000000-0000-0000-0000-000000000000',
      '99999',
    );
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(body.entries).toEqual([]);
  });

  test('GET requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.seeker.listCustomFormatScores();
    expect(res.status).toBe(401);
  });
});
