import { TestBed } from '@angular/core/testing';
import { PasswordPromptService } from './password-prompt.service';

describe('PasswordPromptService', () => {
  let service: PasswordPromptService;

  beforeEach(() => {
    TestBed.configureTestingModule({});
    service = TestBed.inject(PasswordPromptService);
  });

  afterEach(() => {
    service.cancel();
  });

  it('resolves a displaced prompt with null before showing the new one', async () => {
    const first = service.prompt({ message: 'First' });
    const second = service.prompt({ message: 'Second' });

    await expect(first).resolves.toBeNull();
    expect(service.state()?.message).toBe('Second');

    service.submit('secret');

    await expect(second).resolves.toBe('secret');
    expect(service.state()).toBeNull();
  });

  it('resolves the current prompt with null when cancelled', async () => {
    const pending = service.prompt();

    service.cancel();

    await expect(pending).resolves.toBeNull();
    expect(service.state()).toBeNull();
  });

  it('cancels the prompt owned by the given owner', async () => {
    const owner = {};
    const pending = service.prompt({}, owner);

    service.cancel(owner);

    await expect(pending).resolves.toBeNull();
    expect(service.state()).toBeNull();
  });

  it('leaves a prompt opened by another owner open', async () => {
    const owner = {};
    const otherOwner = {};
    const pending = service.prompt({}, owner);

    service.cancel(otherOwner);

    expect(service.state()).not.toBeNull();
    service.submit('secret');
    await expect(pending).resolves.toBe('secret');
  });
});
