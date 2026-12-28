import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { NotificationStubs, type LoggedRequest } from '../helpers/mocks';

const APPRISE_IMAGE = 'https://cdn.jsdelivr.net/gh/Cleanuparr/Cleanuparr/Logo/256.png';

interface AppriseBody {
  title: string;
  body: string;
  type: string;
  format: string;
  tags?: string;
  imageUrl?: string;
}

interface NtfyBody {
  topic: string;
  title: string;
  message: string;
  priority: number;
  tags: string[];
}

interface GotifyBody {
  title: string;
  message: string;
  priority: number;
  extras: { 'client::display': { contentType: string } };
}

interface DiscordBody {
  username: string;
  avatar_url: string;
  embeds: {
    title: string;
    description: string;
    color: number;
    footer: { text: string };
  }[];
}

interface NtfyCase {
  label: string;
  authenticationType: string;
  fields: Record<string, string>;
  authorization: string | undefined;
}

const NTFY_CASES: NtfyCase[] = [
  {
    label: 'none',
    authenticationType: 'None',
    fields: {},
    authorization: undefined,
  },
  {
    label: 'basic',
    authenticationType: 'BasicAuth',
    fields: { username: 'ntfy-user', password: 'ntfy-pass' },
    authorization: `Basic ${Buffer.from('ntfy-user:ntfy-pass').toString('base64')}`,
  },
  {
    label: 'token',
    authenticationType: 'AccessToken',
    fields: { accessToken: 'ntfy-token-secret' },
    authorization: 'Bearer ntfy-token-secret',
  },
];

function headerValue(request: LoggedRequest, name: string): string | undefined {
  for (const [key, value] of Object.entries(request.headers)) {
    if (key.toLowerCase() === name.toLowerCase()) {
      return Array.isArray(value) ? value.join(', ') : value;
    }
  }
  return undefined;
}

function assertTimestampInMessage(message: string, expected: RegExp): void {
  const match = expected.exec(message);
  expect(match, message).not.toBeNull();
  const timestamp = match?.[1] ?? '';
  expect(Number.isNaN(Date.parse(timestamp)), timestamp).toBe(false);
}

