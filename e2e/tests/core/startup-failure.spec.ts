import { execFileSync, spawnSync } from 'node:child_process';
import * as fs from 'node:fs';
import * as os from 'node:os';
import * as path from 'node:path';
import { expect, test } from '@playwright/test';
import { appImage } from '../helpers/test-lifecycle';

const COMPOSE_FILE = 'docker-compose.e2e.yml';
const STARTUP_TIMEOUT_MS = 60_000;
const HEALTH_PORT = 11011;

const containers: string[] = [];
let containerCounter = 0;

test.beforeEach(() => {
  test.setTimeout(90_000);
});

function docker(args: string[]): string {
  return execFileSync('docker', args, {
    encoding: 'utf8',
    env: process.env,
    stdio: ['ignore', 'pipe', 'pipe'],
  }).trim();
}

function createContainer(options: { env?: Record<string, string>; networkContainer?: string } = {}): string {
  const name = `cleanuparr-startup-${process.pid}-${Date.now()}-${++containerCounter}`;
  const args = ['create', '--name', name, '-v', '/config'];

  if (options.networkContainer) {
    args.push('--network', `container:${options.networkContainer}`);
  }

  for (const [key, value] of Object.entries(options.env ?? {})) {
    args.push('-e', `${key}=${value}`);
  }

  args.push(appImage());
  docker(args);
  containers.push(name);
  return name;
}

function inspect(name: string, format: string): string {
  return docker(['inspect', '--format', format, name]);
}

function containerLogs(name: string): string {
  const result = spawnSync('docker', ['logs', name], { encoding: 'utf8', env: process.env });
  return `${result.stdout ?? ''}${result.stderr ?? ''}`;
}

async function waitForExit(name: string, timeoutMs = STARTUP_TIMEOUT_MS): Promise<{ exitCode: number; logs: string }> {
  const deadline = Date.now() + timeoutMs;

  while (Date.now() < deadline) {
    const status = inspect(name, '{{.State.Status}}');
    if (status === 'exited' || status === 'dead') {
      const exitCode = Number(inspect(name, '{{.State.ExitCode}}'));
      return { exitCode, logs: containerLogs(name) };
    }
    await new Promise((resolve) => setTimeout(resolve, 500));
  }

  throw new Error(`Container ${name} did not stop within ${timeoutMs}ms.\n${containerLogs(name)}`);
}

async function waitForHealthy(name: string, timeoutMs = STARTUP_TIMEOUT_MS): Promise<void> {
  const deadline = Date.now() + timeoutMs;

  while (Date.now() < deadline) {
    if (inspect(name, '{{.State.Status}}') !== 'running') {
      throw new Error(`Container ${name} stopped before becoming healthy.\n${containerLogs(name)}`);
    }

    const probe = spawnSync('docker', ['exec', name, 'curl', '-fsS', '-m', '5', `http://localhost:${HEALTH_PORT}/health`], {
      encoding: 'utf8',
      env: process.env,
    });
    if (probe.status === 0) {
      return;
    }
    await new Promise((resolve) => setTimeout(resolve, 1_000));
  }

  throw new Error(`Container ${name} did not become healthy within ${timeoutMs}ms.\n${containerLogs(name)}`);
}

function sharedAppContainerId(): string {
  const containerId = docker(['compose', '-f', COMPOSE_FILE, 'ps', '-q', 'app']);
  if (!containerId) {
    throw new Error('The shared app container is not running.');
  }
  return containerId;
}

function sharedAppPort(containerId: string): string {
  // The shared app binds its PORT env, not the image default.
  const env = docker(['inspect', '--format', '{{range .Config.Env}}{{println .}}{{end}}', containerId]);
  const port = env
    .split(/\r?\n/)
    .find((line) => line.startsWith('PORT='));
  return port ? port.slice('PORT='.length) : String(HEALTH_PORT);
}

test.afterEach(() => {
  for (const name of containers.splice(0)) {
    spawnSync('docker', ['rm', '-v', '-f', name], { encoding: 'utf8', env: process.env });
  }
});

test.describe('Core: startup failures', () => {
  test('broken cleanuparr.json stops the container with an error', async () => {
    const tempDir = fs.mkdtempSync(path.join(os.tmpdir(), 'cleanuparr-startup-'));

    try {
      const configFile = path.join(tempDir, 'cleanuparr.json');
      fs.writeFileSync(configFile, '{ "broken":');

      const name = createContainer();
      docker(['cp', configFile, `${name}:/config/cleanuparr.json`]);
      docker(['start', name]);

      const { exitCode, logs } = await waitForExit(name);
      expect(exitCode, logs).not.toBe(0);
      expect(logs).toContain('cleanuparr.json');
      expect(logs).toMatch(/parse|invalid/i);
    } finally {
      fs.rmSync(tempDir, { recursive: true, force: true });
    }
  });

  test('a corrupt users.db stops the container with an error', async () => {
    const tempDir = fs.mkdtempSync(path.join(os.tmpdir(), 'cleanuparr-startup-'));

    try {
      const dbFile = path.join(tempDir, 'users.db');
      fs.writeFileSync(dbFile, Buffer.alloc(4096, 0x5a));

      const name = createContainer();
      docker(['cp', dbFile, `${name}:/config/users.db`]);
      docker(['start', name]);

      const { exitCode, logs } = await waitForExit(name);
      expect(exitCode, logs).not.toBe(0);
      expect(logs).toMatch(/not a database/i);
    } finally {
      fs.rmSync(tempDir, { recursive: true, force: true });
    }
  });

  test('an occupied port stops the container with an error', async () => {
    const sharedContainerId = sharedAppContainerId();
    const port = sharedAppPort(sharedContainerId);
    const name = createContainer({
      env: { PORT: port },
      networkContainer: sharedContainerId,
    });
    docker(['start', name]);

    const { exitCode, logs } = await waitForExit(name);
    expect(exitCode, logs).not.toBe(0);
    expect(logs).toMatch(/address already in use|failed to bind/i);
  });

  test('an invalid BASE_PATH stops the container with an error', async () => {
    const name = createContainer({ env: { BASE_PATH: '/invalid/path.' } });
    docker(['start', name]);

    const { exitCode, logs } = await waitForExit(name);
    expect(exitCode, logs).not.toBe(0);
    expect(logs).toMatch(/invalid BASE_PATH/i);
  });

  test('a normal container becomes healthy and stops cleanly', async () => {
    const name = createContainer();
    docker(['start', name]);
    await waitForHealthy(name);

    const stop = spawnSync('docker', ['stop', name], { encoding: 'utf8', env: process.env });
    expect(stop.status, `${stop.stdout}${stop.stderr}`).toBe(0);
    expect(inspect(name, '{{.State.Status}}')).toBe('exited');
    expect(Number(inspect(name, '{{.State.ExitCode}}'))).toBe(0);
  });
});
