import { Component, ChangeDetectionStrategy, input, model } from '@angular/core';
import { NgIcon } from '@ng-icons/core';
import { NewBadgeComponent } from '@ui/new-badge/new-badge.component';
import { generateControlId } from '@ui/control-id';

@Component({
  selector: 'app-accordion',
  standalone: true,
  imports: [NgIcon, NewBadgeComponent],
  templateUrl: './accordion.component.html',
  styleUrl: './accordion.component.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AccordionComponent {
  protected readonly contentId = generateControlId('app-accordion-content');

  header = input.required<string>();
  subtitle = input<string>();
  error = input<string>();
  expanded = model(false);
  disabled = input(false);
  featureId = input<string>();

  toggle(): void {
    if (!this.disabled()) {
      this.expanded.update((v) => !v);
    }
  }
}
