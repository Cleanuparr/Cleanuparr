import { test, expect, TEST_CONFIG } from '../fixtures/base';
import type { NotificationProviderType } from '../helpers/api/notifications';

interface ProviderCase {
  type: NotificationProviderType;
  payload: Record<string, unknown>;
  checks: Record<string, unknown>;
}

const CASES: ProviderCase[] = [
  {
    type: 'notifiarr',
    payload: { name: 'notifiarr-e2e', apiKey: 'notifiarr-test-apikey-12345', channelId: '12345' },
    checks: { apiKey: '••••••••', channelId: '12345' },
  },
  {
    type: 'apprise',
    payload: {
      name: 'apprise-e2e',
      mode: 'Api',
      url: TEST_CONFIG.mocks.notifyUrl,
      key: 'apprise-cfg-e2e',
      tags: '',
    },
    checks: { mode: 'Api', url: TEST_CONFIG.mocks.notifyUrl, key: '••••••••' },
  },
  {
    type: 'ntfy',
    payload: {
      name: 'ntfy-e2e',
      serverUrl: TEST_CONFIG.mocks.notifyUrl,
      topics: ['cleanuparr-e2e'],
      authenticationType: 'None',
      priority: 'Default',
    },
    checks: {
      serverUrl: TEST_CONFIG.mocks.notifyUrl,
      topics: ['cleanuparr-e2e'],
      authenticationType: 'None',
      priority: 'Default',
    },
  },
  {
    type: 'telegram',
    payload: { name: 'telegram-e2e', botToken: 'BOT-TOKEN-12345', chatId: '12345' },
    checks: { botToken: '••••••••', chatId: '12345' },
  },
  {
    type: 'discord',
    payload: {
      name: 'discord-e2e',
      webhookUrl: 'https://discord.com/api/webhooks/123456789/abcdefghij',
    },
    checks: { webhookUrl: '••••••••' },
  },
  {
    type: 'pushover',
    payload: {
      name: 'pushover-e2e',
      apiToken: 'pushover-api-token',
      userKey: 'pushover-user-key',
      devices: [],
    },
    checks: { apiToken: '••••••••', userKey: '••••••••', devices: [] },
  },
  {
    type: 'gotify',
    payload: { name: 'gotify-e2e', serverUrl: TEST_CONFIG.mocks.notifyUrl, applicationToken: 'gotify-app-token' },
    checks: { serverUrl: TEST_CONFIG.mocks.notifyUrl, applicationToken: '••••••••' },
  },
  {
    type: 'webhook',
    payload: {
      name: 'webhook-e2e',
      url: `${TEST_CONFIG.mocks.notifyUrl}/hook`,
      method: 'Post',
      headers: ['X-Api-Key: webhook-secret'],
    },
    checks: {
      url: `${TEST_CONFIG.mocks.notifyUrl}/hook`,
      method: 'Post',
      headers: ['X-Api-Key: ••••••••'],
    },
  },
  {
    type: 'email',
    payload: {
      name: 'email-e2e',
      host: 'localhost',
      port: TEST_CONFIG.mocks.mailpitSmtpPort,
      encryption: 'Never',
      username: 'mailer',
      password: 'email-secret',
      from: 'Cleanuparr <cleanuparr@example.com>',
      to: ['alice@example.com'],
    },
    checks: {
      host: 'localhost',
      port: TEST_CONFIG.mocks.mailpitSmtpPort,
      username: 'mailer',
      password: '••••••••',
      from: 'Cleanuparr <cleanuparr@example.com>',
      to: ['alice@example.com'],
    },
  },
];

test.describe('Notifications — CRUD', () => {
  for (const { type, payload, checks } of CASES) {
    test(`${type}: create + list + update + delete`, async ({ api }) => {
      const createPayload = { ...payload, onFailedImportStrike: true };
      const create = await api.notifications.create(type, createPayload);
      if (!create.ok) {
        console.error(`${type} create failed:`, create.status, await create.text());
      }
      expect(create.status).toBeLessThan(300);
      const created = await create.json();
      expect(created.id).toBeTruthy();
      expect(created.events.onFailedImportStrike).toBe(true);
      expect(created.configuration).toMatchObject(checks);

      const list = await (await api.notifications.list()).json();
      expect(JSON.stringify(list)).toContain(payload.name as string);
      const listed = list.providers.find((p: { id: string }) => p.id === created.id);
      expect(listed).toBeTruthy();
      expect(listed.name).toBe(payload.name);
      expect(listed.events.onFailedImportStrike).toBe(true);
      expect(listed.configuration).toMatchObject(checks);

      const update = await api.notifications.update(type, created.id, {
        ...createPayload,
        name: `${payload.name}-renamed`,
        onDownloadCleaned: true,
      });
      expect(update.ok).toBe(true);
      const updated = await update.json();
      expect(updated.events.onFailedImportStrike).toBe(true);
      expect(updated.events.onDownloadCleaned).toBe(true);
      expect(updated.configuration).toMatchObject(checks);

      const reloaded = (await (await api.notifications.list()).json()).providers.find(
        (p: { id: string }) => p.id === created.id,
      );
      expect(reloaded).toBeTruthy();
      expect(reloaded.name).toBe(`${payload.name}-renamed`);
      expect(reloaded.events.onFailedImportStrike).toBe(true);
      expect(reloaded.events.onDownloadCleaned).toBe(true);
      expect(reloaded.configuration).toMatchObject(checks);

      const del = await api.notifications.delete(created.id);
      expect(del.status).toBe(204);
    });
  }

  test('email: password comes back masked', async ({ api }) => {
    const email = CASES.find((c) => c.type === 'email')!;
    const create = await api.notifications.create('email', { ...email.payload, name: 'email-masked-e2e' });
    expect(create.status).toBeLessThan(300);
    const created = await create.json();

    const list = await (await api.notifications.list()).json();
    expect(JSON.stringify(list)).toContain('email-masked-e2e');
    expect(JSON.stringify(list)).not.toContain('email-secret');

    await api.notifications.delete(created.id);
  });

  test('include images defaults on and round-trips', async ({ api }) => {
    const webhook = CASES.find((c) => c.type === 'webhook')!;
    const includeImagesOf = async (id: string): Promise<boolean> => {
      const list = await (await api.notifications.list()).json();
      return list.providers.find((p: { id: string }) => p.id === id).includeImages;
    };

    const defaulted = await (await api.notifications.create('webhook', { ...webhook.payload, name: 'webhook-default-images-e2e' })).json();
    expect(await includeImagesOf(defaulted.id)).toBe(true);

    const create = await api.notifications.create('webhook', {
      ...webhook.payload,
      name: 'webhook-no-images-e2e',
      includeImages: false,
    });
    expect(create.status).toBeLessThan(300);
    const created = await create.json();
    expect(created.includeImages).toBe(false);
    expect(await includeImagesOf(created.id)).toBe(false);

    const update = await api.notifications.update('webhook', created.id, {
      ...webhook.payload,
      name: 'webhook-no-images-e2e',
      includeImages: true,
    });
    expect(update.ok).toBe(true);
    expect(await includeImagesOf(created.id)).toBe(true);

    await api.notifications.delete(defaulted.id);
    await api.notifications.delete(created.id);
  });

  test('GET providers requires auth', async ({ anonymousApi }) => {
    const res = await anonymousApi.notifications.list();
    expect(res.status).toBe(401);
  });
});
