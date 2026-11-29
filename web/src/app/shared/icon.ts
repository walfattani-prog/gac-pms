import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

const PATHS: Record<string, string> = {
  home: 'M3 11.5 12 4l9 7.5M5.5 10v9.5h13V10M9.5 19.5v-6h5v6',
  report: 'M6 3.5h8.5L18.5 7.5v13H6zM14 3.5v4.5h4.5M9 12h6M9 15.5h6M9 8.5h2',
  chart: 'M4 20V4M4 20h16M8 16v-5M12 16V8M16 16v-8',
  tree: 'M12 4v5M5 20v-5.5h14V20M12 9v5.5M3 20h4M10 20h4M17 20h4M10 4h4',
  users: 'M9 11a3.5 3.5 0 1 0 0-7 3.5 3.5 0 0 0 0 7ZM2.5 20c.6-3.4 3.2-5.5 6.5-5.5s5.900 2.100 6.500 5.500M16 4.500a3.500 3.500 0 0 1 0 6.500M18 14.800c1.900.700 3.200 2.500 3.500 5.200',
  log: 'M8 6h12M8 12h12M8 18h12M4 6h.01M4 12h.01M4 18h.01',
  edit: 'M4 20h4L19 9l-4-4L4 16zM13.5 6.5l4 4',
  plus: 'M12 5v14M5 12h14',
  lock: 'M7 11V8a5 5 0 0 1 10 0v3M5.500 11h13v9h-13z',
  logout: 'M14 4.500h5v15h-5M10 8l-4 4 4 4M6 12h9',
  user: 'M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8ZM4.500 20.500c.800-4 3.800-6 7.500-6s6.700 2 7.500 6',
  close: 'M6 6l12 12M18 6 6 18',
  table: 'M4 5h16v14H4zM4 10h16M4 14.5h16M10 5v14',
  menu: 'M4 7h16M4 12h16M4 17h16',
  search: 'M10.5 17a6.500 6.500 0 1 0 0-13 6.500 6.500 0 0 0 0 13ZM15.300 15.300 20 20',
  chevron: 'M6 9l6 6 6-6',
  goal: 'M3 21V5a1 1 0 0 1 1-1h11l-2 4 2 4H4M4 12v9',
  bell: 'M6 16V11a6 6 0 0 1 12 0v5l1.5 2h-15zM10 20.5a2 2 0 0 0 4 0',
  check: 'M5 12.5l4.5 4.5L19 7.5',
  arrow: 'M14 6l-6 6 6 6',
  target: 'M12 21a9 9 0 1 0 0-18 9 9 0 0 0 0 18ZM12 16.5a4.5 4.5 0 1 0 0-9 4.5 4.5 0 0 0 0 9ZM12 12.01V12',
};

@Component({
  selector: 'app-icon',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<svg viewBox="0 0 24 24" [attr.width]="size()" [attr.height]="size()" fill="none" stroke="currentColor" stroke-width="1.7" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path [attr.d]="d()"/></svg>`,
  styles: `:host{display:inline-flex;flex:none}`,
})
export class Icon {
  readonly name = input.required<string>();
  readonly size = input(20);
  readonly d = computed(() => PATHS[this.name()] ?? '');
}
