import { Injectable, signal } from '@angular/core';

/** مخالفة قاعدة كما يعيدها الخادم: رمز القاعدة في الوثيقة ونصها. */
export interface Issue { rule: string; message: string; blocking: boolean; }

export class ApiError extends Error {
  constructor(message: string, readonly status: number, readonly issues: Issue[] = []) { super(message); }
}

const KEY = 'gac-pms-token';
function store(): Storage | null { try { return window.sessionStorage; } catch { return null; } }

/** العميل البرمجي: يحمل رمز الدخول، ويحوّل أخطاء الخادم إلى رسائل عربية مفهومة. */
@Injectable({ providedIn: 'root' })
export class Api {
  readonly token = signal<string | null>((() => { try { return store()?.getItem(KEY) ?? null; } catch { return null; } })());

  setToken(t: string | null) {
    this.token.set(t);
    try { if (t) store()?.setItem(KEY, t); else store()?.removeItem(KEY); } catch { /* التخزين غير متاح */ }
  }

  async login(email: string, password: string) {
    const r = await this.call<{ token: string }>('POST', '/api/auth/login', { email, password }, false);
    this.setToken(r.token);
  }

  get<T>(path: string) { return this.call<T>('GET', path); }
  post<T>(path: string, body?: unknown) { return this.call<T>('POST', path, body ?? {}); }
  put<T>(path: string, body: unknown) { return this.call<T>('PUT', path, body); }
  del<T>(path: string) { return this.call<T>('DELETE', path); }

  /** تنزيل ملف محمي برمز الدخول (المرفقات). */
  async download(path: string, fileName: string) {
    const t = this.token();
    const res = await fetch(path, { headers: t ? { Authorization: 'Bearer ' + t } : {} });
    if (!res.ok) { const d = await res.json().catch(() => null); throw new ApiError(d?.message ?? 'تعذّر تنزيل الملف.', res.status); }
    const url = URL.createObjectURL(await res.blob());
    const a = document.createElement('a');
    a.href = url; a.download = fileName; document.body.appendChild(a); a.click(); a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 10000);
  }

  private async call<T>(method: string, path: string, body?: unknown, auth = true): Promise<T> {
    const headers: Record<string, string> = { 'Content-Type': 'application/json' };
    const t = this.token();
    if (auth && t) headers['Authorization'] = 'Bearer ' + t;
    let res: Response;
    try {
      res = await fetch(path, { method, headers, body: body === undefined ? undefined : JSON.stringify(body) });
    } catch {
      throw new ApiError('تعذّر الاتصال بالخادم. تحقق من الشبكة وأعد المحاولة.', 0);
    }
    const text = await res.text();
    const data = text ? JSON.parse(text) : null;
    if (res.status === 401 && auth) { this.setToken(null); }
    if (!res.ok) throw new ApiError(data?.message ?? 'حدث خطأ غير متوقع.', res.status, data?.issues ?? []);
    return data as T;
  }
}
