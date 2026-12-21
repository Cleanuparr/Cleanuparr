import { test as teardown } from '@playwright/test';
import { recreateAppWithEnv } from '../helpers/test-lifecycle';

teardown('recreate app without CLEANUPARR_API_KEY', () => {
  recreateAppWithEnv({ E2E_APP_API_KEY: '' });
});
