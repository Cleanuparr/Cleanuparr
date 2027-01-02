import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { of } from 'rxjs';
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
  api: { createSlowRule: ReturnType<typeof vi.fn>; updateSlowRule: ReturnType<typeof vi.fn> };
}

describe('SlowRuleModalComponent', () => {
  function setup(): Setup {
    const api = { createSlowRule: vi.fn(() => of(undefined)), updateSlowRule: vi.fn(() => of(undefined)) };
    TestBed.configureTestingModule({
      providers: [{ provide: QueueCleanerApi, useValue: api }],
    });
    const fixture = TestBed.createComponent(HostComponent);
    fixture.detectChanges();
    return { fixture, host: fixture.componentInstance, modal: fixture.debugElement.children[0].componentInstance, api };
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

  it('saves a fractional Maximum Time (Hours)', () => {
    const { fixture, modal, api } = setup();
    open(fixture, 'rule-1');
    const field = numberField(fixture, 'Maximum Time (Hours)');
    field.value = '2.5';
    field.dispatchEvent(new Event('input'));
    field.dispatchEvent(new FocusEvent('blur'));
    fixture.detectChanges();

    modal.save();
    fixture.detectChanges();

    expect(api.updateSlowRule).toHaveBeenCalledWith('rule-1', expect.objectContaining({ maxTimeHours: 2.5 }));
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

  it('describes the maximum time as the estimated time left', () => {
    const { fixture } = setup();

    const field = Array.from(fixture.nativeElement.querySelectorAll('app-number-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes('Maximum Time'))!;

    expect(field.querySelector('.number-hint')!.textContent!.trim()).toBe(
      'Maximum estimated time left for slow downloads (0 means disabled)',
    );
  });

  it('describes the ignored size as that size or larger', () => {
    const { fixture } = setup();

    const field = Array.from(fixture.nativeElement.querySelectorAll('app-size-input') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes('Ignore Above Size'))!;

    expect(field.querySelector('.size-hint')!.textContent!.trim()).toBe(
      'Downloads of this size or larger will be ignored',
    );
  });

  it('describes when the strikes of a slow download are reset', () => {
    const { fixture } = setup();

    const field = Array.from(fixture.nativeElement.querySelectorAll('app-toggle') as NodeListOf<HTMLElement>)
      .find((el) => el.textContent!.includes('Reset Strikes on Progress'))!;

    expect(field.querySelector('.toggle__hint')!.textContent!.trim()).toBe(
      'Reset speed strikes once the speed recovers, and time strikes once the estimated time left is short enough',
    );
  });
});
