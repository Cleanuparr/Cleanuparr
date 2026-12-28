import { test, expect, TEST_CONFIG } from '../fixtures/base';
import { NotificationStubs } from '../helpers/mocks';

const WEBHOOK_URL = `${TEST_CONFIG.mocks.notifyUrl}/hook`;

test.describe('Notifications: Webhook test send', () => {
  test('POST delivers the payload with the configured method and header', async ({ api, mocks }) => {
    await mocks.notify.stub(NotificationStubs.webhookStub());

    const res = await api.notifications.test('webhook', {
      name: 'webhook-test',
      url: WEBHOOK_URL,
      method: 'Post',
      headers: ['X-Api-Key: webhook-secret'],
    });
    expect(res.status).toBe(200);

    const request = await mocks.notify.waitForRequest({ method: 'POST', urlPath: '/hook' });
    expect(request.headers['X-Api-Key']).toBe('webhook-secret');
    expect(request.headers['Content-Type']).toContain('application/json');

    const body = JSON.parse(request.body ?? '');
    expect(Object.keys(body).sort()).toEqual(
      ['data', 'description', 'eventType', 'image', 'severity', 'timestamp', 'title'].sort(),
    );
    expect(body.eventType).toBe('test');
    expect(body.severity).toBe('information');
    expect(body.title).toBe('Test Notification from Cleanuparr');
    expect(Object.keys(body.data).sort()).toEqual(['providerType', 'testTime']);
    expect(body.data.providerType).toBe('Webhook');
    expect(body.image).toEqual(expect.any(String));
    expect(Number.isNaN(Date.parse(body.timestamp))).toBe(false);
  });

  test('image is null when images are off', async ({ api, mocks }) => {
    await mocks.notify.stub(NotificationStubs.webhookStub());

    const res = await api.notifications.test('webhook', {
      name: 'webhook-test-no-image',
      url: WEBHOOK_URL,
      method: 'Post',
      headers: [],
      includeImages: false,
    });
    expect(res.status).toBe(200);

    const request = await mocks.notify.waitForRequest({ method: 'POST', urlPath: '/hook' });
    const body = JSON.parse(request.body ?? '');
    expect(body).toHaveProperty('image', null);
  });

  test('PUT method sends a PUT request', async ({ api, mocks }) => {
    await mocks.notify.stub(NotificationStubs.webhookStub());

    const res = await api.notifications.test('webhook', {
      name: 'webhook-test-put',
      url: WEBHOOK_URL,
      method: 'Put',
      headers: [],
    });
    expect(res.status).toBe(200);

    await mocks.notify.waitForRequest({ method: 'PUT', urlPath: '/hook' });
  });

  test('content header is rejected and nothing is sent', async ({ api, mocks }) => {
    const res = await api.notifications.test('webhook', {
      name: 'webhook-test-content-header',
      url: `${TEST_CONFIG.mocks.notifyUrl}/hook-rejected`,
      method: 'Post',
      headers: ['Content-Language: en'],
    });
    expect(res.status).toBe(400);
    expect(await res.text()).toContain('cannot be sent as a request header');

    expect(await mocks.notify.findRequests({ urlPath: '/hook-rejected' })).toHaveLength(0);
  });

  test('header without colon reports its position without echoing the text', async ({ api, mocks }) => {
    const secret = 'secret-header-without-colon';
    const res = await api.notifications.create('webhook', {
      name: 'webhook-invalid-header',
      url: WEBHOOK_URL,
      method: 'Post',
      headers: ['X-Good: value', secret],
      isEnabled: true,
    });
    expect(res.status).toBe(400);
    const text = await res.text();
    expect(text).toContain("Header 2 must use the format 'Name: Value'");
    expect(text).not.toContain(secret);

    const list = await (await api.notifications.list()).json();
    expect(list.providers.some((p: { name: string }) => p.name === 'webhook-invalid-header')).toBe(false);
    expect(await mocks.notify.findRequests({ urlPath: '/hook' })).toHaveLength(0);
  });

  test('header value a typed parser rejects is sent unchanged', async ({ api, mocks }) => {
    await mocks.notify.stub(NotificationStubs.webhookStub());

    const res = await api.notifications.test('webhook', {
      name: 'webhook-test-raw-header',
      url: WEBHOOK_URL,
      method: 'Post',
      headers: ['Date: tomorrow'],
    });
    expect(res.status).toBe(200);

    const request = await mocks.notify.waitForRequest({ method: 'POST', urlPath: '/hook' });
    expect(request.headers['Date']).toBe('tomorrow');
  });
});
