import { Component, effect, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api } from '../core/api';
import { State, fmtDate } from '../core/state';

interface UserRow { id: number; email: string; displayName: string; employeeId: number | null; employeeNo: string | null; isActive: boolean; mustChangePassword: boolean; roles: string[]; }
interface Emp { id: number; employeeNo: string; fullName: string; email: string; hasAccount: boolean; isActive: boolean; }
interface Deleg { id: number; fromEmployeeId: number; fromName: string; toEmployeeId: number; toName: string; startDate: string; endDate: string; reason: string; isCancelled: boolean; }

/** الحسابات والأدوار (مدير النظام)، والتفويض المؤقت (لكل مدير عن نفسه — BR-ROL-05). */
@Component({
  selector: 'app-users',
  imports: [FormsModule],
  template: `
<section>
  <div class="page-head"><div><h1>الحسابات والتفويض</h1></div></div>

  <article class="card">
    <header><h2>التفويض المؤقت</h2></header>
    <p class="sub">ينوب المفوَّض إليه عنك في اعتماد أهداف موظفيك خلال الفترة، ويُسجَّل كل إجراء باسمه نيابةً عنك.</p>
    <div class="grid3">
      @if (s.has('admin')) {
        <label class="field">المفوِّض (الرقم الوظيفي)<input dir="ltr" [(ngModel)]="d.fromNo"></label>
      }
      <label class="field">المفوَّض إليه (الرقم الوظيفي)<input dir="ltr" [(ngModel)]="d.toNo"></label>
      <label class="field">من<input type="date" [(ngModel)]="d.start"></label>
      <label class="field">إلى<input type="date" [(ngModel)]="d.end"></label>
      <label class="field">السبب<input [(ngModel)]="d.reason"></label>
    </div>
    <footer><button class="btn primary" (click)="delegate()" [disabled]="busy()">تفويض</button></footer>
    <ul class="rows">@for (x of delegations(); track x.id) {
      <li class="row" [class.off]="x.isCancelled"><span class="row-name">{{ x.fromName }} ← {{ x.toName }} · {{ date(x.startDate) }} – {{ date(x.endDate) }} · {{ x.reason }}</span>
        @if (!x.isCancelled) { <button class="btn sm" (click)="cancel(x.id)">إلغاء</button> } @else { <span class="badge">ملغى</span> }</li>
    } @empty { <li class="muted">لا تفويضات.</li> }</ul>
  </article>

  @if (s.has('admin')) {
    <article class="card">
      <header><h2>إنشاء حسابات الموظفين</h2></header>
      <p class="sub">ينشئ حساباً لكل موظف له بريد وليس له حساب، بكلمة مرور مؤقتة يغيّرها عند أول دخول. بلا حساب: {{ withoutAccount() }}.</p>
      <div class="inline"><input type="text" dir="ltr" placeholder="كلمة المرور المؤقتة (8 أحرف على الأقل)" [(ngModel)]="bulkPassword"><button class="btn primary" (click)="bulk()" [disabled]="busy()">إنشاء الحسابات</button></div>
    </article>

    <article class="card table-card">
      <header class="row-head" style="padding:14px 18px"><h2>الحسابات والأدوار</h2><button class="btn sm ghost" (click)="newUser()">حساب جديد</button></header>
      <div class="table-wrap"><table>
        <thead><tr><th>الاسم</th><th>البريد</th><th>الرقم الوظيفي</th><th>الأدوار</th><th></th></tr></thead>
        <tbody>@for (u of users(); track u.id) {
          <tr [class.off]="!u.isActive"><td>{{ u.displayName }}</td><td dir="ltr" style="text-align:right">{{ u.email }}</td><td>{{ u.employeeNo }}</td>
            <td>@for (r of u.roles; track r) { <span class="badge">{{ roleName(r) }}</span> }</td>
            <td class="tools"><button class="btn sm" (click)="editUser(u)">تعديل</button></td></tr>
        }</tbody>
      </table></div>
    </article>

    @if (form(); as f) {
      <div class="backdrop" (click)="form.set(null)"></div>
      <div class="modal" role="dialog" aria-label="الحساب">
        <header><h2>{{ f.id ? 'تعديل حساب' : 'حساب جديد' }}</h2><button class="icon-btn" (click)="form.set(null)" aria-label="إغلاق">✕</button></header>
        <div class="modal-body">
          <label class="field">الاسم<input [(ngModel)]="f.displayName"></label>
          <label class="field">البريد<input dir="ltr" [(ngModel)]="f.email"></label>
          <label class="field">الرقم الوظيفي (اختياري)<input dir="ltr" [(ngModel)]="f.employeeNo"></label>
          <label class="field">كلمة مرور {{ f.id ? 'جديدة (اختياري)' : 'مؤقتة' }}<input dir="ltr" [(ngModel)]="f.password"></label>
          <fieldset class="wide" style="border:0;padding:0"><legend class="field">الأدوار المسندة</legend>
            <div class="chips">@for (r of s.boot()!.roles; track r.code) { <label class="check chip"><input type="checkbox" [checked]="f.roles.includes(r.code)" (change)="toggleRole(f, r.code)">{{ r.name }}</label> }</div>
            <p class="hint">أدوار الموظف والمدير ومدير المدير تُستمد من الهيكل ولا تُسند.</p>
          </fieldset>
          <label class="check"><input type="checkbox" [(ngModel)]="f.isActive">الحساب فعّال</label>
        </div>
        <footer><button class="btn primary" (click)="saveUser()" [disabled]="busy()">حفظ</button><button class="btn" (click)="form.set(null)">إلغاء</button></footer>
      </div>
    }
  }
</section>`,
})
export class UsersPage {
  readonly s = inject(State);
  private api = inject(Api);
  readonly users = signal<UserRow[]>([]);
  readonly emps = signal<Emp[]>([]);
  readonly delegations = signal<Deleg[]>([]);
  readonly busy = signal(false);
  readonly form = signal<{ id: number | null; displayName: string; email: string; employeeNo: string; password: string; roles: string[]; isActive: boolean } | null>(null);
  d = { fromNo: '', toNo: '', start: '', end: '', reason: '' };
  bulkPassword = '';
  readonly date = fmtDate;

