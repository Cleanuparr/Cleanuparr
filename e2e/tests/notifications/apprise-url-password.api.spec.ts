import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { NotificationStubs } from '../helpers/mocks';

const USER = 'appriseuser';
const ENCODED_PASSWORD = 'p%40ss%3As3cret';
const RAW_PASSWORD = 'p%40ss%3As3cret';
const MASKED_URL = `http://${USER}:••••••••@localhost:9300`;
const REAL_URL = `${TEST_CONFIG.mocks.notifyUrl.replace('http://', `http://${USER}:${ENCODED_PASSWORD}@`)}`;

test.describe('Notifications: Apprise URL password', () => {
  test('read masks only the password and save/test keep it', async ({ api, mocks }) => {
    const name = `apprise-url-password-${Date.now()}`;
    const create = await api.notifications.create('apprise', {
      name,
      mode: 'Api',
      url: REAL_URL,
      key: 'apprise-config-key',
      isEnabled: true,
    });
    expect(create.status, await create.clone().text()).toBeLessThan(300);
    const created = await create.json();
    expect(created.configuration.url).toBe(MASKED_URL);

    try {
      const list = await (await api.notifications.list()).json();
      const listText = JSON.stringify(list);
      expect(listText).not.toContain(RAW_PASSWORD);
      expect(listText).not.toContain('s3cret');
      const listed = list.providers.find((p: { id: string }) => p.id === created.id);
      expect(listed.configuration.url).toBe(MASKED_URL);

      const update = await api.notifications.update('apprise', created.id, {
        name,
        mode: 'Api',
        url: MASKED_URL,
        key: '••••••••',
        isEnabled: true,
      });
      expect(update.status, await update.clone().text()).toBe(200);
      const updated = await update.json();
      expect(updated.configuration.url).toBe(MASKED_URL);

      await mocks.notify.stub(NotificationStubs.appriseStub());
      const testSend = await api.notifications.test('apprise', {
        mode: 'Api',
        url: MASKED_URL,
        key: '••••••••',
        providerId: created.id,
      });
      expect(testSend.status, await testSend.clone().text()).toBe(200);

      const sent = await mocks.notify.waitForRequest({ method: 'POST', urlPath: '/notify/apprise-config-key' });
      expect(sent.headers['Authorization']).toBe(
        `Basic ${Buffer.from(`${USER}:${RAW_PASSWORD}`).toString('base64')}`,
      );

      const changedAddress = await api.notifications.update('apprise', created.id, {
        name,
        mode: 'Api',
        url: `http://${USER}:••••••••@localhost:9301`,
        key: 'apprise-config-key',
        isEnabled: true,
      });
      expect(changedAddress.status).toBe(400);
      expect(await changedAddress.text()).toContain('Enter the password again, because the server address changed');

      const changedInCliMode = await api.notifications.update('apprise', created.id, {
        name,
        mode: 'Cli',
        url: `http://${USER}:••••••••@localhost:9301`,
        key: 'apprise-config-key',
        serviceUrls: 'discord://webhook_id/webhook_token',
        isEnabled: true,
      });
      expect(changedInCliMode.status).toBe(400);
      expect(await changedInCliMode.text()).toContain(
        'Enter the password again, because the server address changed',
      );

      const after = await (await api.notifications.list()).json();
      const reloaded = after.providers.find((p: { id: string }) => p.id === created.id);
      expect(reloaded.configuration.url).toBe(MASKED_URL);
    } finally {
      await api.notifications.delete(created.id).catch(() => undefined);
    }
  });

  test('address without a password is returned unchanged', async ({ api }) => {
    const name = `apprise-url-plain-${Date.now()}`;
    const create = await api.notifications.create('apprise', {
      name,
      mode: 'Api',
      url: TEST_CONFIG.mocks.notifyUrl,
      key: 'apprise-config-key',
      isEnabled: true,
    });
    expect(create.status).toBeLessThan(300);
    const created = await create.json();
    expect(created.configuration.url).toBe(TEST_CONFIG.mocks.notifyUrl);

    try {
      const list = await (await api.notifications.list()).json();
      const listed = list.providers.find((p: { id: string }) => p.id === created.id);
      expect(listed.configuration.url).toBe(TEST_CONFIG.mocks.notifyUrl);
    } finally {
      await api.notifications.delete(created.id).catch(() => undefined);
    }
  });
});
