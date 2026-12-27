import { randomUUID } from 'node:crypto';
import { test, expect } from '../fixtures/base';

interface FeatureViewsBody {
  createdAt: string;
  views: Record<string, string>;
}

function uniqueSuffix(): string {
  return `${Date.now()}-${randomUUID().slice(0, 8)}`;
}

test.describe('Account: feature views', () => {
  test('records new feature ids and returns the account anchor', async ({ api }) => {
    const suffix = uniqueSuffix();
    const ids = [`e2e-feature-a-${suffix}`, `e2e-feature-b-${suffix}`];

    const res = await api.client.post('/api/account/feature-views', { featureIds: ids });
    expect(res.status).toBe(200);
    const body: FeatureViewsBody = await res.json();

    expect(Object.keys(body).sort()).toEqual(['createdAt', 'views']);
    expect(Number.isNaN(Date.parse(body.createdAt))).toBe(false);
    for (const id of ids) {
      expect(body.views[id], id).toEqual(expect.any(String));
      expect(Number.isNaN(Date.parse(body.views[id])), id).toBe(false);
    }
  });

  test('keeps the first timestamp, skips invalid ids and ignores duplicates', async ({ api }) => {
    const suffix = uniqueSuffix();
    const firstId = `e2e-feature-first-${suffix}`;
    const secondId = `e2e-feature-second-${suffix}`;
    const overLengthId = 'x'.repeat(65);

    const first = await api.client.post('/api/account/feature-views', { featureIds: [firstId] });
    expect(first.status).toBe(200);
    const firstBody: FeatureViewsBody = await first.json();
    const originalTimestamp = firstBody.views[firstId];
    expect(originalTimestamp).toEqual(expect.any(String));

    const second = await api.client.post('/api/account/feature-views', {
      featureIds: [firstId, firstId, secondId, '   ', overLengthId],
    });
    expect(second.status).toBe(200);
    const secondBody: FeatureViewsBody = await second.json();

    expect(secondBody.createdAt).toBe(firstBody.createdAt);
    expect(secondBody.views[firstId]).toBe(originalTimestamp);
    expect(secondBody.views[secondId]).toEqual(expect.any(String));
    expect(secondBody.views['   ']).toBeUndefined();
    expect(secondBody.views[overLengthId]).toBeUndefined();
  });

  test('rejects more than 100 feature ids', async ({ api }) => {
    const ids = Array.from({ length: 101 }, (_, index) => `e2e-over-${index}`);

    const res = await api.client.post('/api/account/feature-views', { featureIds: ids });
    expect(res.status).toBe(400);
  });

  test('requires authentication', async ({ anonymousApi }) => {
    const res = await anonymousApi.client.post('/api/account/feature-views', {
      featureIds: ['e2e-anonymous'],
    });
    expect(res.status).toBe(401);
  });
});
