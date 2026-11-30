import { Component, effect, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api } from '../core/api';
import { State, fmtDate } from '../core/state';

interface Def { code: string; title: string; users: string; allowed: boolean; }
interface Report { code: string; title: string; columns: string[]; rows: unknown[][]; summary: string[]; generatedAt: string; }

/** التقارير واللوحات (القسم 8): RP-01 إلى RP-14، بمرشحات الدورة والإدارة التنفيذية والمستوى، وتصدير Excel وطباعة PDF. */
@Component({
  selector: 'app-reports',
  imports: [FormsModule],
  template: `
<section class="printable">
  <div class="page-head no-print"><div><h1>التقارير</h1>
    <p class="sub">كل تقرير يحترم نطاق صلاحيتك، ويُصدَّر إلى Excel أو يُطبع PDF من المتصفح.</p></div></div>
  <div class="report-layout">
    <nav class="report-list no-print" aria-label="التقارير">
      @for (d of defs(); track d.code) {
        @if (d.allowed) { <button class="nav-item" [class.on]="d.code === code()" (click)="s.go('reports', d.code)"><bdi>{{ d.code }}</bdi> {{ d.title }}</button> }
      }
    </nav>
    <div>
      @if (code()) {
        <div class="inline no-print filters">
          <label class="field">الإدارة التنفيذية<select [(ngModel)]="execDeptId" (ngModelChange)="run()"><option [ngValue]="null">الكل</option>@for (x of s.boot()?.execDepts ?? []; track x.id) { <option [ngValue]="x.id">{{ x.shortName }}</option> }</select></label>
          <label class="field">المستوى<select [(ngModel)]="levelCode" (ngModelChange)="run()"><option [ngValue]="null">الكل</option>@for (l of levels(); track l.code) { <option [ngValue]="l.code">{{ l.name }}</option> }</select></label>
          <span class="grow"></span>
          <button class="btn" (click)="xlsx()" [disabled]="!r()">Excel</button>
          <button class="btn" (click)="print()" [disabled]="!r()">طباعة / PDF</button>
        </div>
        @if (r(); as r) {
          <article class="card">
            <header class="row-head"><h2><bdi>{{ r.code }}</bdi> — {{ r.title }}</h2><span class="muted">{{ s.cycle()?.name }} · {{ date(r.generatedAt) }}</span></header>
            @if (r.summary.length) { <div class="chips">@for (x of r.summary; track $index) { <span class="chip">{{ x }}</span> }</div> }
            <div class="table-wrap"><table class="report"><thead><tr>@for (c of r.columns; track $index) { <th>{{ c }}</th> }</tr></thead>
              <tbody>@for (row of r.rows; track $index) { <tr>@for (v of row; track $index) { <td>{{ cell(v) }}</td> }</tr> } @empty { <tr><td [attr.colspan]="r.columns.length" class="muted">لا بيانات ضمن المرشحات.</td></tr> }</tbody></table></div>
          </article>
        } @else if (loading()) { <p class="muted">جارٍ إعداد التقرير…</p> }
      } @else {
        <div class="report-cards">
          @for (d of defs(); track d.code) {
            @if (d.allowed) { <button class="card report-card" (click)="s.go('reports', d.code)"><bdi class="muted">{{ d.code }}</bdi><b>{{ d.title }}</b><span class="muted">{{ d.users }}</span></button> }
          }
        </div>
      }
    </div>
  </div>
</section>`,
})
export class ReportsPage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly code = input<string | null>(null);
  readonly defs = signal<Def[]>([]);
  readonly r = signal<Report | null>(null);
  readonly loading = signal(false);
  readonly levels = signal<{ code: string; name: string }[]>([]);
  readonly date = fmtDate;
  execDeptId: number | null = null;
  levelCode: string | null = null;

  constructor() {
    this.api.get<Def[]>('/api/reports').then(d => this.defs.set(d)).catch(e => this.s.fail(e));
    effect(() => { const c = this.s.cycleId(); if (c) this.api.get<{ code: string; name: string }[]>(`/api/reports/levels/${c}`).then(l => this.levels.set(l)).catch(() => this.levels.set([])); });
    effect(() => { this.code(); if (this.s.cycleId()) this.run(); });
  }

  private query() {
    const q = new URLSearchParams({ cycleId: String(this.s.cycleId()) });
    if (this.execDeptId) q.set('execDeptId', String(this.execDeptId));
    if (this.levelCode) q.set('levelCode', this.levelCode);
    return q;
  }
  async run() {
    const c = this.code(); this.r.set(null);
    if (!c) return;
    this.loading.set(true);
    try { this.r.set(await this.api.get<Report>(`/api/reports/${c}?${this.query()}`)); } catch (e) { this.s.fail(e); } finally { this.loading.set(false); }
  }
  cell(v: unknown) {
    if (v === null || v === undefined) return '';
    if (typeof v === 'number') return Number.isInteger(v) ? String(v) : v.toFixed(2);
    if (typeof v === 'string' && /^\d{4}-\d{2}-\d{2}T/.test(v)) return fmtDate(v);
    return String(v);
  }
  async xlsx() { const q = this.query(); q.set('format', 'xlsx'); try { await this.api.download(`/api/reports/${this.code()}?${q}`, `${this.code()}.xlsx`); } catch (e) { this.s.fail(e); } }
  print() { window.print(); }
}
