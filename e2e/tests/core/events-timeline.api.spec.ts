import { test, expect } from '../fixtures/base';

interface TimelineBucket {
  date: string;
  counts: Record<string, number>;
}

interface TimelineBody {
  types: string[];
  buckets: TimelineBucket[];
}

interface EventItem {
  eventType: string;
  message: string;
}

test.describe('Core: events timeline', () => {
  test('timeline sums an event created by an arr health check', async ({ api }) => {
    const name = `timeline-radarr-${Date.now()}`;
    const created = await api.arr.createInstance('radarr', {
      name,
      url: 'http://localhost:1',
      apiKey: 'e2e-timeline-key',
      version: 3,
      enabled: true,
    });
    expect(created.status).toBeLessThan(300);
    const instance = await created.json();

    try {
      const check = await api.health.checkAll();
      expect(check.status).toBe(200);

      await expect
        .poll(
          async () => {
            const body = await (await api.events.list({ search: name, pageSize: 50 })).json();
            const items: EventItem[] = body.items ?? [];
            return items.some(
              (item) => item.eventType === 'ArrUnreachable' && item.message.includes(name),
            );
          },
          { timeout: 15_000 },
        )
        .toBe(true);

      const res = await api.client.get('/api/Events/timeline?hours=24');
      expect(res.status).toBe(200);
      const body: TimelineBody = await res.json();

      expect(body.types).toContain('ArrUnreachable');
      expect(body.buckets.length).toBeGreaterThan(0);
      for (const bucket of body.buckets) {
        expect(Number.isNaN(Date.parse(bucket.date))).toBe(false);
        expect(typeof bucket.counts).toBe('object');
      }
      const total = body.buckets.reduce(
        (sum, bucket) => sum + (bucket.counts.ArrUnreachable ?? 0),
        0,
      );
      expect(total).toBeGreaterThanOrEqual(1);
    } finally {
      await api.arr.deleteInstance('radarr', instance.id);
    }
  });
});
