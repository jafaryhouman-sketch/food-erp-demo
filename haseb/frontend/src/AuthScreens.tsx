import { useState } from 'react'
import { changePassword, login, type CurrentUser } from './api'

// صفحه‌های ورود و تغییر رمز اجباری (فاز C). پیام‌های خطا فارسی و از سرور
// می‌آیند: رمز اشتباه/کاربر غیرفعال (۴۰۱)، قفل حساب (۴۲۳) و محدودیت نرخ
// تلاش ورود (۴۲۹) هر کدام پیام خودش را دارد.

export function LoginScreen({ onLoggedIn }: {
  onLoggedIn: (user: CurrentUser) => void
}) {
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [saving, setSaving] = useState(false)

  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!username.trim() || !password) {
      setError('نام کاربری و رمز عبور را وارد کنید.')
      return
    }
    setSaving(true); setError('')
    try {
      onLoggedIn(await login(username.trim(), password))
    } catch (err) {
      setError(err instanceof Error ? err.message : 'ورود انجام نشد.')
    } finally { setSaving(false) }
  }

  return (
    <div className="auth-shell" dir="rtl">
      <form className="auth-card" onSubmit={submit}>
        <div className="brand-mark auth-brand">ح</div>
        <h1>ورود به حاسب</h1>
        <p>سامانه مدیریت پخش مواد غذایی؛ با نام کاربری سازمانی خود وارد شوید.</p>
        {error && <div className="auth-error" role="alert">{error}</div>}
        <label>
          نام کاربری
          <input
            value={username} autoFocus autoComplete="username" dir="ltr" className="ltr-input"
            onChange={e => setUsername(e.target.value)}
            placeholder="username"
          />
        </label>
        <label>
          رمز عبور
          <input
            type="password" value={password} autoComplete="current-password" dir="ltr" className="ltr-input"
            onChange={e => setPassword(e.target.value)}
            placeholder="••••••••"
          />
        </label>
        <button className="primary-button auth-submit" disabled={saving}>
          {saving ? 'در حال ورود…' : 'ورود'}
        </button>
        <small>
          اگر رمز موقت گرفته‌اید، پس از ورود باید رمز تازه‌ای برای خودتان
          تعیین کنید. رمزتان را با کسی به اشتراک نگذارید؛ همه‌ی عملیات با
          نام شما ثبت می‌شود.
        </small>
      </form>
    </div>
  )
}

export function ChangePasswordScreen({ user, onChanged, onLogout }: {
  user: CurrentUser
  onChanged: (user: CurrentUser) => void
  onLogout: () => void
}) {
  const [currentPassword, setCurrentPassword] = useState('')
  const [newPassword, setNewPassword] = useState('')
  const [confirmPassword, setConfirmPassword] = useState('')
  const [error, setError] = useState('')
  const [saving, setSaving] = useState(false)

  async function submit(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!currentPassword || !newPassword) {
      setError('رمز فعلی و رمز تازه را وارد کنید.')
      return
    }
    if (newPassword !== confirmPassword) {
      setError('رمز تازه و تکرار آن یکی نیستند.')
      return
    }
    if (newPassword === currentPassword) {
      setError('رمز تازه نباید با رمز فعلی یکی باشد.')
      return
    }
    setSaving(true); setError('')
    try {
      onChanged(await changePassword(currentPassword, newPassword))
    } catch (err) {
      setError(err instanceof Error ? err.message : 'تغییر رمز انجام نشد.')
    } finally { setSaving(false) }
  }

  return (
    <div className="auth-shell" dir="rtl">
      <form className="auth-card" onSubmit={submit}>
        <div className="brand-mark auth-brand">ح</div>
        <h1>تعیین رمز عبور تازه</h1>
        <p>
          {user.displayName} عزیز، برای ادامه‌ی کار ابتدا رمز موقت خود را
          عوض کنید. رمز تازه دست‌کم ۱۰ نویسه و شامل حرف و رقم باشد و با
          نام کاربری‌تان یکی نباشد.
        </p>
        {error && <div className="auth-error" role="alert">{error}</div>}
        <label>
          رمز فعلی (موقت)
          <input
            type="password" value={currentPassword} autoFocus dir="ltr" className="ltr-input"
            autoComplete="current-password"
            onChange={e => setCurrentPassword(e.target.value)}
          />
        </label>
        <label>
          رمز تازه
          <input
            type="password" value={newPassword} autoComplete="new-password" dir="ltr" className="ltr-input"
            onChange={e => setNewPassword(e.target.value)}
          />
        </label>
        <label>
          تکرار رمز تازه
          <input
            type="password" value={confirmPassword} dir="ltr" className="ltr-input"
            autoComplete="new-password"
            onChange={e => setConfirmPassword(e.target.value)}
          />
        </label>
        <button className="primary-button auth-submit" disabled={saving}>
          {saving ? 'در حال ذخیره…' : 'ذخیره رمز و ادامه'}
        </button>
        <button type="button" className="text-button" onClick={onLogout}>
          خروج
        </button>
      </form>
    </div>
  )
}
