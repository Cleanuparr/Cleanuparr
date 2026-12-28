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

  test('events, manual events and strikes answer a huge page with no items and real totals', async ({ api }) => {
    const hugePage = 2147483647;

    const baselineEvents = await (await api.events.list({ page: 1, pageSize: 50 })).json();
    const hugeEvents = await api.events.list({ page: hugePage, pageSize: 50 });
    expect(hugeEvents.status).toBe(200);
    const hugeEventsBody = await hugeEvents.json();
    expect(hugeEventsBody.items).toEqual([]);
    expect(hugeEventsBody.totalCount).toBe(baselineEvents.totalCount);
    expect(hugeEventsBody.page).toBe(hugePage);

    const baselineManual = await (await api.manualEvents.list({ page: 1, pageSize: 50 })).json();
    const hugeManual = await api.manualEvents.list({ page: hugePage, pageSize: 50 });
    expect(hugeManual.status).toBe(200);
    const hugeManualBody = await hugeManual.json();
    expect(hugeManualBody.items).toEqual([]);
    expect(hugeManualBody.totalCount).toBe(baselineManual.totalCount);
    expect(hugeManualBody.page).toBe(hugePage);

    const baselineStrikes = await (await api.strikes.list({ page: 1, pageSize: 50 })).json();
    const hugeStrikes = await api.strikes.list({ page: hugePage, pageSize: 50 });
    expect(hugeStrikes.status).toBe(200);
    const hugeStrikesBody = await hugeStrikes.json();
    expect(hugeStrikesBody.items).toEqual([]);
    expect(hugeStrikesBody.totalCount).toBe(baselineStrikes.totalCount);
    expect(hugeStrikesBody.page).toBe(hugePage);
  });
});
