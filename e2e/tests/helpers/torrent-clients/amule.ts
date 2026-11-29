import { createHash, randomBytes } from 'node:crypto';
import { pollUntilOk } from './types';

export interface AmuleDownloadItem {
  hash: string;
  name: string;
  status: string;
  speed_bytes_per_second: number;
  sources: { total: number; unavailable: number };
}

/** Without a limit the API returns only the first 100 rows. */
const WHOLE_COLLECTION = 'limit=1000000000';

/**
 * Kept out of ALL_CLIENTS: aMule is not a torrent client.
 * The container is offline, so every added link stalls with no sources.
 */
export class AmuleDriver {
  readonly password: string;
  private readonly host: string;
  private token: string | undefined;
  private loginPromise: Promise<string> | undefined;

  constructor(host = 'http://localhost:4711', password = 'adminadmin') {
    this.host = host;
    this.password = password;
  }

  get cleanuparrHost(): string {
    return this.host;
  }

  async ready(): Promise<void> {
    await pollUntilOk(
      async () => {
        const res = await fetch(`${this.host}/api/v1/health`);
        const health = (await res.json()) as { ec_connected?: boolean; snapshot_ready?: boolean };
        return res.ok && health.ec_connected === true && health.snapshot_ready === true;
      },
      { label: 'aMule API' },
    );
  }

  /** aMule may refuse a cancelled hash, so every test uses its own. */
  randomHash(): string {
    return randomBytes(16).toString('hex').toUpperCase();
  }

  /** The download id as an *arr bridge reports it when it passes the hash through. */
  hashId(hash: string): string {
    return hash.toLowerCase();
  }

  /** The download id as a bridge reports it when it pads the hash to 40 characters. */
  paddedHashId(hash: string): string {
    return `${hash.toLowerCase()}00000000`;
  }

  /** The download id as a bridge reports it when it hashes the ed2k hash into a SHA-1. */
  sha1Id(hash: string): string {
    return createHash('sha1').update(hash.toLowerCase()).digest('hex');
  }

  /** Queues an ed2k link. The size is only metadata here, nothing is transferred. */
  async addEd2kLink(input: { hash: string; name: string; size?: number }): Promise<void> {
    const link = `ed2k://|file|${input.name}|${input.size ?? 1_048_576}|${input.hash.toUpperCase()}|/`;
    await this.request('POST', 'downloads', { links: [link], category_index: 0 });
  }

  async listDownloads(): Promise<AmuleDownloadItem[]> {
    const body = (await this.request('GET', `downloads?status=all&${WHOLE_COLLECTION}`)) as { downloads: AmuleDownloadItem[] };
    return body.downloads;
  }

  async findDownload(hash: string): Promise<AmuleDownloadItem | undefined> {
    return (await this.listDownloads()).find((d) => d.hash.toLowerCase() === hash.toLowerCase());
  }

  async waitForDownload(hash: string, timeoutMs = 30_000): Promise<AmuleDownloadItem> {
    let found: AmuleDownloadItem | undefined;
    await pollUntilOk(
      async () => {
        found = await this.findDownload(hash);
        return found !== undefined;
      },
      { label: `aMule download ${hash}`, timeoutMs, intervalMs: 500 },
    );
    return found!;
  }

  async pause(hash: string): Promise<void> {
    await this.request('PATCH', `downloads/${hash.toLowerCase()}`, { action: 'pause' });
  }

  async deleteDownload(hash: string): Promise<void> {
    await this.request('DELETE', `downloads/${hash.toLowerCase()}`);
  }

  /** Cancels every active download so a re-run starts clean. */
  async clearAll(): Promise<void> {
    const downloads = await this.listDownloads();
    await Promise.all(
      downloads.map((d) =>
        this.deleteDownload(d.hash).catch((error: Error) => {
          if (!error.message.includes('failed: 404')) {
            throw error;
          }
        }),
      ),
    );
  }

  /** Shares one login across concurrent callers to stay under amuleapi's per-IP rate limit. */
  private getToken(): Promise<string> {
    if (this.token !== undefined) {
      return Promise.resolve(this.token);
    }
    this.loginPromise ??= this.login().finally(() => {
      this.loginPromise = undefined;
    });
    return this.loginPromise;
  }

  private async login(): Promise<string> {
    const res = await fetch(`${this.host}/api/v1/auth/login?include_token=true`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ password: this.password }),
    });
    if (!res.ok) {
      throw new Error(`aMule login failed: ${res.status} ${await res.text()}`);
    }
    this.token = ((await res.json()) as { token: string }).token;
    return this.token;
  }

  private async request(method: string, path: string, body?: unknown): Promise<unknown> {
    for (let attempt = 0; attempt < 2; attempt++) {
      const token = await this.getToken();
      const res = await fetch(`${this.host}/api/v1/${path}`, {
        method,
        headers: {
          Authorization: `Bearer ${token}`,
          ...(body === undefined ? {} : { 'Content-Type': 'application/json' }),
        },
        body: body === undefined ? undefined : JSON.stringify(body),
      });
      if (res.status === 401 && attempt === 0) {
        if (this.token === token) {
          this.token = undefined;
        }
        continue;
      }
      if (!res.ok) {
        throw new Error(`aMule ${method} ${path} failed: ${res.status} ${await res.text()}`);
      }
      const text = await res.text();
      return text ? JSON.parse(text) : undefined;
    }
    throw new Error(`aMule ${method} ${path}: unreachable`);
  }
}
