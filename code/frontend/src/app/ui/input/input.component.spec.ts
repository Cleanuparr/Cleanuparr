import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { InputComponent } from './input.component';

@Component({
  imports: [InputComponent],
  template: `<app-input label="Name" [error]="error()" [hint]="hint()" />`,
})
class HostComponent {
  readonly error = signal<string | undefined>(undefined);
  readonly hint = signal<string | undefined>('Shown to users');
}

describe('InputComponent', () => {
  let fixture: ComponentFixture<HostComponent>;

  beforeEach(() => {
    fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
  });

  function field(): HTMLInputElement {
    return fixture.nativeElement.querySelector('input');
  }

  it('describes the field by its hint when there is no error', () => {
    const hint: HTMLElement = fixture.nativeElement.querySelector('.input-hint');

    expect(field().getAttribute('aria-describedby')).toBe(hint.id);
    expect(field().hasAttribute('aria-invalid')).toBe(false);
  });

  it('marks the field invalid and describes it by the error message', () => {
    fixture.componentInstance.error.set('Required');
    fixture.detectChanges();

    const error: HTMLElement = fixture.nativeElement.querySelector('.input-error');
    expect(field().getAttribute('aria-invalid')).toBe('true');
    expect(field().getAttribute('aria-describedby')).toBe(error.id);
  });

  it('drops aria-describedby when there is nothing to describe', () => {
    fixture.componentInstance.hint.set(undefined);
    fixture.detectChanges();

    expect(field().hasAttribute('aria-describedby')).toBe(false);
  });
});
