import { Component, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api } from '../core/api';
import { State } from '../core/state';
import { readFirstSheet } from '../core/xlsx-read';

interface PlanRow { rowNo: number; employeeNo: string; fullName: string; action: string; changes: { field: string; before: string | null; after: string | null }[]; errors: string[]; warnings: string[]; }
interface Preview { summary: Record<string, number>; canApply: boolean; rows: PlanRow[]; departmentsToCreate: string[]; gradesToCreate: string[]; missing: { employeeNo: string; fullName: string; jobTitle: string }[]; }

/** أسماء الأعمدة المقبولة لكل حقل (عربية أو إنجليزية)، فلا يُشترط ترتيب الأعمدة. */
const COLUMNS: Record<string, string[]> = {
  employeeNo: ['الرقم الوظيفي', 'رقم الموظف', 'employee no', 'employeeno', 'employee number'],
  fullName: ['الاسم', 'اسم الموظف', 'الاسم الكامل', 'name', 'full name'],
  email: ['البريد', 'البريد الإلكتروني', 'email'],
  jobTitle: ['المسمى', 'المسمى الوظيفي', 'job title', 'title'],
  grade: ['الدرجة', 'الدرجة الوظيفية', 'المرتبة', 'grade'],
  execDept: ['الإدارة التنفيذية', 'exec dept', 'executive department'],
  department: ['الإدارة', 'الإدارة التابعة', 'القسم', 'department'],
  managerNo: ['الرقم الوظيفي للمدير المباشر', 'رقم المدير', 'المدير المباشر', 'manager no'],
  hireDate: ['تاريخ المباشرة', 'تاريخ التعيين', 'hire date'],
  status: ['حالة الخدمة', 'الحالة', 'status'],
};

@Component({
  selector: 'app-import',
  imports: [FormsModule],
  template: `
<section>
  <div class="page-head"><div><h1>استيراد الموظفين</h1>
    <p class="sub">يُدمج المصدران بالرقم الوظيفي: ملف الموارد البشرية مرجع بيانات الموظف، وتصدير المنصة الربعية مرجع الإدارات التابعة. لا يُحفظ شيء قبل مراجعة الفروق والموافقة عليها.</p></div></div>
  <article class="card">
    <div class="grid2">
      <label class="field">المصدر
        <select [(ngModel)]="source"><option value="hr_file">ملف الموارد البشرية</option><option value="qpr">تصدير المنصة الربعية (Azure)</option></select>
      </label>
      <label class="field">الملف (xlsx) <small>الأعمدة: الرقم الوظيفي، الاسم، المسمى، الدرجة، الإدارة التنفيذية، الإدارة، الرقم الوظيفي للمدير المباشر، تاريخ المباشرة، البريد، حالة الخدمة</small>
        <input type="file" accept=".xlsx" (change)="pick($event)"></label>
    </div>
    @if (source === 'hr_file') { <label class="check"><input type="checkbox" [(ngModel)]="deactivate">تعطيل الموظفين غير الواردين في الملف (ضمن الإدارات التنفيذية الواردة فيه)</label> }
  </article>

  @if (preview(); as p) {
    <div class="tiles">
      <div class="tile"><span class="tile-value green">{{ p.summary['new'] }}</span><span class="tile-label">جديد</span></div>
      <div class="tile"><span class="tile-value teal">{{ p.summary['update'] }}</span><span class="tile-label">تحديث</span></div>
      <div class="tile"><span class="tile-value">{{ p.summary['same'] }}</span><span class="tile-label">بلا تغيير</span></div>
      <div class="tile"><span class="tile-value red">{{ p.summary['errors'] }}</span><span class="tile-label">صفوف بها أخطاء</span></div>
      <div class="tile"><span class="tile-value gold">{{ p.summary['missing'] }}</span><span class="tile-label">غير وارد في الملف</span></div>
    </div>
    @if (p.departmentsToCreate.length) { <p class="note">إدارات تُضاف إلى الهيكل: {{ p.departmentsToCreate.join('، ') }}</p> }
    @if (p.gradesToCreate.length) { <p class="note">درجات تُضاف إلى السلّم (راجع ترتيبها بعد الاستيراد): {{ p.gradesToCreate.join('، ') }}</p> }
    <article class="card table-card"><div class="table-wrap"><table>
      <thead><tr><th>السطر</th><th>الموظف</th><th>الإجراء</th><th>التفاصيل</th></tr></thead>
      <tbody>@for (r of interesting(p); track r.rowNo) {
        <tr><td>{{ r.rowNo }}</td><td><b>{{ r.fullName }}</b> <span class="muted">{{ r.employeeNo }}</span></td>
          <td [class.diff-new]="r.action === 'new'" [class.diff-upd]="r.action === 'update'" [class.diff-err]="r.action === 'error'">{{ actionName(r.action) }}</td>
          <td>
            @for (e of r.errors; track $index) { <div class="diff-err">{{ e }}</div> }
            @for (c of r.changes; track $index) { <div>{{ c.field }}: <span class="muted">{{ c.before || '—' }}</span> ← <b>{{ c.after || '—' }}</b></div> }
            @for (w of r.warnings; track $index) { <div class="hint">{{ w }}</div> }
          </td></tr>
      } @empty { <tr><td colspan="4" class="empty">لا فروق.</td></tr> }</tbody>
    </table></div></article>
    @if (p.missing.length) {
      <details class="card"><summary>موظفون في النظام غير واردين في الملف ({{ p.missing.length }})</summary>
        <ul>@for (m of p.missing; track m.employeeNo) { <li>{{ m.employeeNo }} — {{ m.fullName }} — {{ m.jobTitle }}</li> }</ul></details>
    }
    <div class="actions-bar">
      <span class="grow">{{ p.canApply ? 'راجع الفروق ثم احفظ.' : 'صحّح الأخطاء في الملف ثم أعد رفعه؛ لا يُحفظ ملف فيه أخطاء.' }}</span>
      <button class="btn primary" (click)="apply()" [disabled]="busy() || !p.canApply">حفظ الاستيراد</button>
    </div>
  }
</section>`,
})
export class ImportPage {
  readonly s = inject(State);
  private api = inject(Api);
  source: 'hr_file' | 'qpr' = 'hr_file';
  deactivate = false;
  fileName = '';
  rows: Record<string, unknown>[] = [];
  readonly preview = signal<Preview | null>(null);
  readonly busy = signal(false);

