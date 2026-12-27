// کلاینت API احراز هویت‌شده‌ی حاسب (فاز C احراز هویت).
//
// راهبرد ذخیره‌سازی توکن (سند طراحی docs/design/auth-roles-audit-fa.md):
// - توکن دسترسی (JWT، عمر ۱۵ دقیقه) فقط در حافظه‌ی همین صفحه نگه داشته
//   می‌شود؛ هرگز در localStorage/sessionStorage نوشته نمی‌شود تا اسکریپت
//   مخرب (XSS) نتواند آن را برای استفاده‌ی بعدی بردارد.
// - refresh token در وب اصلاً به جاوااسکریپت نمی‌رسد: سرور آن را در کوکی
//   HttpOnly با SameSite=Lax می‌گذارد و مرورگر خودش در درخواست‌های
//   /api/v1/auth/* می‌فرستد. با بارگذاری دوباره‌ی صفحه، نشست از همین کوکی
//   بازیابی می‌شود.
// - هنگام 401 روی یک درخواست، یک بار refresh انجام و همان درخواست تکرار
//   می‌شود؛ refreshهای هم‌زمان یکی می‌شوند (deduplication) تا چرخش توکن
//   باعث تشخیص «استفاده‌ی مجدد» نشود.
// - سرور مرجع نهایی دسترسی است؛ مخفی‌کردن دکمه در رابط کاربری فقط برای
//   تجربه‌ی کاربری است.

export type CurrentUser = {
  id: number
  username: string
  displayName: string
  mustChangePassword: boolean
  customerId?: number | null
  roles: { code: string; name: string }[]
  permissions: string[]
}

type TokenResponseBody = {
  accessToken: string
  accessTokenExpiresAtUtc: string
  user: CurrentUser
}

let accessToken: string | null = null
let currentUser: CurrentUser | null = null
let refreshInFlight: Promise<boolean> | null = null

type AuthEvent =
  | { type: 'session-expired' }
  | { type: 'password-change-required'; user: CurrentUser }
  | { type: 'forbidden'; message: string }

const listeners = new Set<(event: AuthEvent) => void>()

export function onAuthEvent(listener: (event: AuthEvent) => void) {
  listeners.add(listener)
  return () => { listeners.delete(listener) }
}

function emit(event: AuthEvent) {
  listeners.forEach(listener => listener(event))
}

export function getCurrentUser() { return currentUser }
export function hasPermission(code: string) {
  return currentUser?.permissions.includes(code) ?? false
}
export function hasAnyPermission(codes: string[]) {
  return codes.some(code => hasPermission(code))
}

function applyTokenResponse(body: TokenResponseBody) {
  accessToken = body.accessToken
  currentUser = body.user
  return body.user
}

export function clearSession() {
  accessToken = null
  currentUser = null
}

async function readError(response: Response): Promise<{ error?: string; code?: string }> {
  return (await response.json().catch(() => null)) ?? {}
}

// پیام فارسی خطاهای ورود/نشست بر اساس کد وضعیت و کد خطای سرور.
export function authErrorMessage(status: number, body: { error?: string; code?: string }) {
  if (status === 423)
    return body.error || 'حساب شما به دلیل تلاش‌های ناموفق موقتاً قفل شده است؛ کمی بعد دوباره تلاش کنید.'
  if (status === 429)
    return body.error || 'تلاش‌های ورود بیش از حد مجاز است؛ یک دقیقه دیگر دوباره تلاش کنید.'
  if (status === 401)
    return body.error || 'نام کاربری یا رمز عبور نادرست است.'
  return body.error || 'درخواست انجام نشد؛ دوباره تلاش کنید.'
}

export async function login(username: string, password: string): Promise<CurrentUser> {
  const response = await fetch('/api/v1/auth/login', {
    method: 'POST',
    credentials: 'same-origin',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ username, password }),
  })
  if (!response.ok) {
    const body = await readError(response)
    throw new Error(authErrorMessage(response.status, body))
  }
  return applyTokenResponse(await response.json() as TokenResponseBody)
}

