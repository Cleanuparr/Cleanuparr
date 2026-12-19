import { test, expect, TEST_CONFIG } from '../fixtures/base';

const smtp = {
  host: 'localhost',
  port: TEST_CONFIG.mocks.mailpitSmtpPort,
  encryption: 'Never',
};

test.describe('Notifications: Email test send', () => {
  test('delivers a multipart mail to every recipient', async ({ api, mocks }) => {
    const res = await api.notifications.test('email', {
      name: 'email-test',
      ...smtp,
      username: 'mailer',
      password: 'email-secret',
      from: 'Cleanuparr <cleanuparr@example.com>',
      to: ['alice@example.com', 'bob@example.com'],
    });
    expect(res.status).toBe(200);

    const summary = await mocks.mail.waitForMessage();
    const message = await mocks.mail.getMessage(summary.ID);

    expect(message.Subject).toBe('Test Notification from Cleanuparr');
    expect(message.From.Address).toBe('cleanuparr@example.com');
    expect(message.From.Name).toBe('Cleanuparr');
    expect(message.To.map((a) => a.Address).sort()).toEqual(['alice@example.com', 'bob@example.com']);
    expect(message.Text).toContain('Provider type: Email');
    expect(message.HTML).toContain('Provider type');
    expect(message.HTML).toContain('<img');
  });

  test('sends no image when images are off', async ({ api, mocks }) => {
    const res = await api.notifications.test('email', {
      name: 'email-test-no-image',
      ...smtp,
      from: 'cleanuparr@example.com',
      to: ['alice@example.com'],
      includeImages: false,
    });
    expect(res.status).toBe(200);

    const summary = await mocks.mail.waitForMessage();
    const message = await mocks.mail.getMessage(summary.ID);
    expect(message.HTML).not.toContain('<img');
  });

  test('sends without authentication when no username is set', async ({ api, mocks }) => {
    const res = await api.notifications.test('email', {
      name: 'email-test-anon',
      ...smtp,
      from: 'cleanuparr@example.com',
      to: ['alice@example.com'],
    });
    expect(res.status).toBe(200);

    await mocks.mail.waitForMessage();
  });

  test('rejects an invalid recipient and sends nothing', async ({ api, mocks }) => {
    const res = await api.notifications.test('email', {
      name: 'email-test-bad-to',
      ...smtp,
      from: 'cleanuparr@example.com',
      to: ['not-an-address'],
    });
    expect(res.status).toBe(400);

    expect(await mocks.mail.messages()).toHaveLength(0);
  });

  test('returns a readable error when the SMTP port is unreachable', async ({ api }) => {
    const res = await api.notifications.test('email', {
      name: 'email-test-unreachable',
      host: 'localhost',
      port: 9,
      encryption: 'Never',
      from: 'cleanuparr@example.com',
      to: ['alice@example.com'],
    });
    expect(res.status).toBe(400);
    expect(await res.text()).toContain('cannot reach localhost:9');
  });
});
