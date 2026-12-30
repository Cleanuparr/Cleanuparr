import { test, expect } from '../fixtures/base';

test.describe('Auth: Plex login token', () => {
  test('plex login verify without the pin token returns 401', async ({ anonymousApi }) => {
    const res = await anonymousApi.client.post('/api/auth/login/plex/verify', { pinId: 1 });

    expect(res.status).toBe(401);
    expect((await res.json()).detail).toBe('Plex login expired. Start again.');
  });

  test('plex login verify with an invalid pin token returns 401', async ({ anonymousApi }) => {
    const res = await anonymousApi.client.post('/api/auth/login/plex/verify', {
      pinId: 1,
      pinToken: 'not-a-token',
    });

    expect(res.status).toBe(401);
    expect((await res.json()).detail).toBe('Plex login expired. Start again.');
  });
});
