import { test, expect, TEST_CONFIG } from '../fixtures/base';

test.describe('Auth: setup endpoints after completion', () => {
  test('plex setup pin is refused after setup while login is still allowed', async ({ anonymousApi }) => {
    const status = await anonymousApi.auth.status();
    expect(status.status).toBe(200);
    expect((await status.json()).setupCompleted).toBe(true);

    const pin = await anonymousApi.client.post('/api/auth/setup/plex/pin');
    expect(pin.status).toBe(403);
    expect((await pin.json()).error).toBe('Setup already completed');

    const login = await anonymousApi.auth.login(TEST_CONFIG.adminUsername, TEST_CONFIG.adminPassword);
    expect(login.status).toBe(200);
  });
});
