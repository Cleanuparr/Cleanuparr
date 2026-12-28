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
});
