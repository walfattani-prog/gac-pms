import { Component, effect, inject, signal } from '@angular/core';
import { Api } from '../core/api';
import { STATE_BADGE, State, fmtDate } from '../core/state';

interface TeamRow { id: number; fullName: string; jobTitle: string; employeeNo: string; levelCode: string; state: string; stateAt: string; managerName: string; specialCase: string | null; unseenNotes: number; checkIn1: boolean; checkIn2: boolean; openChange: string | null; }

@Component({
  selector: 'app-team',
  template: `
<section>
  <div class="page-head"><div><h1>فريقي</h1><p class="sub">موظفوك المباشرون تعتمد أهدافهم، وموظفو المستوى التالي تطّلع عليها وتبدي ملاحظاتك دون خطوة اعتماد.</p></div></div>
  @for (g of groups(); track g.title) {
    <article class="card table-card">
      <header class="row-head" style="padding:14px 18px"><h2>{{ g.title }}</h2><span class="muted">{{ g.rows.length }}</span></header>
      <div class="table-wrap"><table>
        <thead><tr><th>الموظف</th><th>المسمى</th>@if (g.next) {<th>المدير المباشر</th>}<th>الحالة</th><th>المراجعات الدورية</th><th>آخر تغيير</th><th></th></tr></thead>
        <tbody>
          @for (r of g.rows; track r.id) {
            <tr>
              <td><b>{{ r.fullName }}</b> <span class="muted">{{ r.employeeNo }}</span> @if (r.specialCase) { <span class="badge">{{ r.specialCase }}</span> }</td>
              <td>{{ r.jobTitle }}</td>
              @if (g.next) { <td>{{ r.managerName }}</td> }
              <td><span class="badge {{ badge(r.state) }}">{{ s.stateName(r.state) }}</span> @if (r.unseenNotes && !g.next) { <span class="badge warn">ملاحظة جديدة</span> }@if (r.openChange) { <span class="badge lock">طلب تغيير: {{ s.stageStateName('change', r.openChange) }}</span> }</td>
              <td><span class="badge" [class.ok]="r.checkIn1">مارس {{ r.checkIn1 ? '✓' : '—' }}</span> <span class="badge" [class.ok]="r.checkIn2">سبتمبر {{ r.checkIn2 ? '✓' : '—' }}</span></td>
              <td class="muted">{{ date(r.stateAt) }}</td>
              <td class="tools"><button class="btn sm" (click)="s.go('plan', r.id)">{{ !g.next && r.state === 'awaiting_manager' ? 'مراجعة' : 'فتح' }}</button></td>
            </tr>
          } @empty { <tr><td colspan="7" class="empty">لا أحد.</td></tr> }
        </tbody>
      </table></div>
    </article>
  }
</section>`,
})
export class TeamPage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly groups = signal<{ title: string; next: boolean; rows: TeamRow[] }[]>([]);
  readonly date = fmtDate;
  badge(st: string) { return STATE_BADGE[st] ?? ''; }
  constructor() {
    effect(() => {
      const c = this.s.cycleId();
      if (c) this.api.get<{ direct: TeamRow[]; nextLevel: TeamRow[] }>(`/api/planning/${c}/team`).then(t => this.groups.set([
        { title: 'موظفوك المباشرون', next: false, rows: t.direct },
        ...(t.nextLevel.length ? [{ title: 'المستوى التالي (اطلاع وملاحظات)', next: true, rows: t.nextLevel }] : []),
      ])).catch(e => this.s.fail(e));
    });
  }
}
