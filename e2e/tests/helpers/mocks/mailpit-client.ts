import { TEST_CONFIG } from '../test-config';

export interface MailAddress {
  Name: string;
  Address: string;
}

export interface MailSummary {
  ID: string;
  Subject: string;
  From: MailAddress;
  To: MailAddress[];
}

export interface MailMessage {
  ID: string;
  Subject: string;
  From: MailAddress;
  To: MailAddress[];
  Text: string;
  HTML: string;
}

/** Mailpit HTTP API: https://mailpit.axllent.org/docs/api-v1/ */
export class MailpitClient {
  constructor(private readonly apiUrl: string = TEST_CONFIG.mocks.mailpitApiUrl) {}

  async reset(): Promise<void> {
    const res = await fetch(`${this.apiUrl}/api/v1/messages`, { method: 'DELETE' });
    if (!res.ok) {
      throw new Error(`Failed to reset Mailpit at ${this.apiUrl}: ${res.status}`);
    }
  }

  async messages(): Promise<MailSummary[]> {
    const res = await fetch(`${this.apiUrl}/api/v1/messages`);
    if (!res.ok) {
      throw new Error(`Failed to list Mailpit messages at ${this.apiUrl}: ${res.status}`);
    }
    const data = await res.json();
    return data.messages ?? [];
  }

  async getMessage(id: string): Promise<MailMessage> {
    const res = await fetch(`${this.apiUrl}/api/v1/message/${id}`);
    if (!res.ok) {
      throw new Error(`Failed to fetch Mailpit message ${id} at ${this.apiUrl}: ${res.status}`);
    }
    return res.json();
  }

  async waitForMessage(
    predicate: (message: MailSummary) => boolean = () => true,
    timeoutMs = 30_000,
  ): Promise<MailSummary> {
    const start = Date.now();
    while (Date.now() - start < timeoutMs) {
      const match = (await this.messages()).find(predicate);
      if (match) {
        return match;
      }
      await new Promise((r) => setTimeout(r, 250));
    }
    throw new Error('Timed out waiting for a Mailpit message');
  }
}
