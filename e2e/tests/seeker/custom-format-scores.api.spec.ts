import { test, expect } from '../fixtures/base';

test.describe('Seeker — custom format scores', () => {
  test('GET /api/seeker/cf-scores returns paginated payload', async ({ api }) => {
    const res = await api.seeker.listCustomFormatScores();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(Array.isArray(body) || Array.isArray(body.items)).toBe(true);
  });

  test('GET /upgrades returns array or paginated payload', async ({ api }) => {
    const res = await api.seeker.listCustomFormatScoreUpgrades();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(Array.isArray(body) || Array.isArray(body.items)).toBe(true);
  });

  test('GET /instances returns instances array wrapper', async ({ api }) => {
    const res = await api.seeker.listCustomFormatScoreInstances();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(Array.isArray(body.instances)).toBe(true);
  });

  test('GET /stats returns aggregate object', async ({ api }) => {
    const res = await api.seeker.getCustomFormatScoreStats();
    expect(res.status).toBe(200);
    const body = await res.json();
    expect(typeof body).toBe('object');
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

  test('GET /api/seeker/cf-scores and /upgrades answer a huge page with no items and real totals', async ({ api }) => {
    const hugePage = '2147483647';

    const baselineScores = await (await api.seeker.listCustomFormatScores({ page: '1', pageSize: '50' })).json();
    const hugeScores = await api.seeker.listCustomFormatScores({ page: hugePage, pageSize: '50' });
    expect(hugeScores.status).toBe(200);
    const hugeScoresBody = await hugeScores.json();
    expect(hugeScoresBody.items).toEqual([]);
    expect(hugeScoresBody.totalCount).toBe(baselineScores.totalCount);

    const baselineUpgrades = await (await api.seeker.listCustomFormatScoreUpgrades({ page: '1', pageSize: '50' })).json();
    const hugeUpgrades = await api.seeker.listCustomFormatScoreUpgrades({ page: hugePage, pageSize: '50' });
    expect(hugeUpgrades.status).toBe(200);
    const hugeUpgradesBody = await hugeUpgrades.json();
    expect(hugeUpgradesBody.items).toEqual([]);
    expect(hugeUpgradesBody.totalCount).toBe(baselineUpgrades.totalCount);
  });

  test('GET requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.seeker.listCustomFormatScores();
    expect(res.status).toBe(401);
  });
});
