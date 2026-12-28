import { TEST_CONFIG } from './test-config';

export const CURRENT_PASSWORD_HEADER = 'X-Current-Password';

export function currentPasswordHeaders(
  password: string = TEST_CONFIG.adminPassword,
): Record<string, string> {
  return { [CURRENT_PASSWORD_HEADER]: encodeURIComponent(password) };
}
