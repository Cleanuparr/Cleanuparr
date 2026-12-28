import { test, expect, TEST_CONFIG } from '../fixtures/base';
import type { ArrType } from '../helpers/api/arr';
import { ArrStubs } from '../helpers/mocks';

const ARR_TYPES: ArrType[] = ['sonarr', 'radarr', 'lidarr', 'readarr', 'chaptarr', 'whisparr', 'sportarr'];

test.describe('Arr — instance CRUD', () => {
  for (const type of ARR_TYPES) {
    test(`${type}: create + list + update + delete instance`, async ({ api, mocks }) => {
      await mocks.arr.stub(ArrStubs.arrHealthStub());

      const create = await api.arr.createInstance(type, {
        name: `${type}-e2e`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: 'e2e-test-key',
        version: 3,
        enabled: true,
      });
      expect(create.status).toBeLessThan(300);
      const created = await create.json();
      expect(created.id).toBeTruthy();
      expect(created.name).toBe(`${type}-e2e`);

      const listed = await (await api.arr.getConfig(type)).json();
      expect(listed.instances.some((i: { id: string }) => i.id === created.id)).toBe(true);

      const update = await api.arr.updateInstance(type, created.id, {
        name: `${type}-renamed`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: 'e2e-test-key',
        version: 3,
        enabled: false,
      });
      expect(update.ok).toBe(true);
      const updated = await update.json();
      expect(updated.name).toBe(`${type}-renamed`);
      expect(updated.enabled).toBe(false);

      const del = await api.arr.deleteInstance(type, created.id);
      expect(del.status).toBe(204);

      const after = await (await api.arr.getConfig(type)).json();
      expect(after.instances.some((i: { id: string }) => i.id === created.id)).toBe(false);
    });

    test(`${type}: rejects instance with missing apiKey`, async ({ api }) => {
      const res = await api.arr.createInstance(type, {
        name: `${type}-bad`,
        url: TEST_CONFIG.mocks.arrUrl,
        apiKey: '',
        version: 3,
      });
      expect(res.status).toBeGreaterThanOrEqual(400);
      expect(res.status).toBeLessThan(500);
    });

    test(`${type}: rejects a malformed url`, async ({ api }) => {
      const res = await api.arr.createInstance(type, {
        name: `${type}-bad-url`,
        url: 'not-a-url',
        apiKey: 'k',
        version: 3,
      });
      expect(res.status).toBe(400);

      const config = await (await api.arr.getConfig(type)).json();
      expect(config.instances.some((i: { name: string }) => i.name === `${type}-bad-url`)).toBe(false);
    });

    test(`${type}: rejects credentials in url and externalUrl`, async ({ api }) => {
      const secret = 'very-secret-pass';
      const internal = await api.arr.createInstance(type, {
        name: `${type}-cred-url`,
        url: `http://user:${secret}@localhost:9100`,
        apiKey: 'k',
        version: 3,
      });
      expect(internal.status).toBe(400);
      const internalText = await internal.text();
      expect(internalText).toContain('Credentials in the URL are not supported');
      expect(internalText).not.toContain(secret);

      const external = await api.arr.createInstance(type, {
        name: `${type}-cred-external`,
        url: TEST_CONFIG.mocks.arrUrl,
        externalUrl: `http://user:${secret}@arr.example.com`,
        apiKey: 'k',
        version: 3,
      });
      expect(external.status).toBe(400);
      const externalText = await external.text();
      expect(externalText).toContain('Credentials in the External URL are not supported');
      expect(externalText).not.toContain(secret);

      const tested = await api.arr.testInstance(type, {
        name: `${type}-cred-test`,
        url: `http://user:${secret}@localhost:9100`,
        apiKey: 'k',
        version: 3,
      });
      expect(tested.status).toBe(400);
      expect(await tested.text()).toContain('Credentials in the URL are not supported');

      const config = await (await api.arr.getConfig(type)).json();
      expect(
        config.instances.some((i: { name: string }) =>
          i.name === `${type}-cred-url` || i.name === `${type}-cred-external`),
      ).toBe(false);
    });
  }
});