test.describe('Notifications: provider request payloads', () => {
  test('Apprise API sends its exact payload to the configured server', async ({ api, mocks }) => {
    await mocks.notify.stub(NotificationStubs.appriseStub());

    const res = await api.notifications.test('apprise', {
      name: 'apprise-api-e2e',
      mode: 'Api',
      url: TEST_CONFIG.mocks.notifyUrl,
      key: 'apprise-key-123',
      tags: 'tag-one,tag-two',
    });
    const text = await res.text();
    expect(res.status, text).toBe(200);

    const request = await mocks.notify.waitForRequest({
      method: 'POST',
      urlPath: '/notify/apprise-key-123',
    });
    expect(new URL(request.absoluteUrl).pathname).toBe('/notify/apprise-key-123');
    expect(headerValue(request, 'Content-Type')).toContain('application/json');

    const body: AppriseBody = JSON.parse(request.body ?? '{}');
    expect(Object.keys(body).sort()).toEqual(['body', 'format', 'imageUrl', 'tags', 'title', 'type']);
    expect(body.title).toBe('Test Notification from Cleanuparr');
    expect(body.type).toBe('info');
    expect(body.format).toBe('text');
    expect(body.tags).toBe('tag-one,tag-two');
    expect(body.imageUrl).toBe(APPRISE_IMAGE);
    assertTimestampInMessage(
      body.body,
      /^This is a test notification to verify your configuration is working correctly\.\n\nTest time: (\S+)\nProvider type: Apprise\n$/,
    );
    expect(
      await mocks.notify.findRequests({ method: 'POST', urlPath: '/notify/apprise-key-123' }),
    ).toHaveLength(1);
  });

  for (const ntfyCase of NTFY_CASES) {
    test(`Ntfy ${ntfyCase.label} authentication sends its exact payload and header`, async ({
      api,
      mocks,
    }) => {
      const path = `/ntfy-${ntfyCase.label}`;
      await mocks.notify.stub(NotificationStubs.ntfyTopicStub());

      const res = await api.notifications.test('ntfy', {
        name: `ntfy-${ntfyCase.label}`,
        serverUrl: `${TEST_CONFIG.mocks.notifyUrl}${path}`,
        topics: ['e2e-topic'],
        authenticationType: ntfyCase.authenticationType,
        priority: 'High',
        tags: ['tag-a', 'tag-b'],
        ...ntfyCase.fields,
      });
      const text = await res.text();
      expect(res.status, text).toBe(200);

      const request = await mocks.notify.waitForRequest({ method: 'POST', urlPath: path });
      expect(headerValue(request, 'Content-Type')).toContain('application/json');
      expect(headerValue(request, 'Authorization')).toBe(ntfyCase.authorization);

      const body: NtfyBody = JSON.parse(request.body ?? '{}');
      expect(Object.keys(body).sort()).toEqual(['message', 'priority', 'tags', 'title', 'topic']);
      expect(body.topic).toBe('e2e-topic');
      expect(body.title).toBe('Test Notification from Cleanuparr');
      expect(body.priority).toBe(4);
      expect(body.tags).toEqual(['tag-a', 'tag-b']);
      assertTimestampInMessage(
        body.message,
        /^This is a test notification to verify your configuration is working correctly\.\n\nTest time: (\S+)\nProvider type: Ntfy$/,
      );
      expect(
        await mocks.notify.findRequests({ method: 'POST', urlPath: path }),
      ).toHaveLength(1);
    });
  }

  test('Discord sends its test notification to a self-hosted Fluxer webhook', async ({ api, mocks }) => {
    await mocks.notify.stub(NotificationStubs.discordWebhookStub());
    const path = '/webhooks/123456789/abcdefghij';

    const res = await api.notifications.test('discord', {
      name: 'discord-fluxer-e2e',
      webhookUrl: `${TEST_CONFIG.mocks.notifyUrl}${path}`,
      username: 'Fluxer Bot',
      avatarUrl: 'https://example.com/avatar.png',
    });
    const text = await res.text();
    expect(res.status, text).toBe(200);

    const request = await mocks.notify.waitForRequest({ method: 'POST', urlPath: path });
    expect(new URL(request.absoluteUrl).pathname).toBe(path);
    expect(headerValue(request, 'Content-Type')).toContain('application/json');

    const body: DiscordBody = JSON.parse(request.body ?? '{}');
    expect(body.username).toBe('Fluxer Bot');
    expect(body.avatar_url).toBe('https://example.com/avatar.png');
    expect(body.embeds).toHaveLength(1);
    expect(body.embeds[0].title).toBe('Test Notification from Cleanuparr');
    expect(body.embeds[0].description).toBe(
      'This is a test notification to verify your configuration is working correctly.',
    );
    expect(body.embeds[0].color).toBe(0x28a745);
    expect(body.embeds[0].footer.text).toBe('Cleanuparr');
    expect(await mocks.notify.findRequests({ method: 'POST', urlPath: path })).toHaveLength(1);
  });

  test('Gotify sends its exact payload and token query', async ({ api, mocks }) => {
    await mocks.notify.stub(NotificationStubs.gotifyMessageStub());

    const res = await api.notifications.test('gotify', {
      name: 'gotify-e2e',
      serverUrl: TEST_CONFIG.mocks.notifyUrl,
      applicationToken: 'gotify-app-token',
      priority: 7,
    });
    const text = await res.text();
    expect(res.status, text).toBe(200);

    const request = await mocks.notify.waitForRequest({ method: 'POST', urlPath: '/message' });
    const url = new URL(request.absoluteUrl);
    expect(url.pathname).toBe('/message');
    expect(url.searchParams.get('token')).toBe('gotify-app-token');
    expect(headerValue(request, 'Content-Type')).toContain('application/json');

    const body: GotifyBody = JSON.parse(request.body ?? '{}');
    expect(Object.keys(body).sort()).toEqual(['extras', 'message', 'priority', 'title']);
    expect(body.title).toBe('Test Notification from Cleanuparr');
    expect(body.priority).toBe(7);
    expect(body.extras).toEqual({ 'client::display': { contentType: 'text/markdown' } });
    assertTimestampInMessage(
      body.message,
      /^This is a test notification to verify your configuration is working correctly\.\n\n\*\*Test time:\*\* (\S+)\n\n\*\*Provider type:\*\* Gotify$/,
    );
    expect(await mocks.notify.findRequests({ method: 'POST', urlPath: '/message' })).toHaveLength(1);
  });
});
