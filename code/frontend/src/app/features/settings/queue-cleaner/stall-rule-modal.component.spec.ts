import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { QueueCleanerApi } from '@core/api/queue-cleaner.api';
import { StallRuleModalComponent } from './stall-rule-modal.component';

@Component({
  imports: [StallRuleModalComponent],
  template: `<app-stall-rule-modal [rule]="null" [(visible)]="visible" (saved)="savedCount = savedCount + 1" />`,
})
class HostComponent {
  readonly visible = signal(true);
  savedCount = 0;
}

interface Setup {
  fixture: ComponentFixture<HostComponent>;
  host: HostComponent;
  modal: StallRuleModalComponent;
}

describe('StallRuleModalComponent', () => {
  function setup(): Setup {
    TestBed.configureTestingModule({
      providers: [{ provide: QueueCleanerApi, useValue: { createStallRule: vi.fn(), updateStallRule: vi.fn() } }],
    });
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
    return { fixture, host: fixture.componentInstance, modal: fixture.debugElement.children[0].componentInstance };
  }

  function numberField(fixture: ComponentFixture<HostComponent>, label: string): HTMLInputElement {
    const wrapper = Array.from(fixture.nativeElement.querySelectorAll('app-number-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes(label))!;
    return wrapper.querySelector('.number-field')!;
  }

  it('does not save an invalid rule', () => {
    const { fixture, host, modal } = setup();

    modal.save();
    fixture.detectChanges();

    expect(host.savedCount).toBe(0);
    expect(modal.form.name().touched()).toBe(true);
  });

  it('shows the completion range error when only the minimum changes', () => {
    const { fixture, modal } = setup();
    modal.form.maxCompletion().value.set(50);
    modal.form.minCompletion().value.set(70);
    fixture.detectChanges();

    expect(fixture.nativeElement.querySelector('.number-error')).toBeNull();

    numberField(fixture, 'Min Completion').dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    expect(modal.completionError()).toBeTruthy();
    expect(fixture.nativeElement.querySelector('.number-error')).not.toBeNull();
  });
});
