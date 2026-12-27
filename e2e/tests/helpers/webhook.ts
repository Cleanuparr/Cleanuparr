import type { LoggedRequest, WireMockClient } from './mocks/wiremock-client';

export interface WebhookPayload {
  eventType: string;
  title: string;
  description: string;
  severity?: string;
  data: Record<string, string>;
  image?: string | null;
  timestamp?: string;
}

export async function webhookPayloads(notify: WireMockClient, path: string): Promise<WebhookPayload[]> {
  const requests: LoggedRequest[] = await notify.findRequests({ method: 'POST', urlPath: path });
  return requests.map((request) => JSON.parse(request.body ?? '{}') as WebhookPayload);
}
