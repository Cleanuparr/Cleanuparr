export const CURRENT_PASSWORD_HEADER = 'X-Current-Password';

export function currentPasswordHeaders(password: string): Record<string, string> {
  return { [CURRENT_PASSWORD_HEADER]: encodeURIComponent(password) };
}
