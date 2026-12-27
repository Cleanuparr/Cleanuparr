import { randomUUID } from 'node:crypto';
import { test, expect, TEST_CONFIG } from '../fixtures/base';

test.describe('Notifications: provider name updates', () => {
  test('a provider keeps its own name and rejects another provider name', async ({ api }) => {
    const suffix = `${Date.now()}-${randomUUID().slice(0, 8)}`;
    const base = {
      url: `${TEST_CONFIG.mocks.notifyUrl}/hook-name-${suffix}`,
      method: 'Post',
      headers: [] as string[],
      isEnabled: true,
      includeImages: true,
    };
    const firstName = `provider-self-${suffix}`;
    const secondName = `provider-other-${suffix}`;

    const firstCreate = await api.notifications.create('webhook', { ...base, name: firstName });
    expect(firstCreate.status).toBeLessThan(300);
    const first: { id: string } = await firstCreate.json();

    const secondCreate = await api.notifications.create('webhook', { ...base, name: secondName });
    expect(secondCreate.status).toBeLessThan(300);
    const second: { id: string } = await secondCreate.json();

    try {
      const sameName = await api.notifications.update('webhook', first.id, {
        ...base,
        name: firstName,
        includeImages: false,
      });
      expect(sameName.status).toBe(200);
      expect((await sameName.json()).includeImages).toBe(false);

      const duplicateName = await api.notifications.update('webhook', first.id, {
        ...base,
        name: secondName,
        includeImages: false,
      });
      expect(duplicateName.status).toBe(400);
      expect((await duplicateName.json()).detail).toBe('A provider with this name already exists');

      const list: { providers: Array<{ id: string; name: string; includeImages: boolean }> } =
        await (await api.notifications.list()).json();
      const stored = list.providers.find((provider) => provider.id === first.id);
      expect(stored?.name).toBe(firstName);
      expect(stored?.includeImages).toBe(false);
    } finally {
      await api.notifications.delete(first.id);
      await api.notifications.delete(second.id);
    }
  });
});
