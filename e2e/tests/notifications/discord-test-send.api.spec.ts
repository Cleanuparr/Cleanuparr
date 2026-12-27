import { test, expect } from '../fixtures/base';

// The Discord provider validates the webhook URL against
// `https?://discord(app)?.com/api/webhooks/...` before any HTTP call is made,
// so WireMock cannot intercept it without DNS hijacking. The valid-shape case
// proves the URL passed validation and failed during delivery instead.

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
    expect(body.detail).not.toContain('Discord webhook URL must be a valid Discord webhook URL');
  });

  test('POST rejects a non-Discord webhook URL during validation', async ({ api }) => {
    const res = await api.notifications.test('discord', {
      name: 'discord-invalid-shape',
      webhookUrl: 'https://example.com/api/webhooks/000000000000000000/cleanuparr-e2e-token',
    });
    expect(res.status).toBe(400);
    const body = await res.json();
    expect(body.title).toBe('Notification test failed');
    expect(body.detail).toBe('Test failed: Discord webhook URL must be a valid Discord webhook URL');
  });
});
