import { Component, effect, inject, signal } from '@angular/core';
import { Api } from '../core/api';
import { STATE_BADGE, State, fmtDate } from '../core/state';

@Component({
  selector: 'app-home',
  template: `
<section>
  <div class="page-head">
    <div>
      <h1>مرحباً {{ s.boot()?.employee?.fullName ?? s.me()?.displayName }}</h1>
      <p class="sub">{{ s.cycle()?.name }} — مرحلة تخطيط الأداء: يتفق الموظف ومديره على الأهداف أو معايير الأداء، والجدارات، وخطة التطوير الفردية.</p>
    </div>
  </div>

  @if (s.me()?.employeeId) {
    <article class="card">
      <header><h2>سجل تخطيط أدائي</h2></header>
      @if (mine() === undefined) { <p class="muted">جارٍ التحميل…</p> }
      @else if (mine() === null) {
        <p class="muted">لست مشمولاً في هذه الدورة، أو لم تُطلق الدورة بعد.</p>
      } @else {
        <div class="weights">
          <span class="badge {{ badge(mine()!.state) }}">{{ s.stateName(mine()!.state) }}</span>
          @if (mine()!.due) { <span class="muted">آخر موعد: {{ date(mine()!.due) }}</span> }
          <span class="grow"></span>
          <button class="btn primary" (click)="s.go('plan', mine()!.id)">فتح النموذج</button>
        </div>
      }
    </article>
  }

  @if (team().direct.length || team().nextLevel.length) {
    <div class="tiles">
      <div class="tile"><span class="tile-value">{{ team().direct.length }}</span><span class="tile-label">موظفون أنا مديرهم المباشر</span></div>
      <div class="tile"><span class="tile-value gold">{{ waiting() }}</span><span class="tile-label">بانتظار مراجعتي</span></div>
      <div class="tile"><span class="tile-value green">{{ approved() }}</span><span class="tile-label">تخطيط معتمد</span></div>
      <div class="tile"><span class="tile-value">{{ team().nextLevel.length }}</span><span class="tile-label">في المستوى التالي (اطلاع)</span></div>
    </div>
    <div><button class="btn" (click)="s.go('team')">عرض الفريق</button></div>
  }

  @if (approvals().length) {
    <article class="card">
      <header><h2>طلبات بانتظار اعتمادك</h2></header>
      <ul class="timeline">@for (q of approvals(); track q.id) {
        <li><b>{{ q.title }}</b><span>{{ q.requestedByName }} · {{ date(q.requestedAt) }}@if (q.reason) { — {{ q.reason }} }</span>
          @if (q.canDecide) { <span class="inline"><button class="btn sm primary" (click)="decideCycle(q.id, 'approve')">اعتماد وتنفيذ</button><button class="btn sm" (click)="decideCycle(q.id, 'reject')">رفض</button></span> }
          @else { <span class="muted">رفعته أنت؛ يعتمده غيرك.</span> }</li>
      }</ul>
    </article>
  }

  @if (tasks().length) {
    <article class="card">
      <header><h2>مهامي المعلقة</h2></header>
      <ul class="timeline">@for (t of tasks(); track t.id) {
        <li><b>{{ t.title }}</b><span>{{ t.employeeName }}@if (t.dueDate) { · الموعد {{ date(t.dueDate) }} }</span>
          <span class="inline"><button class="btn sm ghost" (click)="s.go('plan', t.cycleEmployeeId)">فتح السجل</button><button class="btn sm" (click)="done(t)">إنجاز</button></span></li>
      }</ul>
    </article>
  }

  @if (!s.me()?.employeeId) {
    <p class="note">هذا الحساب غير مرتبط بملف وظيفي، فيعمل بأدواره الإدارية فقط.</p>
  }
</section>`,
})
export class HomePage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly mine = signal<{ id: number; state: string; due: string | null } | null | undefined>(undefined);
  readonly team = signal<{ direct: { state: string }[]; nextLevel: { state: string }[] }>({ direct: [], nextLevel: [] });
  readonly tasks = signal<{ id: number; cycleEmployeeId: number; kind: string; title: string; dueDate: string | null; employeeName: string }[]>([]);
  readonly approvals = signal<{ id: number; title: string; reason: string; requestedByName: string; requestedAt: string; canDecide: boolean }[]>([]);
  readonly date = fmtDate;
  badge(st: string) { return STATE_BADGE[st] ?? ''; }
  waiting() { return this.team().direct.filter(r => r.state === 'awaiting_manager').length; }
  approved() { return this.team().direct.filter(r => r.state === 'approved').length; }

  constructor() {
    effect(() => {
      const c = this.s.cycleId();
      if (!c) return;
      this.load(c).catch(e => this.s.fail(e));
    });
  }

  private async load(c: number) {
    const m = await this.api.get<{ id: number | null }>(`/api/planning/${c}/mine`);
    if (m.id) {
      const f = await this.api.get<{ record: { state: string }; planningClosesOn: string | null }>(`/api/planning/records/${m.id}`);
      this.mine.set({ id: m.id, state: f.record.state, due: f.planningClosesOn });
    } else this.mine.set(null);
    this.team.set(await this.api.get(`/api/planning/${c}/team`));
    this.tasks.set(await this.api.get('/api/tasks'));
    if (this.s.has('hr_exec')) this.approvals.set(await this.api.get('/api/cycles/requests/pending'));
  }

  async decideCycle(rid: number, decision: 'approve' | 'reject') {
    let note = '';
    if (decision === 'reject') { note = prompt('سبب الرفض (إلزامي):') ?? ''; if (!note.trim()) return; }
    else if (!confirm('عند الاعتماد يُنفَّذ الإجراء فوراً ويُبلَّغ المعنيون. هل تتابع؟')) return;
    try { await this.api.post(`/api/cycles/requests/${rid}/decide`, { decision, note }); this.s.say(decision === 'approve' ? 'اعتُمد الطلب ونُفّذ.' : 'رُفض الطلب وأُبلغ مقدمه.'); await this.load(this.s.cycleId()!); }
    catch (e) { this.s.fail(e); }
  }

  async done(t: { id: number; kind: string }) {
    const outcome = prompt(t.kind === 'handover_summary' ? 'ملخص أداء الموظف حتى تاريخه (إلزامي قبل النقل):' : 'ما تم في الاجتماع:');
    if (!outcome) return;
    try { await this.api.post(`/api/tasks/${t.id}/done`, { outcome }); this.s.say('أُنجزت المهمة.'); await this.load(this.s.cycleId()!); } catch (e) { this.s.fail(e); }
  }
}
