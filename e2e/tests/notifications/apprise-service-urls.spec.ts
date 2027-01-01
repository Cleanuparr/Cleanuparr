import { CleanuparrApi } from '../helpers/api';
import { loginAndGetToken } from '../helpers/app-api';
import type { MockServers } from '../helpers/mocks';
import { addChip, loginAndGotoSettings } from '../helpers/ui';
import { test, expect, TEST_CONFIG } from '../fixtures/base';

const MASK = '••••••••';
const SINK = TEST_CONFIG.mocks.notifyUrl.replace(/^http/, 'json');
const ONE = '/apprise-list-one';
const TWO = '/apprise-list-two';
const THREE = '/apprise-list-three';

let api: CleanuparrApi;
let providerId: string;
let name: string;

function request(serviceUrls: string): Record<string, unknown> {
  return { name, mode: 'Cli', isEnabled: true, serviceUrls };
}

async function shownUrls(): Promise<string> {
  const { providers } = await (await api.notifications.list()).json();
  return providers.find((p: { id: string }) => p.id === providerId).configuration.serviceUrls;
}

async function sentTo(mocks: MockServers, path: string): Promise<number> {
  return (await mocks.notify.findRequests({ method: 'POST', urlPath: path })).length;
}

async function expectTestReaches(mocks: MockServers, serviceUrls: string, reached: string[]): Promise<void> {
  await mocks.notify.resetRequests();
  const res = await api.notifications.test('apprise', { ...request(serviceUrls), providerId });
  expect(res.status, await res.text()).toBe(200);
  for (const path of [ONE, TWO, THREE]) {
    expect(await sentTo(mocks, path), path).toBe(reached.includes(path) ? 1 : 0);
  }
}

test.describe('Notifications: editing saved Apprise service URLs', () => {
  test.beforeEach(async ({ mocks }) => {
    for (const path of [ONE, TWO, THREE]) {
      await mocks.notify.stub({ request: { method: 'POST', urlPath: path }, response: { status: 200 } });
    }
    api = new CleanuparrApi({ token: await loginAndGetToken() });
    name = `apprise-list-${Date.now()}`;
    const res = await api.notifications.create('apprise', request(`${SINK}${ONE}\n${SINK}${TWO}`));
    expect(res.ok, await res.clone().text()).toBe(true);
    providerId = (await res.json()).id;
  });

  test.afterEach(async () => {
    await api.notifications.delete(providerId);
  });

  test('removing one URL and adding another is used by the test and by the saved provider', async ({ mocks }) => {
    const [, second] = (await shownUrls()).split('\n');
    const edited = `${second}\n${SINK}${THREE}`;
    await expectTestReaches(mocks, edited, [TWO, THREE]);

    const update = await api.notifications.update('apprise', providerId, request(edited));
    expect(update.status, await update.text()).toBe(200);

    const shown = await shownUrls();
    expect(shown).toMatch(new RegExp(`^json://${MASK}#[0-9a-f]{8}\njson://${MASK}#[0-9a-f]{8}$`));
    await expectTestReaches(mocks, shown, [TWO, THREE]);
  });

  test('a tab opened before another edit keeps the right URL', async ({ mocks }) => {
    await api.notifications.update('apprise', providerId, request([ONE, TWO, THREE].map((path) => `${SINK}${path}`).join('\n')));
    const olderTab = (await shownUrls()).split('\n');

    const first = await api.notifications.update('apprise', providerId, request(`${olderTab[1]}\n${olderTab[2]}`));
    expect(first.status, await first.text()).toBe(200);
    const removed = await api.notifications.update('apprise', providerId, request(olderTab[0]));
    expect(removed.status, await removed.text()).toBe(400);
    const second = await api.notifications.update('apprise', providerId, request(olderTab[1]));
    expect(second.status, await second.text()).toBe(200);

    await expectTestReaches(mocks, await shownUrls(), [TWO]);
  });

  test('a hidden URL that is not in the saved list is refused and nothing changes', async ({ mocks }) => {
    const update = await api.notifications.update('apprise', providerId, request(`json://${MASK}#3`));
    expect(update.status).toBe(400);
    expect(await update.text()).toContain('A hidden service URL does not match the saved list');

    await expectTestReaches(mocks, await shownUrls(), [ONE, TWO]);
  });

  test('the page saves a removed and an added URL', async ({ page, mocks }) => {
    await loginAndGotoSettings(page, 'notifications');
    await page.locator('.provider-row').filter({ hasText: name }).getByRole('button', { name: 'Edit' }).click();
    const modal = page.getByRole('dialog', { name: 'Edit Apprise Provider' });
    const chips = modal.locator('app-chip-input').filter({ hasText: 'Service URLs' }).locator('.chip');
    await expect(chips).toHaveCount(2);

    await chips.first().getByRole('button', { name: 'Remove' }).click();
    await addChip(modal, 'Service URLs', `${SINK}${THREE}`);
    await modal.getByRole('button', { name: 'Save' }).click();
    await expect(modal).toBeHidden();

    await expectTestReaches(mocks, await shownUrls(), [TWO, THREE]);
  });
});
