import { ComponentFixture, TestBed } from '@angular/core/testing';
import { PasswordPromptService } from '@core/services/password-prompt.service';
import { PasswordPromptDialogComponent } from './password-prompt-dialog.component';

describe('PasswordPromptDialogComponent', () => {
  let fixture: ComponentFixture<PasswordPromptDialogComponent>;
  let prompt: PasswordPromptService;

  beforeEach(() => {
    fixture = TestBed.createComponent(PasswordPromptDialogComponent);
    document.body.appendChild(fixture.nativeElement);
    prompt = TestBed.inject(PasswordPromptService);
    fixture.detectChanges();
  });

  afterEach(() => {
    prompt.cancel();
    fixture.nativeElement.remove();
  });

  function input(): HTMLInputElement {
    return fixture.nativeElement.querySelector('input') as HTMLInputElement;
  }

  function buttons(): HTMLButtonElement[] {
    return Array.from(fixture.nativeElement.querySelectorAll('.password-prompt__footer button'));
  }

  function typedPassword(): string {
    const component = fixture.componentInstance as unknown as {
      passwordForm: { password: () => { value: () => string } };
    };
    return component.passwordForm.password().value();
  }

  function type(value: string): void {
    const field = input();
    field.value = value;
    field.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  }

  it('renders nothing until a prompt opens', () => {
    expect(fixture.nativeElement.querySelector('.password-prompt-backdrop')).toBeNull();
  });

  it('focuses the password input and submits the entered password', async () => {
    const result = prompt.prompt({ title: 'Confirm password', message: 'Enter your password.' });
    fixture.detectChanges();
    await fixture.whenStable();

    const dialog: HTMLElement = fixture.nativeElement.querySelector('[role="dialog"]');
    expect(dialog.getAttribute('aria-labelledby')).toBe(
      fixture.nativeElement.querySelector('.password-prompt__title').id,
    );
    expect(dialog.getAttribute('aria-describedby')).toBe(
      fixture.nativeElement.querySelector('.password-prompt__message').id,
    );
    expect(input().type).toBe('password');
    expect(document.activeElement).toBe(input());
    expect(buttons()[1].disabled).toBe(true);

    type('s3cret');
    expect(buttons()[1].disabled).toBe(false);
    buttons()[1].click();
    fixture.detectChanges();

    await expect(result).resolves.toBe('s3cret');
    expect(fixture.nativeElement.querySelector('.password-prompt-backdrop')).toBeNull();
    expect(typedPassword()).toBe('');
  });

  it('shows the error from a wrong password', async () => {
    void prompt.prompt({ error: 'Invalid password' });
    fixture.detectChanges();
    await fixture.whenStable();

    expect(fixture.nativeElement.querySelector('.input-error').textContent).toContain(
      'Invalid password',
    );
  });

  it('submits on Enter in the password field', async () => {
    const result = prompt.prompt();
    fixture.detectChanges();
    await fixture.whenStable();

    type('s3cret');
    input().dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));

    await expect(result).resolves.toBe('s3cret');
  });

  it('cancels on Escape and clears the typed password', async () => {
    const result = prompt.prompt();
    fixture.detectChanges();
    await fixture.whenStable();
    type('s3cret');

    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    fixture.detectChanges();

    await expect(result).resolves.toBeNull();
    expect(fixture.nativeElement.querySelector('.password-prompt-backdrop')).toBeNull();
    expect(typedPassword()).toBe('');
  });

  it('cancels on backdrop click and leaves the footer Cancel button working', async () => {
    const first = prompt.prompt();
    fixture.detectChanges();
    await fixture.whenStable();
    type('backdrop-secret');
    (fixture.nativeElement.querySelector('.password-prompt-backdrop') as HTMLElement).click();
    fixture.detectChanges();
    await expect(first).resolves.toBeNull();
    expect(typedPassword()).toBe('');

    const second = prompt.prompt();
    fixture.detectChanges();
    await fixture.whenStable();
    type('button-secret');
    buttons()[0].click();
    fixture.detectChanges();
    await expect(second).resolves.toBeNull();
    expect(typedPassword()).toBe('');
  });

  it('clears the typed password when the prompt is cancelled externally', async () => {
    const result = prompt.prompt();
    fixture.detectChanges();
    await fixture.whenStable();
    type('s3cret');

    prompt.cancel();
    fixture.detectChanges();

    await expect(result).resolves.toBeNull();
    expect(typedPassword()).toBe('');
  });

  it('clears the previous password when prompted again', async () => {
    const first = prompt.prompt();
    fixture.detectChanges();
    await fixture.whenStable();
    type('first-secret');
    buttons()[1].click();
    fixture.detectChanges();
    await expect(first).resolves.toBe('first-secret');

    const second = prompt.prompt({ error: 'Invalid password' });
    fixture.detectChanges();
    await fixture.whenStable();

    expect(input().value).toBe('');
    expect(buttons()[1].disabled).toBe(true);
    prompt.cancel();
    await expect(second).resolves.toBeNull();
  });
});
