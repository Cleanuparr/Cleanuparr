import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { FormField, form } from '@angular/forms/signals';
import { ChipInputComponent } from './chip-input.component';

@Component({
  imports: [ChipInputComponent],
  template: `<app-chip-input [value]="tags()" (valueChange)="onChange($event)" />`,
})
class HostComponent {
  readonly tags = signal(['alpha', 'beta']);
  readonly emissions: string[][] = [];

  onChange(tags: string[]): void {
    this.emissions.push(tags);
    this.tags.set(tags);
  }
}

@Component({
  imports: [ChipInputComponent, FormField],
  template: `<app-chip-input [formField]="form.tags" />`,
})
class FormHostComponent {
  readonly model = signal({ tags: ['alpha', 'beta'] as string[] });
  readonly form = form(this.model);
}

describe('ChipInputComponent', () => {
  function setup(): ComponentFixture<HostComponent> {
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
    return fixture;
  }

  function chips(fixture: ComponentFixture<HostComponent>): string[] {
    return Array.from(fixture.nativeElement.querySelectorAll('.chip')).map((chip) =>
      (chip as HTMLElement).textContent!.replace('×', '').trim(),
    );
  }

  it('renders the initial value without emitting', () => {
    const fixture = setup();

    expect(chips(fixture)).toEqual(['alpha', 'beta']);
    expect(fixture.componentInstance.emissions).toEqual([]);
  });

  it('adds an item on Enter and removes one on the chip button', () => {
    const fixture = setup();
    const input: HTMLInputElement = fixture.nativeElement.querySelector('.chip-input');

    input.value = 'gamma';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
    fixture.detectChanges();

    expect(chips(fixture)).toEqual(['alpha', 'beta', 'gamma']);

    (fixture.nativeElement.querySelector('.chip__remove') as HTMLButtonElement).click();
    fixture.detectChanges();

    expect(chips(fixture)).toEqual(['beta', 'gamma']);
    expect(fixture.componentInstance.emissions).toEqual([
      ['alpha', 'beta', 'gamma'],
      ['beta', 'gamma'],
    ]);
  });

  it('marks its form field touched on blur', () => {
    const fixture = TestBed.createComponent(FormHostComponent);
    fixture.detectChanges();
    const input: HTMLInputElement = fixture.nativeElement.querySelector('input');

    input.dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(fixture.componentInstance.form.tags().touched()).toBe(true);
  });

  it('marks its form field touched when a chip is removed', () => {
    const fixture = TestBed.createComponent(FormHostComponent);
    fixture.detectChanges();
    const remove = fixture.nativeElement.querySelector('.chip__remove') as HTMLButtonElement;

    expect(fixture.componentInstance.form.tags().touched()).toBe(false);

    remove.click();
    fixture.detectChanges();

    expect(fixture.componentInstance.form.tags().touched()).toBe(true);
    expect(fixture.nativeElement.querySelectorAll('.chip')).toHaveLength(1);
  });

  it('marks its form field touched when Backspace removes the last chip', () => {
    const fixture = TestBed.createComponent(FormHostComponent);
    fixture.detectChanges();
    const input: HTMLInputElement = fixture.nativeElement.querySelector('input');

    expect(fixture.componentInstance.form.tags().touched()).toBe(false);

    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Backspace' }));
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelectorAll('.chip')).toHaveLength(1);
    expect(fixture.componentInstance.form.tags().touched()).toBe(true);
  });
});