// بازیابی نشست از کوکی refresh (هنگام بارگذاری صفحه و پس از 401).
// چند فراخوانی هم‌زمان فقط یک درخواست واقعی می‌فرستند.
export function refreshSession(): Promise<boolean> {
  if (!refreshInFlight) {
    refreshInFlight = (async () => {
      try {
        const response = await fetch('/api/v1/auth/refresh', {
          method: 'POST',
          credentials: 'same-origin',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({}),
        })
        if (!response.ok) { clearSession(); return false }
        applyTokenResponse(await response.json() as TokenResponseBody)
        return true
      } catch {
        return false
      } finally {
        refreshInFlight = null
      }
    })()
  }
  return refreshInFlight
}

export async function changePassword(
  currentPassword: string, newPassword: string,
): Promise<CurrentUser> {
  const response = await apiFetch('/api/v1/auth/change-password', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ currentPassword, newPassword }),
  })
  if (!response.ok) {
    const body = await readError(response)
    throw new Error(authErrorMessage(response.status, body))
  }
  return applyTokenResponse(await response.json() as TokenResponseBody)
}

export async function logout() {
  try {
    await fetch('/api/v1/auth/logout', {
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({}),
    })
  } catch { /* خروج محلی حتی اگر سرور در دسترس نباشد انجام می‌شود */ }
  clearSession()
}

function withAuth(init: RequestInit): RequestInit {
  const headers = new Headers(init.headers)
  if (accessToken) headers.set('Authorization', `Bearer ${accessToken}`)
  // بدنه‌ی رشته‌ای JSON است؛ بدون این سربرگ سرور درخواست را 415 رد
  // می‌کند. صفحه‌ها دیگر لازم نیست دستی سربرگ بگذارند.
  if (typeof init.body === 'string' && !headers.has('Content-Type'))
    headers.set('Content-Type', 'application/json')
  return { ...init, headers, credentials: 'same-origin' }
}

// جایگزین fetch برای همه‌ی فراخوانی‌های API برنامه.
// - سربرگ Authorization و کوکی نشست را اضافه می‌کند.
// - روی 401 یک بار نشست را تازه و درخواست را تکرار می‌کند؛ اگر باز هم
//   401 شد، نشست تمام‌شده اعلام می‌شود تا رابط به صفحه‌ی ورود برگردد.
// - روی 403 با کد password_change_required کاربر به صفحه‌ی تغییر رمز
//   اجباری می‌رود؛ 403های دیگرِ عملیات نوشتنی با پیام فارسی اعلام می‌شوند
//   (403 خواندنی‌ها را خود صفحه‌ها با خطای فارسی نشان می‌دهند تا برای
//   نقش‌هایی مثل راننده که چند فهرست فرعی را نمی‌بینند پیام تکراری نیاید).
export async function apiFetch(
  input: string, init: RequestInit = {},
): Promise<Response> {
  let response = await fetch(input, withAuth(init))
  if (response.status === 401 && !input.includes('/api/v1/auth/')) {
    if (await refreshSession()) {
      response = await fetch(input, withAuth(init))
    }
    if (response.status === 401) {
      clearSession()
      emit({ type: 'session-expired' })
      return response
    }
  }
  if (response.status === 403) {
    const clone = response.clone()
    const body = await clone.json().catch(() => null) as
      { error?: string; code?: string } | null
    if (body?.code === 'password_change_required' && currentUser) {
      emit({
        type: 'password-change-required',
        user: { ...currentUser, mustChangePassword: true },
      })
    } else if ((init.method ?? 'GET').toUpperCase() !== 'GET') {
      emit({
        type: 'forbidden',
        message: body?.error
          || 'برای انجام این عملیات دسترسی ندارید؛ اگر لازم است با مدیر سیستم هماهنگ کنید.',
      })
    }
  }
  return response
}
