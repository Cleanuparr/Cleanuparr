import { test, expect, CleanuparrApi } from '../fixtures/base';
import { waitForApp } from '../helpers/app-api';
import { restartAppAndWait, restartComposeService } from '../helpers/test-lifecycle';

test.describe.serial('Auth: setup guard before setup', () => {
  test.beforeAll(async () => {
    restartComposeService('app');
    await waitForApp();
    const api = new CleanuparrApi();
    await expect
      .poll(async () => (await api.auth.status()).status, { timeout: 30_000 })
      .toBe(200);
  });

  test.afterAll(async () => {
    await restartAppAndWait({ configureOidc: true });
  });

  test('config APIs return 403 while setup status returns 200', async ({ anonymousApi }) => {
    const general = await anonymousApi.general.getConfig();
    expect(general.status).toBe(403);
    expect((await general.json()).error).toBe('Setup required');

    const status = await anonymousApi.auth.status();
    expect(status.status).toBe(200);
    const body = await status.json();
    expect(body.setupCompleted).toBe(false);
  });
});
