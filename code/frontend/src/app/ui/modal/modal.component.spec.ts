import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { SelectComponent } from '@ui/select/select.component';
import { ModalComponent } from './modal.component';

@Component({
  imports: [ModalComponent, SelectComponent],
  template: `
    <button class="opener">Open</button>
    <app-modal [title]="title()" [(visible)]="visible">
      <input class="first" />
      <app-select [options]="[{ label: 'One', value: 1 }]" />
      <button modal-footer class="save">Save</button>
    </app-modal>
  `,
})
class HostComponent {
  readonly visible = signal(false);
  readonly title = signal('Edit');
}

describe('ModalComponent', () => {
  let fixture: ComponentFixture<HostComponent>;

  beforeEach(() => {
    fixture = TestBed.createComponent(HostComponent);
    document.body.appendChild(fixture.nativeElement);
    fixture.detectChanges();
  });

  afterEach(() => {
    fixture.nativeElement.remove();
  });

  async function open(): Promise<void> {
    const opener: HTMLButtonElement = fixture.nativeElement.querySelector('.opener');
    opener.focus();
    fixture.componentInstance.visible.set(true);
    fixture.detectChanges();
    await fixture.whenStable();
  }

  it('moves focus to the first control in the body on open', async () => {
    await open();

    expect(document.activeElement).toBe(fixture.nativeElement.querySelector('.first'));
  });

  it('gives each modal its own title id and points the dialog at it', async () => {
    await open();

    const dialog: HTMLElement = fixture.nativeElement.querySelector('[role="dialog"]');
    const title: HTMLElement = fixture.nativeElement.querySelector('.modal__title');
    expect(title.id).toMatch(/^modal-title-\d+$/);
    expect(dialog.getAttribute('aria-labelledby')).toBe(title.id);
  });

  it('omits aria-labelledby when there is no title', async () => {
    fixture.componentInstance.title.set('');
    await open();

    const dialog: HTMLElement = fixture.nativeElement.querySelector('[role="dialog"]');
    expect(dialog.hasAttribute('aria-labelledby')).toBe(false);
  });

  it('returns focus to the opener on close', async () => {
    await open();

    fixture.componentInstance.visible.set(false);
    fixture.detectChanges();
    await fixture.whenStable();

    expect(document.activeElement).toBe(fixture.nativeElement.querySelector('.opener'));
  });

  it('stays open when Escape closes an open select, and closes on the next Escape', async () => {
    await open();
    const trigger: HTMLElement = fixture.nativeElement.querySelector('.select-trigger');
    const pressEscape = (): void => {
      trigger.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true, cancelable: true }));
      fixture.detectChanges();
    };
    trigger.click();
    fixture.detectChanges();

    pressEscape();
    expect(trigger.getAttribute('aria-expanded')).toBe('false');
    expect(fixture.componentInstance.visible()).toBe(true);

    pressEscape();
    expect(fixture.componentInstance.visible()).toBe(false);
  });

  it('stays open when Escape closes a select whose button got no focus from the click', async () => {
    await open();
    const trigger: HTMLElement = fixture.nativeElement.querySelector('.select-trigger');
    trigger.click();
    fixture.detectChanges();

    document.activeElement?.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    fixture.detectChanges();

    expect(trigger.getAttribute('aria-expanded')).toBe('false');
    expect(fixture.componentInstance.visible()).toBe(true);
  });
});
