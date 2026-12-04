import { Component, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api } from '../core/api';
import { State, fmtDate } from '../core/state';
import { readFirstSheet } from '../core/xlsx-read';

interface Element { levelCode: string; code: string; name: string; weight: number; maxScore: number; source: string; }
interface Level { code: string; name: string; hasGoals: boolean; hasStandards: boolean; isLeader: boolean; elements: Element[]; }
interface Profile { id: number | null; pattern: string; label: string; levelCode: string; isActive: boolean; note: string; competencies: { competencyId: number; mastery: number }[]; }
interface Qual { id: number | null; axis: string; title: string; description: string; isInterim: boolean; isActive: boolean; }
interface Kpi { id: number | null; execDeptId: number; departmentId: number | null; code: string; name: string; kind: string; unit: string; target: number | null; direction: string; source: string; isActive: boolean; }
interface Config {
  cycle: { id: number; year: number; name: string; status: string; startDate: string; endDate: string };
  settings: Record<string, number | string>;
  phases: { code: string; name: string; opensOn: string; closesOn: string; mandatory: boolean; isOpen: boolean }[];
  levels: { code: string; name: string; hasGoals: boolean; hasStandards: boolean; isLeader: boolean }[];
  elements: Element[];
  profiles: { id: number; pattern: string; label: string; levelCode: string; isActive: boolean; note: string }[];
  profileCompetencies: { titleProfileId: number; competencyId: number; mastery: number }[];
  qualGoals: Qual[];
  kpis: Kpi[];
  competencies: { id: number; kind: string; name: string }[];
}