  constructor() { effect(() => { if (this.s.boot()) this.load(); }); }

  roleName(c: string) { return this.s.boot()?.roles.find(r => r.code === c)?.name ?? c; }
  withoutAccount() { return this.emps().filter(e => e.isActive && !e.hasAccount && e.email).length; }
  empId(no: string) { return this.emps().find(e => e.employeeNo === no.trim())?.id; }

  async load() {
    try {
      this.delegations.set(await this.api.get('/api/delegations'));
      this.emps.set(await this.api.get('/api/employees'));
      if (this.s.has('admin')) this.users.set(await this.api.get('/api/users'));
    } catch (e) { this.s.fail(e); }
  }

  private async run(fn: () => Promise<unknown>, ok: string) {
    this.busy.set(true);
    try { await fn(); this.s.say(ok); await this.load(); } catch (e) { this.s.fail(e); } finally { this.busy.set(false); }
  }

  delegate() {
    const from = this.s.has('admin') && this.d.fromNo ? this.empId(this.d.fromNo) : this.s.me()?.employeeId;
    const to = this.empId(this.d.toNo);
    if (!from || !to) { this.s.say('الرقم الوظيفي غير موجود ضمن الموظفين الظاهرين لك.', true); return; }
    return this.run(() => this.api.post('/api/delegations', { fromEmployeeId: from, toEmployeeId: to, startDate: this.d.start, endDate: this.d.end, reason: this.d.reason }), 'سُجّل التفويض.');
  }
  cancel(id: number) { return this.run(() => this.api.post(`/api/delegations/${id}/cancel`), 'أُلغي التفويض.'); }
  bulk() { return this.run(() => this.api.post('/api/users/bulk', { password: this.bulkPassword }), 'أُنشئت الحسابات.'); }

  newUser() { this.form.set({ id: null, displayName: '', email: '', employeeNo: '', password: '', roles: [], isActive: true }); }
  editUser(u: UserRow) { this.form.set({ id: u.id, displayName: u.displayName, email: u.email, employeeNo: u.employeeNo ?? '', password: '', roles: [...u.roles], isActive: u.isActive }); }
  toggleRole(f: { roles: string[] }, c: string) { f.roles = f.roles.includes(c) ? f.roles.filter(r => r !== c) : [...f.roles, c]; }
  saveUser() {
    const f = this.form()!;
    const employeeId = f.employeeNo.trim() ? this.empId(f.employeeNo) : null;
    if (f.employeeNo.trim() && !employeeId) { this.s.say('الرقم الوظيفي غير موجود.', true); return; }
    const body = { email: f.email, displayName: f.displayName, employeeId, roles: f.roles, password: f.password || null, isActive: f.isActive, mustChangePassword: true };
    return this.run(async () => { await (f.id ? this.api.put(`/api/users/${f.id}`, body) : this.api.post('/api/users', body)); this.form.set(null); }, 'حُفظ الحساب.');
  }
}
