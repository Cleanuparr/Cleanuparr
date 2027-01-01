import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { SelectComponent, SelectOption } from './select.component';

const OPTIONS: SelectOption[] = [
  { label: 'Apple', value: 'apple' },
  { label: 'Banana', value: 'banana', disabled: true },
  { label: 'Cherry', value: 'cherry' },
  { label: 'Cranberry', value: 'cranberry' },
];

@Component({
  imports: [SelectComponent],
  template: `<app-select label="Fruit" [options]="options()" [(value)]="value" error="Nope" />`,
})
class HostComponent {
  readonly options = signal(OPTIONS);
  readonly value = signal<unknown>('apple');
}

describe('SelectComponent keyboard', () => {
  let fixture: ComponentFixture<HostComponent>;

  beforeEach(() => {
    fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
  });

  function trigger(): HTMLButtonElement {
    return fixture.nativeElement.querySelector('.select-trigger');
  }

  function press(key: string): void {
    trigger().dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
    fixture.detectChanges();
  }

  function activeLabel(): string {
    return fixture.nativeElement.querySelector('.select-option--active')?.textContent.trim();
  }

  it('opens on ArrowDown with the selected option active', () => {
    press('ArrowDown');

    expect(trigger().getAttribute('aria-expanded')).toBe('true');
    expect(activeLabel()).toBe('Apple');
    expect(trigger().getAttribute('aria-activedescendant')).toMatch(/-option-0$/);
  });

  it('skips disabled options when moving with the arrow keys', () => {
    press('ArrowDown');
    press('ArrowDown');

    expect(activeLabel()).toBe('Cherry');
  });

  it('selects the active option on Enter and closes', () => {
    press('ArrowDown');
    press('ArrowDown');
    press('Enter');

    expect(fixture.componentInstance.value()).toBe('cherry');
    expect(trigger().getAttribute('aria-expanded')).toBe('false');
  });

  it('jumps to the last option with End', () => {
    press('ArrowDown');
    press('End');

    expect(activeLabel()).toBe('Cranberry');
  });

  it('moves to the option matching typed letters', () => {
    press('c');
    press('r');

    expect(activeLabel()).toBe('Cranberry');
  });

  it('closes on Escape without changing the value', () => {
    press('ArrowDown');
    press('ArrowDown');
    press('Escape');

    expect(trigger().getAttribute('aria-expanded')).toBe('false');
    expect(fixture.componentInstance.value()).toBe('apple');
  });

  it('flags the trigger invalid and links the error message', () => {
    const error: HTMLElement = fixture.nativeElement.querySelector('.select-error');

    expect(trigger().getAttribute('aria-invalid')).toBe('true');
    expect(trigger().getAttribute('aria-describedby')).toBe(error.id);
  });

  it('moves the active option back into range when the options shrink while open', () => {
    press('ArrowDown');
    press('End');
    fixture.componentInstance.options.set(OPTIONS.slice(0, 3));
    fixture.detectChanges();

    expect(activeLabel()).toBe('Cherry');
    const active = trigger().getAttribute('aria-activedescendant')!;
    expect(fixture.nativeElement.querySelector(`#${active}`)).not.toBeNull();

    press('Enter');

    expect(fixture.componentInstance.value()).toBe('cherry');
  });

  function pressEvent(key: string, init: KeyboardEventInit = {}): KeyboardEvent {
    const event = new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init });
    trigger().dispatchEvent(event);
    fixture.detectChanges();
    return event;
  }

  function isOpen(): boolean {
    return trigger().getAttribute('aria-expanded') === 'true';
  }

  it('closes on Tab while open', () => {
    press('ArrowDown');
    press('Tab');

    expect(isOpen()).toBe(false);
  });

  it('keeps the focus on the trigger when the list is pressed', () => {
    trigger().click();
    fixture.detectChanges();
    const list: HTMLElement = fixture.nativeElement.querySelector('[role="listbox"]');
    const press = new MouseEvent('mousedown', { bubbles: true, cancelable: true });
    list.dispatchEvent(press);

    expect(press.defaultPrevented).toBe(true);
    expect(document.activeElement).toBe(trigger());
  });

  it('leaves Escape alone while closed', () => {
    expect(pressEvent('Escape').defaultPrevented).toBe(false);
  });

  it('moves to the previous enabled option on ArrowUp', () => {
    press('ArrowDown');
    press('ArrowDown');
    press('ArrowUp');

    expect(activeLabel()).toBe('Apple');
  });

  it('stays put on ArrowUp at the first and ArrowDown at the last enabled option', () => {
    press('ArrowDown');
    press('ArrowUp');
    expect(activeLabel()).toBe('Apple');

    press('End');
    press('ArrowDown');
    expect(activeLabel()).toBe('Cranberry');
  });

  it('opens on ArrowUp while closed', () => {
    const event = pressEvent('ArrowUp');

    expect(isOpen()).toBe(true);
    expect(event.defaultPrevented).toBe(true);
  });

  it('jumps to the first enabled option on Home', () => {
    press('ArrowDown');
    press('End');
    press('Home');

    expect(activeLabel()).toBe('Apple');
  });

  it('ignores Home and End while closed without preventing default', () => {
    expect(pressEvent('Home').defaultPrevented).toBe(false);
    expect(pressEvent('End').defaultPrevented).toBe(false);
    expect(isOpen()).toBe(false);
  });

  it('opens on Enter and on Space while closed', () => {
    press('Enter');
    expect(isOpen()).toBe(true);

    press('Escape');
    expect(isOpen()).toBe(false);

    press(' ');
    expect(isOpen()).toBe(true);
  });

  it('does not typeahead on modified or non-character keys', () => {
    pressEvent('c', { ctrlKey: true });
    pressEvent('c', { metaKey: true });
    pressEvent('Shift');

    expect(isOpen()).toBe(false);
  });
});
