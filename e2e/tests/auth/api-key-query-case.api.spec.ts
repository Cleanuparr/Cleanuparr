import { test, expect, TEST_CONFIG } from '../fixtures/base';

test.describe('Auth: API key transport and case', () => {
  test('query string apikey authenticates in any letter case', async ({ api }) => {
    const apiKey = (await (await api.account.getApiKey()).json()).apiKey as string;

    const lower = await fetch(`${TEST_CONFIG.appUrl}/api/configuration/general?apikey=${apiKey}`);
    expect(lower.status).toBe(200);

    const upper = await fetch(`${TEST_CONFIG.appUrl}/api/configuration/general?apikey=${apiKey.toUpperCase()}`);
    expect(upper.status).toBe(200);
  });

  test('header value is compared without case and a wrong key is rejected', async ({ api }) => {
    const apiKey = (await (await api.account.getApiKey()).json()).apiKey as string;

    const upperHeader = await fetch(`${TEST_CONFIG.appUrl}/api/configuration/general`, {
      headers: { 'X-API-Key': apiKey.toUpperCase() },
    });
    expect(upperHeader.status).toBe(200);

    const wrong = await fetch(`${TEST_CONFIG.appUrl}/api/configuration/general?apikey=${apiKey}f`);
    expect(wrong.status).toBe(401);
  });
});