/** إعداد الدورة وإطلاقها (PR-01): الإعدادات، المراحل، الأوزان، مصفوفة الجدارات، بنك الأهداف النوعية، مؤشرات الإدارات. */
@Component({
  selector: 'app-cycle',
  imports: [FormsModule],
  template: `
@if (cfg(); as c) {
<section>
  <div class="page-head">
    <div><h1>إعدادات {{ c.cycle.name }}</h1>
      <p class="sub">{{ c.cycle.status === 'draft' ? 'الدورة مسودة: عدّل الإعدادات بحرية، ثم ابنِ قائمة المشمولين وأطلق الدورة.' : 'الدورة مطلقة: الإعدادات مقفلة، ولا يُعدَّل الإعداد أو الوزن أو الموعد إلا بقرار موثق (BR-CFG-04).' }}</p></div>
    @if (c.cycle.status === 'draft') { <button class="btn primary" (click)="launch()" [disabled]="busy()">إطلاق الدورة وفتح التخطيط</button> }
  </div>
  @if (requests().length) {
    <article class="card">
      <header><h2>طلبات الإطلاق وفتح المراحل</h2></header>
      <ul class="timeline">@for (q of requests(); track q.id) {
        <li><b>{{ q.action === 'launch' ? 'إطلاق الدورة' : 'فتح ' + q.phaseName }} — {{ reqState(q.state) }}</b>
          <span>{{ q.requestedByName }}@if (q.reason) { — {{ q.reason }} }@if (q.decidedByName) { · {{ q.decidedByName }}@if (q.decisionNote) { : {{ q.decisionNote }} } }</span>
          @if (q.can.cancel) { <button class="btn sm ghost" (click)="cancelRequest(q.id)">سحب الطلب</button> }</li>
      }</ul>
    </article>
  }
  @if (c.cycle.status !== 'draft') { <label class="field">رقم القرار وسببه (مطلوب لأي تعديل بعد الإطلاق)<input [(ngModel)]="reason"></label> }
  <div class="tabs" role="tablist">
    @for (t of tabs; track t.k) { <button role="tab" [class.on]="tab() === t.k" (click)="tab.set(t.k)">{{ t.l }}</button> }
  </div>

  @switch (tab()) {
  @case ('settings') {
    <article class="card">
      <div class="grid3">
        <label class="field">بداية الدورة<input type="date" [(ngModel)]="cycleDates.start"></label>
        <label class="field">نهاية الدورة (شاملة الإعلان)<input type="date" [(ngModel)]="cycleDates.end"></label>
        @for (f of settingFields; track f.k) { <label class="field">{{ f.l }}<input [type]="f.k === 'directChangeUntil' ? 'date' : 'number'" [(ngModel)]="settings[f.k]"></label> }
      </div>
      <footer><button class="btn primary" (click)="saveSettings()" [disabled]="busy()">حفظ الإعدادات</button></footer>
    </article>
    <article class="card table-card">
      <div class="table-wrap"><table><thead><tr><th>المرحلة</th><th>تُفتح</th><th>تُغلق</th><th>الطبيعة</th><th>الحالة</th><th></th></tr></thead>
        <tbody>@for (p of phases; track p.code) {
          <tr><td>{{ p.name }}</td><td><input type="date" [(ngModel)]="p.opensOn"></td><td><input type="date" [(ngModel)]="p.closesOn"></td><td>{{ p.mandatory ? 'إلزامي' : 'موصى به' }}</td>
            <td>@if (p.isOpen) { <span class="badge ok">مفتوحة</span> } @else { <span class="badge">مغلقة</span> }</td>
            <td class="tools">@if (s.cycle()?.status === 'open') { <button class="btn sm" (click)="togglePhase(p)" [disabled]="busy()">{{ p.isOpen ? 'إغلاق' : 'فتح' }}</button> }</td></tr>
        }</tbody></table></div>
      <footer style="padding:12px 18px"><button class="btn primary" (click)="savePhases()" [disabled]="busy()">حفظ المواعيد</button></footer>
    </article>
  }
  @case ('levels') {
    @for (l of levels; track l.code) {
      <article class="card">
        <header class="row-head"><h2>{{ l.name }}</h2><span class="badge" [class.ok]="sum(l) === 100" [class.err]="sum(l) !== 100">المجموع {{ sum(l) }}%</span></header>
        <div class="chips"><label class="check"><input type="checkbox" [(ngModel)]="l.isLeader">أهداف نوعية (قيادي)</label></div>
        <div class="table-wrap"><table><thead><tr><th>العنصر</th><th>الوزن %</th><th>أقصى درجة</th><th>المصدر</th><th></th></tr></thead>
          <tbody>@for (e of l.elements; track $index; let i = $index) {
            <tr><td><input [(ngModel)]="e.name" [disabled]="core(e.code)"></td><td><input class="num-in" type="number" [(ngModel)]="e.weight"></td><td><input class="num-in" type="number" [(ngModel)]="e.maxScore" [disabled]="core(e.code)"></td>
              <td>{{ core(e.code) ? 'النموذج' : e.source === 'import' ? 'استيراد' : 'إدخال الموارد البشرية' }}</td>
              <td class="tools">@if (!core(e.code)) { <button class="btn sm danger" (click)="l.elements.splice(i, 1)">حذف</button> }</td></tr>
          }</tbody></table></div>
        <footer><button class="btn sm ghost" (click)="addElement(l)">إضافة عنصر (مثل تقييم 360)</button></footer>
      </article>
    }
    <div><button class="btn primary" (click)="saveLevels()" [disabled]="busy()">حفظ الأوزان</button></div>
  }
  @case ('profiles') {
    <p class="note">يُسند للموظف المستوى والجدارات بأطول بادئة تطابق بداية مسماه. المسمى الذي لا يطابق شيئاً، أو يطابق فئة غير مفعّلة، يُحال لمختص إدارة الأداء.</p>
    <article class="card table-card"><div class="table-wrap"><table>
      <thead><tr><th>بادئة المسمى</th><th>المستوى</th>@for (k of c.competencies; track k.id) { <th style="writing-mode:vertical-rl;min-width:34px">{{ k.name }}</th> }<th>مفعّل</th></tr></thead>
      <tbody>@for (p of profiles; track $index) {
        <tr [class.off]="!p.isActive">
          <td><input [(ngModel)]="p.pattern" style="min-width:150px"><div class="hint">{{ p.note }}</div></td>
          <td><select [(ngModel)]="p.levelCode">@for (l of c.levels; track l.code) { <option [value]="l.code">{{ l.name }}</option> }</select></td>
          @for (k of c.competencies; track k.id) {
            <td><select class="mini" [ngModel]="m(p, k.id)" (ngModelChange)="setM(p, k.id, +$event)"><option [ngValue]="0">—</option>@for (x of [1,2,3,4]; track x) { <option [ngValue]="x">{{ x }}</option> }</select></td>
          }
          <td><input type="checkbox" [(ngModel)]="p.isActive"></td>
        </tr>
      }</tbody></table></div>
      <footer style="padding:12px 18px"><button class="btn ghost" (click)="profiles.push({ id: null, pattern: '', label: '', levelCode: 'pro', isActive: true, note: '', competencies: [] })">إضافة مسمى</button>
        <button class="btn primary" (click)="saveProfiles()" [disabled]="busy()">حفظ المصفوفة</button></footer>
    </article>
  }
  @case ('qual') {
    @if (hasInterim()) { <p class="note">البنك الحالي مؤقت: محاور الوثيقة الأربعة حتى يصل البنك المعتمد من الرئيس التنفيذي. أزل علامة «مؤقت» عند الاعتماد.</p> }
    @for (q of quals; track $index) {
      <article class="card">
        <div class="grid3">
          <label class="field">المحور<input [(ngModel)]="q.axis"></label>
          <label class="field">الهدف<input [(ngModel)]="q.title"></label>
          <div class="chips"><label class="check"><input type="checkbox" [(ngModel)]="q.isActive">مفعّل</label><label class="check"><input type="checkbox" [(ngModel)]="q.isInterim">مؤقت</label></div>
        </div>
        <label class="field">الوصف<textarea rows="2" [(ngModel)]="q.description"></textarea></label>
      </article>
    }
    <div class="inline"><button class="btn ghost" (click)="quals.push({ id: null, axis: '', title: '', description: '', isInterim: false, isActive: true })">إضافة هدف نوعي</button>
      <button class="btn primary" (click)="saveQual()" [disabled]="busy()">حفظ البنك</button></div>
  }
  @case ('kpis') {
    <article class="card">
      <p class="sub">ارفع ملف Excel بأعمدة: الإدارة التنفيذية، الإدارة (اختياري)، الرمز، اسم المؤشر، النوع (تشغيلي/استراتيجي)، الوحدة، المستهدف، الاتجاه (أعلى/أقل). يستبدل الملف مؤشرات الإدارات الواردة فيه.</p>
      <input type="file" accept=".xlsx" (change)="kpiFile($event)">
    </article>
    <article class="card table-card"><div class="table-wrap"><table>
      <thead><tr><th>الإدارة</th><th>الرمز</th><th>المؤشر</th><th>النوع</th><th>المستهدف</th><th>مفعّل</th></tr></thead>
      <tbody>@for (k of c.kpis; track k.id) { <tr [class.off]="!k.isActive"><td>{{ s.execName(k.execDeptId) }} {{ s.deptName(k.departmentId) }}</td><td>{{ k.code }}</td><td>{{ k.name }}</td><td>{{ k.kind === 'strategic' ? 'استراتيجي' : 'تشغيلي' }}</td><td>{{ k.target }} {{ k.unit }}</td><td>{{ k.isActive ? 'نعم' : 'لا' }}</td></tr> }
        @empty { <tr><td colspan="6" class="empty">لا مؤشرات بعد. التخطيط مسموح دونها لأن ربط الهدف بمؤشر اختياري.</td></tr> }</tbody>
    </table></div></article>
  }
  }
</section>
} @else { <p class="empty">جارٍ التحميل…</p> }`,
})
export class CyclePage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly cfg = signal<Config | null>(null);
  readonly requests = signal<{ id: number; action: string; phaseName: string | null; state: string; reason: string; requestedByName: string; decidedByName: string | null; decisionNote: string; can: { cancel: boolean } }[]>([]);
  reqState(st: string) { return ({ pending: 'بانتظار اعتماد المدير التنفيذي للموارد البشرية', approved: 'معتمد ونُفّذ', rejected: 'مرفوض', cancelled: 'مسحوب' } as Record<string, string>)[st] ?? st; }
  async cancelRequest(rid: number) {
    try { await this.api.post(`/api/cycles/requests/${rid}/cancel`); this.s.say('سُحب الطلب.'); await this.load(this.s.cycleId()!); } catch (e) { this.s.fail(e); }
  }
  readonly busy = signal(false);
  readonly tab = signal('settings');
  readonly tabs = [{ k: 'settings', l: 'الإعدادات والمراحل' }, { k: 'levels', l: 'المستويات والأوزان' }, { k: 'profiles', l: 'مصفوفة الجدارات' }, { k: 'qual', l: 'بنك الأهداف النوعية' }, { k: 'kpis', l: 'مؤشرات الإدارات' }];
  readonly settingFields = [
    { k: 'minGoals', l: 'أقل عدد للأهداف' }, { k: 'maxGoals', l: 'أكثر عدد للأهداف' }, { k: 'minGoalWeight', l: 'أقل وزن للهدف %' }, { k: 'maxGoalWeight', l: 'أعلى وزن للهدف %' }, { k: 'minQualGoals', l: 'أقل عدد للأهداف النوعية' },
    { k: 'minGoalMonths', l: 'أقل مدة للهدف (أشهر)' }, { k: 'consentDays', l: 'مهلة موافقة الموظف (أيام عمل)' }, { k: 'consentReminderDay', l: 'تذكير الموافقة في اليوم' },
    { k: 'actionReminderDays', l: 'تذكير بعد أيام عمل بلا إجراء' }, { k: 'newHirePlanDays', l: 'مهلة تخطيط الموظف الجديد (أيام عمل)' }, { k: 'directChangeUntil', l: 'آخر يوم للتعديل المباشر' },
    { k: 'devGoalMax', l: 'أقصى طول للهدف التطويري' }, { k: 'devMethodsMax', l: 'أقصى عدد لطرق التطوير' },
  ];
  settings: Record<string, number | string> = {};
  cycleDates = { start: '', end: '' };
  phases: Config['phases'] = [];
  levels: Level[] = [];
  profiles: Profile[] = [];
  quals: Qual[] = [];
  reason = '';
  readonly date = fmtDate;

  constructor() { effect(() => { const c = this.s.cycleId(); if (c) this.load(c); }); }

  hasInterim() { return this.quals.some(q => q.isInterim); }
  addElement(l: Level) { l.elements.push({ levelCode: l.code, code: 'extra' + (l.elements.length + 1), name: 'عنصر إضافي', weight: 0, maxScore: 5, source: 'manual' }); }
  core(code: string) { return ['goals', 'standards', 'competencies'].includes(code); }
  sum(l: Level) { return Math.round(l.elements.reduce((a, e) => a + (+e.weight || 0), 0) * 100) / 100; }
  m(p: Profile, cid: number) { return p.competencies.find(x => x.competencyId === cid)?.mastery ?? 0; }
  setM(p: Profile, cid: number, v: number) { p.competencies = p.competencies.filter(x => x.competencyId !== cid); if (v) p.competencies.push({ competencyId: cid, mastery: v }); }

  async load(id: number) {
    try {
      const c = await this.api.get<Config>(`/api/cycles/${id}/config`);
      this.requests.set(await this.api.get(`/api/cycles/${id}/requests`));
      this.settings = { ...c.settings, directChangeUntil: String(c.settings['directChangeUntil']).slice(0, 10) };
      this.cycleDates = { start: c.cycle.startDate.slice(0, 10), end: c.cycle.endDate.slice(0, 10) };
      this.phases = c.phases.map(p => ({ ...p, opensOn: p.opensOn.slice(0, 10), closesOn: p.closesOn.slice(0, 10) }));
      this.levels = c.levels.map(l => ({ ...l, elements: c.elements.filter(e => e.levelCode === l.code).map(e => ({ ...e })) }));
      this.profiles = c.profiles.map(p => ({ ...p, competencies: c.profileCompetencies.filter(x => x.titleProfileId === p.id).map(x => ({ competencyId: x.competencyId, mastery: x.mastery })) }));
      this.quals = c.qualGoals.map(q => ({ ...q }));
      this.cfg.set(c);
    } catch (e) { this.s.fail(e); }
  }

  private async run(fn: () => Promise<unknown>, ok: string) {
    this.busy.set(true);
    try { await fn(); this.s.say(ok); await this.load(this.s.cycleId()!); await this.s.load(); } catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }
  saveSettings() { const id = this.s.cycleId(); return this.run(() => this.api.put(`/api/cycles/${id}/settings`, { ...this.settings, startDate: this.cycleDates.start, endDate: this.cycleDates.end, reason: this.reason }), 'حُفظت الإعدادات.'); }
  savePhases() { const id = this.s.cycleId(); return this.run(() => this.api.put(`/api/cycles/${id}/phases`, { phases: this.phases, reason: this.reason }), 'حُفظت المواعيد.'); }
  saveLevels() { const id = this.s.cycleId(); return this.run(() => this.api.put(`/api/cycles/${id}/levels`, { levels: this.levels.map(l => ({ ...l, elements: l.elements.map(e => ({ ...e, weight: +e.weight, maxScore: +e.maxScore })) })), reason: this.reason }), 'حُفظت الأوزان.'); }
  saveProfiles() { const id = this.s.cycleId(); return this.run(() => this.api.put(`/api/cycles/${id}/profiles`, { profiles: this.profiles.filter(p => p.pattern.trim()), reason: this.reason }), 'حُفظت المصفوفة.'); }
  saveQual() { const id = this.s.cycleId(); return this.run(() => this.api.put(`/api/cycles/${id}/qual-goals`, { goals: this.quals.filter(q => q.title.trim()) }), 'حُفظ البنك.'); }
  togglePhase(p: { code: string; name: string; isOpen: boolean }) {
    const op = p.isOpen ? 'close' : 'open';
    if (!confirm(op === 'open' ? `فتح مرحلة «${p.name}»؟ يُبلَّغ المشمولون إن كانت المراجعة نصف السنوية.` : `إغلاق مرحلة «${p.name}»؟`)) return;
    const id = this.s.cycleId();
    if (op === 'open') {
      const reason = prompt(`سبب فتح مرحلة «${p.name}» (يُرفع الطلب للمدير التنفيذي للموارد البشرية لاعتماده):`);
      if (reason === null) return;
      return this.run(() => this.api.post(`/api/cycles/${id}/phases/${p.code}/open`, { reason }), 'رُفع طلب فتح المرحلة، وتُفتح عند اعتماده.');
    }
    return this.run(() => this.api.post(`/api/cycles/${id}/phases/${p.code}/close`), 'أُغلقت المرحلة.');
  }
  launch() {
    const reason = prompt('يُرفع طلب الإطلاق للمدير التنفيذي للموارد البشرية؛ وعند اعتماده تُقفل الإعدادات ويُفتح التخطيط ويُبلَّغ المشمولون. اكتب سبب الطلب أو مرجعه:');
    if (reason === null) return;
    const id = this.s.cycleId();
    return this.run(() => this.api.post(`/api/cycles/${id}/launch`, { reason }), 'رُفع طلب الإطلاق، ويُطلق عند اعتماده.');
  }

  async kpiFile(ev: Event) {
    const file = (ev.target as HTMLInputElement).files?.[0];
    if (!file) return;
    try {
      const rows = await readFirstSheet(await file.arrayBuffer());
      const kpis: Kpi[] = [];
      for (const r of rows.slice(1)) {
        const [exec, dept, code, name, kind, unit, target, dir] = r.map(x => (x ?? '').toString().trim());
        if (!name) continue;
        const ex = this.s.boot()!.execDepts.find(e => e.name.includes(exec) || e.shortName === exec || String(e.id) === exec);
        if (!ex) throw new Error(`الإدارة التنفيذية «${exec}» غير معروفة في السطر الخاص بالمؤشر «${name}».`);
        const d = dept ? this.s.boot()!.departments.find(x => x.execDeptId === ex.id && x.name === dept) : undefined;
        kpis.push({ id: null, execDeptId: ex.id, departmentId: d?.id ?? null, code, name, kind: kind.includes('استراتيج') ? 'strategic' : 'operational', unit,
          target: target === '' ? null : Number(target), direction: dir.includes('أقل') ? 'down' : 'up', source: 'excel', isActive: true });
      }
      const id = this.s.cycleId();
      await this.run(() => this.api.put(`/api/cycles/${id}/kpis`, { kpis, replaceAll: false }), `رُفع ${kpis.length} مؤشراً.`);
    } catch (e) { this.s.fail(e); }
  }
}
