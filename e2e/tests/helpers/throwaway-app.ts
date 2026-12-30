import { spawnSync, execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';
import { mkdtempSync, realpathSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { appImage } from './test-lifecycle';

const CONTAINER_PORT = 11011;

export class ThrowawayApp {
  private readonly name = `cleanuparr-startup-${randomUUID()}`;
  private readonly configDir = realpathSync(mkdtempSync(join(tmpdir(), 'cleanuparr-startup-e2e-')));

  get url(): string {
    // Docker picks a new host port on every start.
    const mapping = execFileSync('docker', ['port', this.name, `${CONTAINER_PORT}/tcp`], {
      encoding: 'utf8',
      env: process.env,
      stdio: ['ignore', 'pipe', 'pipe'],
    })
      .trim()
      .split('\n')[0];
    const port = mapping.slice(mapping.lastIndexOf(':') + 1);
    return `http://127.0.0.1:${port}`;
  }

  get configPath(): string {
    return this.configDir;
  }

  start(): void {
    // The host user owns the mounted config folder, so run the app with the same ids.
    const uid = process.getuid?.() ?? 1000;
    const gid = process.getgid?.() ?? 1000;

    execFileSync(
      'docker',
      [
        'create',
        '--name',
        this.name,
        '--publish',
        `127.0.0.1::${CONTAINER_PORT}`,
        '--mount',
        `type=bind,source=${this.configDir},target=/config`,
        '--env',
        `PUID=${uid}`,
        '--env',
        `PGID=${gid}`,
        '--env',
        'TZ=UTC',
        appImage(),
      ],
      { encoding: 'utf8', env: process.env, stdio: ['ignore', 'pipe', 'pipe'] },
    );

    this.restart();
  }

  restart(): void {
    execFileSync('docker', ['start', this.name], {
      env: process.env,
      stdio: 'ignore',
    });
  }

  stop(): void {
    execFileSync('docker', ['stop', '--time', '10', this.name], {
      env: process.env,
      stdio: 'ignore',
    });
  }

  logs(): string {
    const result = spawnSync('docker', ['logs', this.name], {
      encoding: 'utf8',
      env: process.env,
      maxBuffer: 10 * 1024 * 1024,
    });
    return `${result.stdout ?? ''}${result.stderr ?? ''}`;
  }

  dispose(): void {
    try {
      execFileSync('docker', ['rm', '-f', this.name], {
        env: process.env,
        stdio: 'ignore',
      });
    } catch {
      // Container was never created or is already gone.
    }

    rmSync(this.configDir, { recursive: true, force: true });
  }
}

export async function waitForHealthy(app: ThrowawayApp, timeoutMs = 90_000): Promise<void> {
  const deadline = Date.now() + timeoutMs;

  while (Date.now() < deadline) {
    try {
      const response = await fetch(`${app.url}/health`);
      if (response.ok) {
        return;
      }
    } catch {
      // Not listening yet.
    }

    await new Promise((resolve) => setTimeout(resolve, 500));
  }

  throw new Error(`Throwaway app did not become healthy within ${timeoutMs}ms.\n${app.logs()}`);
}
