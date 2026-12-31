import { TEST_CONFIG } from './test-config';

const KC = TEST_CONFIG.keycloakUrl;
const REALM = TEST_CONFIG.realm;

export async function getAdminToken(): Promise<string> {
  const res = await fetch(`${KC}/realms/master/protocol/openid-connect/token`, {
    method: 'POST',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
    body: new URLSearchParams({
      grant_type: 'password',
      client_id: 'admin-cli',
      username: 'admin',
      password: 'admin',
    }),
  });
  if (!res.ok) throw new Error(`Failed to get admin token: ${res.status}`);
  const data = await res.json();
  return data.access_token;
}

export async function getSubjectForUser(username: string): Promise<string> {
  const token = await getAdminToken();
  const res = await fetch(
    `${KC}/admin/realms/${REALM}/users?username=${encodeURIComponent(username)}&exact=true`,
    { headers: { Authorization: `Bearer ${token}` } },
  );
  if (!res.ok) throw new Error(`Failed to get user: ${res.status}`);
  const users = await res.json();
  if (!users.length) throw new Error(`User '${username}' not found in Keycloak`);
  return users[0].id;
}

export async function createKeycloakUser(
  username: string,
  password: string,
  email: string,
): Promise<void> {
  const token = await getAdminToken();
  const res = await fetch(`${KC}/admin/realms/${REALM}/users`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${token}`,
    },
    body: JSON.stringify({
      username,
      email,
      enabled: true,
      emailVerified: true,
      firstName: 'Test',
      lastName: 'User',
      requiredActions: [],
      credentials: [{ type: 'password', value: password, temporary: false }],
    }),
  });
  if (!res.ok && res.status !== 409) {
    throw new Error(`Failed to create Keycloak user: ${res.status}`);
  }
}

export async function deleteKeycloakUser(username: string): Promise<void> {
  const token = await getAdminToken();
  const userId = await getSubjectForUser(username);
  const res = await fetch(`${KC}/admin/realms/${REALM}/users/${userId}`, {
    method: 'DELETE',
    headers: { Authorization: `Bearer ${token}` },
  });
  if (!res.ok && res.status !== 404) {
    throw new Error(`Failed to delete Keycloak user: ${res.status}`);
  }
}

interface KeycloakComponent {
  id: string;
  name: string;
  providerId: string;
  providerType: string;
  parentId: string;
  config?: Record<string, string[]>;
}

export interface SigningKeyRotation {
  restore(): Promise<void>;
}

async function getRealmId(token: string): Promise<string> {
  const res = await fetch(`${KC}/admin/realms/${REALM}`, {
    headers: { Authorization: `Bearer ${token}` },
  });
  if (!res.ok) {
    throw new Error(`Failed to read realm: ${res.status}`);
  }
  const realm = (await res.json()) as { id: string };
  return realm.id;
}

async function getKeyProviders(token: string): Promise<KeycloakComponent[]> {
  const res = await fetch(
    `${KC}/admin/realms/${REALM}/components?type=org.keycloak.keys.KeyProvider`,
    { headers: { Authorization: `Bearer ${token}` } },
  );
  if (!res.ok) {
    throw new Error(`Failed to list key providers: ${res.status}`);
  }
  return (await res.json()) as KeycloakComponent[];
}

export async function rotateSigningKey(): Promise<SigningKeyRotation> {
  const token = await getAdminToken();
  const realmId = await getRealmId(token);
  const providers = await getKeyProviders(token);
  const previous = providers
    .filter(
      (component) =>
        component.providerId === 'rsa-generated' &&
        (component.config?.active?.[0] ?? 'true') === 'true',
    )
    .sort(
      (a, b) =>
        Number(b.config?.priority?.[0] ?? '0') - Number(a.config?.priority?.[0] ?? '0'),
    )[0];
  if (!previous) {
    throw new Error('No active RSA signing key provider found in Keycloak');
  }

  const priority = Number(previous.config?.priority?.[0] ?? '100') + 100;
  const name = `e2e-rotated-${Date.now()}`;
  const createRes = await fetch(`${KC}/admin/realms/${REALM}/components`, {
    method: 'POST',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${token}`,
    },
    body: JSON.stringify({
      name,
      providerId: 'rsa-generated',
      providerType: 'org.keycloak.keys.KeyProvider',
      parentId: realmId,
      config: {
        priority: [String(priority)],
        enabled: ['true'],
        active: ['true'],
        algorithm: ['RS256'],
        keySize: ['2048'],
      },
    }),
  });
  if (!createRes.ok) {
    throw new Error(`Failed to add signing key provider: ${createRes.status}`);
  }

  const location = createRes.headers.get('location');
  let newId = location ? location.split('/').filter(Boolean).pop() ?? null : null;
  if (!newId) {
    const created = (await getKeyProviders(token)).find((component) => component.name === name);
    newId = created?.id ?? null;
  }
  if (!newId) {
    throw new Error('Created signing key provider has no id');
  }

  const disableRes = await fetch(`${KC}/admin/realms/${REALM}/components/${previous.id}`, {
    method: 'PUT',
    headers: {
      'Content-Type': 'application/json',
      Authorization: `Bearer ${token}`,
    },
    body: JSON.stringify({
      ...previous,
      config: { ...previous.config, active: ['false'] },
    }),
  });
  if (!disableRes.ok) {
    await fetch(`${KC}/admin/realms/${REALM}/components/${newId}`, {
      method: 'DELETE',
      headers: { Authorization: `Bearer ${token}` },
    });
    throw new Error(`Failed to disable previous signing key provider: ${disableRes.status}`);
  }

  return {
    async restore(): Promise<void> {
      const restoreToken = await getAdminToken();
      const restoreRes = await fetch(`${KC}/admin/realms/${REALM}/components/${previous.id}`, {
        method: 'PUT',
        headers: {
          'Content-Type': 'application/json',
          Authorization: `Bearer ${restoreToken}`,
        },
        body: JSON.stringify(previous),
      });
      // Without the old key, the new one has to stay or Keycloak cannot sign.
      if (!restoreRes.ok) {
        throw new Error(`Failed to restore signing key provider: ${restoreRes.status}`);
      }

      const deleteRes = await fetch(`${KC}/admin/realms/${REALM}/components/${newId}`, {
        method: 'DELETE',
        headers: { Authorization: `Bearer ${restoreToken}` },
      });

      if (!deleteRes.ok && deleteRes.status !== 404) {
        throw new Error(`Failed to remove rotated signing key provider: ${deleteRes.status}`);
      }
    },
  };
}

export async function waitForKeycloak(timeoutMs = 90_000): Promise<void> {
  const start = Date.now();
  const discoveryUrl = `${KC}/realms/${REALM}/.well-known/openid-configuration`;

  while (Date.now() - start < timeoutMs) {
    try {
      const res = await fetch(discoveryUrl);
      if (res.ok) return;
    } catch {
      // Not ready yet
    }
    await new Promise((r) => setTimeout(r, 2000));
  }
  throw new Error(`Keycloak did not become ready within ${timeoutMs}ms`);
}
