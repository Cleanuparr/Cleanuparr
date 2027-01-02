import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { FormField, form } from '@angular/forms/signals';
import { DocumentationService } from '@core/services/documentation.service';
import { NumberInputComponent } from './number-input.component';

@Component({
  imports: [NumberInputComponent],
  template: `<app-number-input
    [value]="value()"
    [min]="min()"
    [max]="max()"
    [step]="step()"
    [offValue]="offValue()"
    [allowDecimals]="allowDecimals()"
    (valueChange)="onChange($event)"
  />`,
})
class HostComponent {
  readonly value = signal<number | null>(null);
  readonly min = signal<number | undefined>(undefined);
  readonly max = signal<number | undefined>(undefined);
  readonly step = signal(1);
  readonly offValue = signal<number | undefined>(undefined);
  readonly allowDecimals = signal(false);
  readonly emissions: (number | null)[] = [];

  onChange(value: number | null): void {
    this.emissions.push(value);
    this.value.set(value);
  }
}

@Component({
  imports: [NumberInputComponent, FormField],
  template: `<app-number-input [formField]="form.count" />`,
})
class FormHostComponent {
  readonly model = signal({ count: 1 as number | null });
  readonly form = form(this.model);
}

describe('NumberInputComponent', () => {
  function setup(): ComponentFixture<HostComponent> {
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
    return fixture;
  }

  function field(fixture: ComponentFixture<HostComponent>): HTMLInputElement {
    return fixture.nativeElement.querySelector('.number-field');
  }

  function button(fixture: ComponentFixture<HostComponent>, label: string): HTMLButtonElement {
    return fixture.nativeElement.querySelector(`.number-btn[aria-label="${label}"]`);
  }

  it('clamps a below-minimum value up and an above-maximum value down on blur', () => {
    const fixture = setup();
    const host = fixture.componentInstance;
    host.min.set(5);
    host.max.set(50);
    host.value.set(1);
    fixture.detectChanges();

    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBe(5);

    host.value.set(100);
    fixture.detectChanges();
    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBe(50);
    expect(host.emissions).toEqual([5, 50]);
  });

  it('rounds a fractional value to a whole number on blur', () => {
    const fixture = setup();
    const host = fixture.componentInstance;
    host.value.set(24.5);
    fixture.detectChanges();

    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBe(25);
    expect(host.emissions).toEqual([25]);

    host.value.set(24.4);
    fixture.detectChanges();
    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBe(24);
    expect(host.emissions).toEqual([25, 24]);
  });

  it('rounds before applying the min and max limits', () => {
    const fixture = setup();
    const host = fixture.componentInstance;
    host.min.set(2);
    host.max.set(10);
    host.value.set(2.6);
    fixture.detectChanges();

    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBe(3);

    host.value.set(9.6);
    fixture.detectChanges();
    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBe(10);

    host.value.set(10.6);
    fixture.detectChanges();
    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBe(10);
    expect(host.emissions).toEqual([3, 10, 10]);

    host.min.set(2.6);
    host.value.set(2.4);
    fixture.detectChanges();
    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBe(2.6);
  });

  it('keeps a fractional value on blur when the field allows decimals', () => {
    const fixture = setup();
    const host = fixture.componentInstance;
    host.allowDecimals.set(true);
    host.step.set(0.1);
    host.value.set(24.5);
    fixture.detectChanges();

    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBe(24.5);
    expect(host.emissions).toEqual([]);
  });

  it('does not emit when blurring a value that is already within range', () => {
    const fixture = setup();
    const host = fixture.componentInstance;
    host.min.set(5);
    host.max.set(50);
    host.value.set(10);
    fixture.detectChanges();

    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.emissions).toEqual([]);
    expect(host.value()).toBe(10);
  });

  it('yields null for an emptied input and the parsed number for typed digits', () => {
    const fixture = setup();
    const host = fixture.componentInstance;
    host.value.set(7);
    fixture.detectChanges();

    const input = field(fixture);
    input.value = '';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    expect(host.value()).toBeNull();

    input.value = '42';
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges();

    expect(host.value()).toBe(42);

    input.value = '';
    input.dispatchEvent(new Event('input'));
    input.dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBeNull();
    expect(host.emissions).toEqual([null, 42, null]);
  });

  it('increments by a fractional step without floating point drift', () => {
    const fixture = setup();
    const host = fixture.componentInstance;
    host.step.set(0.1);
    host.value.set(0.2);
    fixture.detectChanges();

    button(fixture, 'Increase').click();
    fixture.detectChanges();

    expect(host.value()).toBe(0.3);
    expect(host.emissions).toEqual([0.3]);
  });

  it('holds increment and decrement inside the min and max bounds', () => {
    const fixture = setup();
    const host = fixture.componentInstance;
    host.min.set(0);
    host.max.set(3);
    host.value.set(3);
    fixture.detectChanges();

    button(fixture, 'Increase').click();
    fixture.detectChanges();

    expect(host.value()).toBe(3);
    expect(host.emissions).toEqual([]);

    host.value.set(0);
    fixture.detectChanges();
    button(fixture, 'Decrease').click();
    fixture.detectChanges();

    expect(host.value()).toBe(0);
    expect(host.emissions).toEqual([]);
  });

  it('steps between the off value and zero without stopping in the gap', () => {
    const fixture = setup();
    const host = fixture.componentInstance;
    host.min.set(-1);
    host.step.set(0.1);
    host.offValue.set(-1);
    host.value.set(-1);
    fixture.detectChanges();

    button(fixture, 'Increase').click();
    fixture.detectChanges();

    expect(host.value()).toBe(0);

    button(fixture, 'Decrease').click();
    fixture.detectChanges();

    expect(host.value()).toBe(-1);
    expect(host.emissions).toEqual([0, -1]);
  });

  it('steps out of the gap toward the edge the direction points at', () => {
    const fixture = setup();
    const host = fixture.componentInstance;
    host.min.set(-1);
    host.step.set(0.1);
    host.offValue.set(-1);
    host.value.set(-0.4);
    fixture.detectChanges();

    button(fixture, 'Increase').click();
    fixture.detectChanges();

    expect(host.value()).toBe(0);

    host.value.set(-0.4);
    fixture.detectChanges();
    button(fixture, 'Decrease').click();
    fixture.detectChanges();

    expect(host.value()).toBe(-1);
  });

  it('snaps a typed value from inside the gap to the nearer edge on blur', () => {
    const fixture = setup();
    const host = fixture.componentInstance;
    host.min.set(-1);
    host.offValue.set(-1);
    host.value.set(-0.9);
    fixture.detectChanges();

    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBe(-1);

    host.value.set(-0.3);
    fixture.detectChanges();
    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.value()).toBe(0);
    expect(host.emissions).toEqual([-1, 0]);
  });

  it('steps from zero when no value is set and leaves an unbounded value untouched on blur', () => {
    const fixture = setup();
    const host = fixture.componentInstance;

    button(fixture, 'Increase').click();
    fixture.detectChanges();

    expect(host.value()).toBe(1);

    field(fixture).dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(host.emissions).toEqual([1]);
  });

  it('opens the documentation for the configured help key', () => {
    const docs = TestBed.inject(DocumentationService);
    const open = vi.spyOn(docs, 'openFieldDocumentation').mockImplementation(() => undefined);

    const fixture = TestBed.createComponent(NumberInputComponent);
    fixture.componentRef.setInput('label', 'Max Ratio');
    fixture.componentRef.setInput('helpKey', 'download-cleaner:maxRatio');
    fixture.detectChanges();

    fixture.nativeElement.querySelector('.field-help-btn').click();

    expect(open).toHaveBeenCalledWith('download-cleaner', 'maxRatio');

    open.mockClear();
    fixture.componentRef.setInput('helpKey', undefined);
    fixture.detectChanges();
    fixture.componentInstance.onHelpClick(new Event('click'));

    expect(open).not.toHaveBeenCalled();
  });

  it('ignores increment while disabled', () => {
    const fixture = TestBed.createComponent(NumberInputComponent);
    fixture.componentRef.setInput('value', 5);
    fixture.componentRef.setInput('disabled', true);
    fixture.detectChanges();

    fixture.componentInstance.increment();
    fixture.detectChanges();

    expect(fixture.componentInstance.value()).toBe(5);
  });

  it('marks its form field touched on blur', () => {
    const fixture = TestBed.createComponent(FormHostComponent);
    fixture.detectChanges();
    const input: HTMLInputElement = fixture.nativeElement.querySelector('.number-field');

    expect(fixture.componentInstance.form.count().touched()).toBe(false);

    input.dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(fixture.componentInstance.form.count().touched()).toBe(true);
  });

  it('marks its form field touched when a step button is clicked', () => {
    const fixture = TestBed.createComponent(FormHostComponent);
    fixture.detectChanges();
    const decrease: HTMLButtonElement = fixture.nativeElement.querySelector('.number-btn[aria-label="Decrease"]');

    expect(fixture.componentInstance.form.count().touched()).toBe(false);

    decrease.click();
    fixture.detectChanges();

    expect(fixture.componentInstance.form.count().touched()).toBe(true);
  });
});
