import { test, expect } from '../fixtures/base';

// The Discord provider validates the webhook URL before any HTTP call is made:
// discord.com and discordapp.com need `https://<host>/api/webhooks/...`, any
// other host needs a path ending in `/webhooks/{id}/{token}`. The valid-shape
// case proves the URL passed validation and failed during delivery instead.

test.describe('Notifications — Discord test send', () => {
  test('POST returns failure when webhook URL is unreachable', async ({ api }) => {
    const res = await api.notifications.test('discord', {
      name: 'discord-bad',
      // Valid Discord URL shape so the request passes input validation, but
      // points at a fake snowflake/token combination that Discord rejects.
      webhookUrl: 'https://discord.com/api/webhooks/000000000000000000/cleanuparr-e2e-token',
    });
    expect(res.status).toBe(400);
    const body = await res.json();
    expect(body.title).toBe('Notification test failed');
    expect(body.detail).toMatch(/^Test failed: /);
    expect(body.detail).not.toContain('Webhook URL must be a valid Discord or Fluxer webhook URL');
  });

  test('POST rejects a webhook URL without a webhook path during validation', async ({ api }) => {
    const res = await api.notifications.test('discord', {
      name: 'discord-invalid-shape',
      webhookUrl: 'https://example.com/api/something',
    });
    expect(res.status).toBe(400);
    const body = await res.json();
    expect(body.title).toBe('Notification test failed');
    expect(body.detail).toBe('Test failed: Webhook URL must be a valid Discord or Fluxer webhook URL');
  });
});
