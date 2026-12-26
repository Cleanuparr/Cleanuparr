import { test, expect } from '../fixtures/base';

type Method = 'GET' | 'POST' | 'PUT' | 'DELETE';

interface ProtectedRoute {
  method: Method;
  path: string;
}

const UNKNOWN_ID = '00000000-0000-0000-0000-000000000000';
const ARR_TYPES = ['sonarr', 'radarr', 'lidarr', 'readarr', 'whisparr', 'sportarr', 'lazylibrarian', 'chaptarr'];

const ROUTES: ProtectedRoute[] = [
  // Account
  { method: 'GET', path: '/api/account' },
  { method: 'PUT', path: '/api/account/password' },
  { method: 'PUT', path: '/api/account/username' },
  { method: 'POST', path: '/api/account/2fa/regenerate' },
  { method: 'POST', path: '/api/account/2fa/enable' },
  { method: 'POST', path: '/api/account/2fa/enable/verify' },
  { method: 'POST', path: '/api/account/2fa/disable' },
  { method: 'GET', path: '/api/account/api-key' },
  { method: 'POST', path: '/api/account/api-key/regenerate' },
  { method: 'POST', path: '/api/account/plex/link' },
  { method: 'POST', path: '/api/account/plex/link/verify' },
  { method: 'DELETE', path: '/api/account/plex/link' },
  { method: 'GET', path: '/api/account/oidc' },
  { method: 'PUT', path: '/api/account/oidc' },
  { method: 'POST', path: '/api/account/oidc/link' },
  { method: 'DELETE', path: '/api/account/oidc/link' },
  { method: 'POST', path: '/api/account/feature-views' },
  // Seeker
  { method: 'GET', path: '/api/configuration/seeker' },
  { method: 'PUT', path: '/api/configuration/seeker' },
  { method: 'GET', path: '/api/seeker/cf-scores' },
  { method: 'GET', path: '/api/seeker/cf-scores/upgrades' },
  { method: 'GET', path: '/api/seeker/cf-scores/instances' },
  { method: 'GET', path: '/api/seeker/cf-scores/stats' },
  { method: 'GET', path: `/api/seeker/cf-scores/${UNKNOWN_ID}/99/history` },
  { method: 'GET', path: '/api/seeker/search-stats/summary' },
  { method: 'GET', path: '/api/seeker/search-stats/events' },
  { method: 'POST', path: `/api/seeker/cycles/${UNKNOWN_ID}/reset` },
  { method: 'GET', path: `/api/seeker/preview/${UNKNOWN_ID}` },
  // Config groups
  { method: 'GET', path: '/api/configuration/general' },
  { method: 'PUT', path: '/api/configuration/general' },
  { method: 'POST', path: '/api/configuration/strikes/purge' },
  { method: 'GET', path: '/api/configuration/queue_cleaner' },
  { method: 'PUT', path: '/api/configuration/queue_cleaner' },
  { method: 'GET', path: '/api/configuration/download_cleaner' },
  { method: 'PUT', path: '/api/configuration/download_cleaner' },
  { method: 'GET', path: '/api/configuration/malware_blocker' },
  { method: 'PUT', path: '/api/configuration/malware_blocker' },
  { method: 'GET', path: '/api/configuration/blacklist_sync' },
  { method: 'PUT', path: '/api/configuration/blacklist_sync' },
  { method: 'GET', path: '/api/configuration/download_client' },
  { method: 'POST', path: '/api/configuration/download_client' },
  { method: 'PUT', path: `/api/configuration/download_client/${UNKNOWN_ID}` },
  { method: 'DELETE', path: `/api/configuration/download_client/${UNKNOWN_ID}` },
  { method: 'GET', path: '/api/configuration/download_client/types' },
  { method: 'POST', path: '/api/configuration/download_client/test' },
  { method: 'GET', path: '/api/configuration/notification_providers' },
  { method: 'GET', path: '/api/configuration/notification_providers/apprise/cli-status' },
  { method: 'POST', path: '/api/configuration/notification_providers/gotify' },
  { method: 'PUT', path: `/api/configuration/notification_providers/gotify/${UNKNOWN_ID}` },
  { method: 'DELETE', path: `/api/configuration/notification_providers/${UNKNOWN_ID}` },
  { method: 'POST', path: '/api/configuration/notification_providers/gotify/test' },
  // Download cleaner rules and configs
  { method: 'GET', path: `/api/dead-torrent-config/${UNKNOWN_ID}` },
  { method: 'PUT', path: `/api/dead-torrent-config/${UNKNOWN_ID}` },
  { method: 'PUT', path: `/api/orphaned-files-config/${UNKNOWN_ID}` },
  { method: 'GET', path: `/api/unlinked-config/${UNKNOWN_ID}` },
  { method: 'PUT', path: `/api/unlinked-config/${UNKNOWN_ID}` },
  { method: 'GET', path: `/api/seeding-rules/${UNKNOWN_ID}` },
  { method: 'POST', path: `/api/seeding-rules/${UNKNOWN_ID}` },
  { method: 'PUT', path: `/api/seeding-rules/${UNKNOWN_ID}` },
  { method: 'PUT', path: `/api/seeding-rules/${UNKNOWN_ID}/reorder` },
  { method: 'DELETE', path: `/api/seeding-rules/${UNKNOWN_ID}` },
  // Queue rules
  { method: 'GET', path: '/api/queue-rules/stall' },
  { method: 'POST', path: '/api/queue-rules/stall' },
  { method: 'PUT', path: `/api/queue-rules/stall/${UNKNOWN_ID}` },
  { method: 'DELETE', path: `/api/queue-rules/stall/${UNKNOWN_ID}` },
  { method: 'GET', path: '/api/queue-rules/slow' },
  { method: 'POST', path: '/api/queue-rules/slow' },
  { method: 'PUT', path: `/api/queue-rules/slow/${UNKNOWN_ID}` },
  { method: 'DELETE', path: `/api/queue-rules/slow/${UNKNOWN_ID}` },
  // Events and health
  { method: 'GET', path: '/api/events' },
  { method: 'GET', path: `/api/events/${UNKNOWN_ID}` },
  { method: 'GET', path: '/api/events/types' },
  { method: 'GET', path: '/api/events/severities' },
  { method: 'GET', path: '/api/events/timeline' },
  { method: 'GET', path: '/api/health' },
  { method: 'GET', path: `/api/health/${UNKNOWN_ID}` },
  { method: 'POST', path: '/api/health/check' },
  { method: 'POST', path: '/api/health/check-all' },
  { method: 'POST', path: `/api/health/check/${UNKNOWN_ID}` },
  { method: 'GET', path: '/health/detailed' },
  // Jobs
  { method: 'GET', path: '/api/jobs' },
  { method: 'GET', path: '/api/jobs/QueueCleaner' },
  { method: 'POST', path: '/api/jobs/QueueCleaner/start' },
  { method: 'POST', path: '/api/jobs/QueueCleaner/trigger' },
  { method: 'PUT', path: '/api/jobs/QueueCleaner/schedule' },
  // Manual events, status, stats and strikes
  { method: 'GET', path: '/api/ManualEvents' },
  { method: 'GET', path: `/api/ManualEvents/${UNKNOWN_ID}` },
  { method: 'POST', path: `/api/ManualEvents/${UNKNOWN_ID}/resolve` },
  { method: 'POST', path: '/api/ManualEvents/resolve_all' },
  { method: 'GET', path: '/api/ManualEvents/stats' },
  { method: 'GET', path: '/api/ManualEvents/severities' },
  { method: 'GET', path: '/api/status' },
  { method: 'GET', path: '/api/status/download-client' },
  { method: 'GET', path: '/api/status/arrs' },
  { method: 'GET', path: '/api/v2/stats' },
  { method: 'GET', path: '/api/v2/stats/timeline' },
  { method: 'GET', path: '/api/strikes' },
  { method: 'GET', path: '/api/strikes/recent' },
  { method: 'GET', path: '/api/strikes/types' },
  { method: 'DELETE', path: `/api/strikes/${UNKNOWN_ID}` },
];

for (const type of ARR_TYPES) {
  ROUTES.push(
    { method: 'GET', path: `/api/configuration/${type}` },
    { method: 'PUT', path: `/api/configuration/${type}` },
    { method: 'POST', path: `/api/configuration/${type}/instances` },
    { method: 'PUT', path: `/api/configuration/${type}/instances/${UNKNOWN_ID}` },
    { method: 'DELETE', path: `/api/configuration/${type}/instances/${UNKNOWN_ID}` },
    { method: 'POST', path: `/api/configuration/${type}/instances/test` },
  );
}

test.describe('Auth — anonymous route rejection', () => {
  test('every protected route returns 401 without a token while authenticated control succeeds', async ({ api, anonymousApi }) => {
    const control = await api.general.getConfig();
    expect(control.status).toBe(200);

    const publicHealth = await anonymousApi.health.liveness();
    expect(publicHealth.status).toBe(200);

    const failures: string[] = [];
    for (const route of ROUTES) {
      const res = await anonymousApi.client.request(route.path, { method: route.method });
      if (res.status !== 401) {
        failures.push(`${route.method} ${route.path} returned ${res.status}`);
      }
    }

    expect(failures).toEqual([]);
  });
});
