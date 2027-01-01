import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { QueueCleanerApi } from '@core/api/queue-cleaner.api';
import { QueueRuleContentType, TorrentPrivacyType } from '@shared/models/enums';
import { SlowRule } from '@shared/models/queue-rule.model';
import { SlowRuleModalComponent } from './slow-rule-modal.component';

@Component({
  imports: [SlowRuleModalComponent],
  template: `<app-slow-rule-modal [rule]="rule()" [(visible)]="visible" (saved)="savedCount = savedCount + 1" />`,
})
class HostComponent {
  readonly visible = signal(true);
  readonly rule = signal<SlowRule | null>(null);
  savedCount = 0;
}

interface Setup {
  fixture: ComponentFixture<HostComponent>;
  host: HostComponent;
  modal: SlowRuleModalComponent;
}

describe('SlowRuleModalComponent', () => {
  function setup(): Setup {
    TestBed.configureTestingModule({
      providers: [{ provide: QueueCleanerApi, useValue: { createSlowRule: vi.fn(), updateSlowRule: vi.fn() } }],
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

  function open(fixture: ComponentFixture<HostComponent>, id: string, minSpeed = ''): void {
    fixture.componentInstance.visible.set(false);
    fixture.detectChanges();
    fixture.componentInstance.rule.set({
      id, name: `Rule ${id}`, enabled: true, maxStrikes: 3,
      privacyType: TorrentPrivacyType.Both, contentType: QueueRuleContentType.All,
      minCompletionPercentage: 0, maxCompletionPercentage: 100,
      deletePrivateTorrentsFromClient: false, changeCategory: false,
      resetStrikesOnProgress: false, minSpeed, maxTimeHours: 0, ignoreWhileAltSpeedActive: false,
    });
    fixture.componentInstance.visible.set(true);
    fixture.detectChanges();
  }

  function sizeField(fixture: ComponentFixture<HostComponent>): HTMLElement {
    return Array.from(fixture.nativeElement.querySelectorAll('app-size-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes('Min Speed'))!;
  }

  function sizeUnit(fixture: ComponentFixture<HostComponent>, label: string): HTMLButtonElement {
    return Array.from(sizeField(fixture).querySelectorAll('button'))
      .find((el) => el.textContent!.trim() === label)!;
  }

  function activeUnit(fixture: ComponentFixture<HostComponent>): string {
    return sizeField(fixture).querySelector('.size-unit-btn--active')!.textContent!.trim();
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

  it('starts with the default unit when another rule is opened', () => {
    const { fixture } = setup();
    open(fixture, '1');
    sizeUnit(fixture, 'MB/s').click();
    fixture.detectChanges();
    expect(activeUnit(fixture)).toBe('MB/s');

    open(fixture, '2');

    expect(activeUnit(fixture)).toBe('KB/s');
  });

  it('starts with the default unit when the rule opened before had a value', () => {
    const { fixture } = setup();
    open(fixture, '1', '5MB');
    expect(activeUnit(fixture)).toBe('MB/s');

    open(fixture, '2');

    expect(activeUnit(fixture)).toBe('KB/s');
  });
});
