import { test as setup } from '@playwright/test';
import { restartAppAndWait } from '../helpers/test-lifecycle';
import { ENV_API_KEY } from '../api-key-env/env-api-key';

setup('recreate app with CLEANUPARR_API_KEY', async () => {
  await restartAppAndWait({ env: { E2E_APP_API_KEY: ENV_API_KEY } });
});
