import { test, expect } from '../fixtures/base';

interface EventsPage {
  pageSize: number;
  page: number;
  items: unknown[];
}

test.describe('Core: events page size', () => {
  test('defaults to 50 and caps a requested page size at 500', async ({ api }) => {
    const defaultPage = await api.events.list();
    expect(defaultPage.status).toBe(200);
    const defaultBody: EventsPage = await defaultPage.json();
    expect(defaultBody.pageSize).toBe(50);

    const cappedPage = await api.events.list({ pageSize: 999 });
    expect(cappedPage.status).toBe(200);
    const cappedBody: EventsPage = await cappedPage.json();
    expect(cappedBody.pageSize).toBe(500);

    const explicitPage = await api.events.list({ pageSize: 10 });
    expect(explicitPage.status).toBe(200);
    const explicitBody: EventsPage = await explicitPage.json();
    expect(explicitBody.pageSize).toBe(10);
  });
});