  actionName(a: string) { return ({ new: 'جديد', update: 'تحديث', same: 'بلا تغيير', error: 'خطأ' } as Record<string, string>)[a] ?? a; }
  interesting(p: Preview) { return p.rows.filter(r => r.action !== 'same' || r.warnings.length); }

  async pick(ev: Event) {
    const file = (ev.target as HTMLInputElement).files?.[0];
    if (!file) return;
    this.fileName = file.name;
    try {
      const sheet = await readFirstSheet(await file.arrayBuffer());
      const headerAt = sheet.findIndex(r => r.some(c => COLUMNS['employeeNo'].includes(String(c ?? '').trim().toLowerCase())));
      if (headerAt < 0) throw new Error('لم يُعثر على عمود «الرقم الوظيفي» في الملف.');
      const head = sheet[headerAt].map(c => String(c ?? '').trim().toLowerCase());
      const idx: Record<string, number> = {};
      for (const [k, names] of Object.entries(COLUMNS)) idx[k] = head.findIndex(h => names.includes(h));
      const excelDate = (v: unknown) => typeof v === 'number' ? new Date(Math.round((v - 25569) * 864e5)).toISOString().slice(0, 10) : String(v ?? '').trim();
      this.rows = sheet.slice(headerAt + 1).map((r, i) => {
        const o: Record<string, unknown> = { rowNo: headerAt + i + 2 };
        for (const k of Object.keys(COLUMNS)) { const v = idx[k] >= 0 ? r[idx[k]] : null; o[k] = k === 'hireDate' ? excelDate(v) : v === null || v === undefined ? '' : String(v).trim(); }
        return o;
      }).filter(o => o['employeeNo'] || o['fullName']);
      await this.check();
    } catch (e) { this.s.fail(e); }
  }

  private body() { return { source: this.source, fileName: this.fileName, rows: this.rows, deactivateMissing: this.deactivate }; }

  async check() {
    this.busy.set(true);
    try { this.preview.set(await this.api.post<Preview>('/api/import/employees/preview', this.body())); }
    catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }

  async apply() {
    this.busy.set(true);
    try { await this.api.post('/api/import/employees/apply', this.body()); this.s.say('حُفظ الاستيراد.'); this.preview.set(null); await this.s.load(); }
    catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }
}
