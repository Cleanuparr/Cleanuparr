import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { NotificationStubs } from '../helpers/mocks';

const REAL_TOKEN = 'gotify-real-secret-token';

test.describe('Notifications: mask placeholder keeps stored secret', () => {
  test('update with mask keeps the secret and test send uses it', async ({ api, mocks }) => {
    const suffix = `${Date.now()}`;
    const create = await api.notifications.create('gotify', {
      name: `gotify-placeholder-${suffix}`,
      serverUrl: TEST_CONFIG.mocks.notifyUrl,
      applicationToken: REAL_TOKEN,
      priority: 5,
      isEnabled: true,
    });
    expect(create.status).toBeLessThan(300);
    const created = await create.json();

    try {
      const update = await api.notifications.update('gotify', created.id, {
        name: `gotify-placeholder-renamed-${suffix}`,
        serverUrl: TEST_CONFIG.mocks.notifyUrl,
        applicationToken: '••••••••',
        priority: 5,
        isEnabled: true,
      });
      expect(update.status).toBe(200);
      const updated = await update.json();
      expect(updated.name).toBe(`gotify-placeholder-renamed-${suffix}`);
      expect(updated.configuration.applicationToken).toBe('••••••••');

      const list = await (await api.notifications.list()).json();
      expect(JSON.stringify(list)).not.toContain(REAL_TOKEN);
      const listed = list.providers.find((p: { id: string }) => p.id === created.id);
      expect(listed.name).toBe(`gotify-placeholder-renamed-${suffix}`);
      expect(listed.configuration.applicationToken).toBe('••••••••');

      await mocks.notify.stub(NotificationStubs.gotifyMessageStub());
      const testSend = await api.notifications.test('gotify', {
        name: 'gotify-placeholder-test',
        providerId: created.id,
        serverUrl: TEST_CONFIG.mocks.notifyUrl,
        applicationToken: '••••••••',
        priority: 5,
      });
      expect(testSend.status).toBe(200);

      const sent = await mocks.notify.waitForRequest({ method: 'POST', urlPath: '/message' });
      expect(new URL(sent.absoluteUrl).searchParams.get('token')).toBe(REAL_TOKEN);
    } finally {
      await api.notifications.delete(created.id).catch(() => undefined);
    }
  });
});
