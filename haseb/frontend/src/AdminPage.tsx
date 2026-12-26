import { useEffect, useMemo, useState } from 'react'
import { apiFetch, hasPermission } from './api'

// مدیریت کاربران، نقش‌ها و گزارش ممیزی (فاز C). این صفحه فقط وقتی دیده
// می‌شود که کاربر دست‌کم یکی از دسترسی‌های users.manage / roles.manage /
// audit.view را داشته باشد؛ سرور در هر درخواست دوباره دسترسی را بررسی
// می‌کند و مخفی‌بودن صفحه جای آن را نمی‌گیرد.

type AdminUser = {
  id: number; username: string; displayName: string; isActive: boolean
  mustChangePassword: boolean; lastLoginAtUtc?: string | null
  createdAtUtc: string; roles: string[]
}
type AdminRole = {
  id: number; code: string; nameFa: string; descriptionFa?: string | null
  isSystem: boolean; permissions: string[]; userCount: number
}
type PermissionInfo = {
  id: number; code: string; nameFa: string; categoryFa: string
}
type AuditItem = {
  id: number; occurredAtUtc: string; actorUserId?: number | null
  actorUsername?: string | null; actorDisplayName?: string | null
  action: string; entityType: string; entityId?: string | null
  outcome: string; reason?: string | null; ipAddress?: string | null
  hash: string
}

const money = (value: number) => new Intl.NumberFormat('fa-IR').format(value || 0)
const dateTime = (value?: string | null) =>
  value ? new Date(value).toLocaleString('fa-IR') : '—'

async function readBody(response: Response) {
  return response.json().catch(() => null)
}

export default function AdminPage() {
  const canUsers = hasPermission('users.manage')
  const canRoles = hasPermission('roles.manage')
  const canAudit = hasPermission('audit.view')
  const [tab, setTab] = useState<'users' | 'roles' | 'audit'>(
    canUsers ? 'users' : canRoles ? 'roles' : 'audit')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')

  const [users, setUsers] = useState<AdminUser[]>([])
  const [roles, setRoles] = useState<AdminRole[]>([])
  const [permissions, setPermissions] = useState<PermissionInfo[]>([])

  async function loadUsers() {
    const response = await apiFetch('/api/v1/users')
    const body = await readBody(response)
    if (!response.ok) throw new Error(body?.error || 'دریافت کاربران ناموفق بود.')
    setUsers(body.items as AdminUser[])
  }
  async function loadRoles() {
    const [roleResponse, permissionResponse] = await Promise.all([
      apiFetch('/api/v1/roles'), apiFetch('/api/v1/permissions'),
    ])
    const roleBody = await readBody(roleResponse)
    if (!roleResponse.ok)
      throw new Error(roleBody?.error || 'دریافت نقش‌ها ناموفق بود.')
    setRoles(roleBody.items as AdminRole[])
    if (permissionResponse.ok)
      setPermissions((await readBody(permissionResponse)).items as PermissionInfo[])
  }

  useEffect(() => {
    const jobs: Promise<void>[] = []
    if (canUsers) jobs.push(loadUsers())
    if (canRoles) jobs.push(loadRoles())
    Promise.all(jobs).catch((err: Error) => setError(err.message))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  const roleName = (code: string) =>
    roles.find(r => r.code === code)?.nameFa || code

  // ---- کاربران ----
  const [userForm, setUserForm] = useState({
    id: 0, username: '', displayName: '', temporaryPassword: '',
    isActive: true, roleCodes: [] as string[],
  })
  const [userSaving, setUserSaving] = useState(false)

  function editUser(user: AdminUser) {
    setUserForm({
      id: user.id, username: user.username, displayName: user.displayName,
      temporaryPassword: '', isActive: user.isActive,
      roleCodes: [...user.roles],
    })
    setError(''); setNotice('')
  }
  function newUser() {
    setUserForm({
      id: 0, username: '', displayName: '', temporaryPassword: '',
      isActive: true, roleCodes: [],
    })
    setError(''); setNotice('')
  }
  function toggleUserRole(code: string) {
    setUserForm(previous => ({
      ...previous,
      roleCodes: previous.roleCodes.includes(code)
        ? previous.roleCodes.filter(c => c !== code)
        : [...previous.roleCodes, code],
    }))
  }

  async function saveUser(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setUserSaving(true); setError(''); setNotice('')
    try {
      const response = userForm.id === 0
        ? await apiFetch('/api/v1/users', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({
              username: userForm.username.trim(),
              displayName: userForm.displayName.trim(),
              temporaryPassword: userForm.temporaryPassword,
              roleCodes: userForm.roleCodes,
            }),
          })
        : await apiFetch(`/api/v1/users/${userForm.id}`, {
            method: 'PUT',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({
              displayName: userForm.displayName.trim(),
              isActive: userForm.isActive,
              roleCodes: userForm.roleCodes,
            }),
          })
      const body = await readBody(response)
      if (!response.ok) throw new Error(body?.error || 'ذخیره کاربر انجام نشد.')
      setNotice(userForm.id === 0
        ? 'کاربر ساخته شد؛ رمز موقت را به خودش بدهید تا در اولین ورود عوضش کند.'
        : 'تغییرات کاربر ذخیره شد. تغییر نقش حداکثر تا پایان عمر توکن دسترسی فعلی (۱۵ دقیقه) در نشست‌های باز او اثر می‌گذارد؛ غیرفعال‌سازی نشست‌ها را فوراً باطل می‌کند.')
      newUser()
      await loadUsers()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ذخیره کاربر')
    } finally { setUserSaving(false) }
  }

  async function resetPassword(user: AdminUser) {
    const temporaryPassword = window.prompt(
      `رمز موقت تازه برای «${user.displayName}» (${user.username}) را وارد کنید؛ دست‌کم ۱۰ نویسه و شامل حرف و رقم. نشست‌های فعلی او باطل و در ورود بعدی مجبور به تغییر رمز می‌شود:`)
    if (!temporaryPassword) return
    setError(''); setNotice('')
    try {
      const response = await apiFetch(`/api/v1/users/${user.id}/reset-password`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ temporaryPassword }),
      })
      const body = await readBody(response)
      if (!response.ok) throw new Error(body?.error || 'بازنشانی رمز انجام نشد.')
      setNotice(`رمز موقت تازه برای ${user.displayName} ثبت شد.`)
      await loadUsers()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای بازنشانی رمز')
    }
  }

  async function toggleActive(user: AdminUser) {
    const action = user.isActive ? 'غیرفعال' : 'فعال'
    if (!window.confirm(`کاربر «${user.displayName}» ${action} شود؟${user.isActive ? ' نشست‌های باز او فوراً باطل می‌شود.' : ''}`)) return
    setError(''); setNotice('')
    try {
      const response = await apiFetch(`/api/v1/users/${user.id}`, {
        method: 'PUT',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          displayName: user.displayName, isActive: !user.isActive,
          roleCodes: user.roles,
        }),
      })
      const body = await readBody(response)
      if (!response.ok) throw new Error(body?.error || 'تغییر وضعیت کاربر انجام نشد.')
      setNotice(`کاربر ${user.displayName} ${action} شد.`)
      await loadUsers()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای تغییر وضعیت کاربر')
    }
  }

  // ---- نقش‌ها و ماتریس دسترسی ----
  const [selectedRoleCode, setSelectedRoleCode] = useState('')
  const [matrixDraft, setMatrixDraft] = useState<string[]>([])
  const [roleForm, setRoleForm] = useState({ code: '', nameFa: '', descriptionFa: '' })
  const [roleSaving, setRoleSaving] = useState(false)
  const selectedRole = roles.find(r => r.code === selectedRoleCode)

  function selectRole(role: AdminRole) {
    setSelectedRoleCode(role.code)
    setMatrixDraft([...role.permissions])
    setError(''); setNotice('')
  }
  function toggleMatrixPermission(code: string) {
    setMatrixDraft(previous => previous.includes(code)
      ? previous.filter(c => c !== code)
      : [...previous, code])
  }
  const permissionCategories = useMemo(() => {
    const groups = new Map<string, PermissionInfo[]>()
    permissions.forEach(p => {
      const list = groups.get(p.categoryFa) ?? []
      list.push(p)
      groups.set(p.categoryFa, list)
    })
    return [...groups.entries()]
  }, [permissions])

  async function saveMatrix() {
    if (!selectedRole) return
    setRoleSaving(true); setError(''); setNotice('')
    try {
      const response = await apiFetch(
        `/api/v1/roles/${encodeURIComponent(selectedRole.code)}/permissions`, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ permissionCodes: matrixDraft }),
        })
      const body = await readBody(response)
      if (!response.ok) throw new Error(body?.error || 'ذخیره ماتریس دسترسی انجام نشد.')
      setNotice('ماتریس دسترسی ذخیره شد؛ اثر آن در نشست‌های باز حداکثر تا ۱۵ دقیقه (پایان عمر توکن دسترسی) ظاهر می‌شود.')
      await loadRoles()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ذخیره ماتریس دسترسی')
    } finally { setRoleSaving(false) }
  }

  async function createRole(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setRoleSaving(true); setError(''); setNotice('')
    try {
      const response = await apiFetch('/api/v1/roles', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          code: roleForm.code.trim(), nameFa: roleForm.nameFa.trim(),
          descriptionFa: roleForm.descriptionFa.trim() || null,
          permissionCodes: [],
        }),
      })
      const body = await readBody(response)
      if (!response.ok) throw new Error(body?.error || 'ساخت نقش انجام نشد.')
      setNotice('نقش تازه ساخته شد؛ حالا از ماتریس دسترسی‌هایش را تعیین کنید.')
      setRoleForm({ code: '', nameFa: '', descriptionFa: '' })
      await loadRoles()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ساخت نقش')
    } finally { setRoleSaving(false) }
  }

  // ---- گزارش ممیزی ----
  const [auditItems, setAuditItems] = useState<AuditItem[]>([])
  const [auditTotal, setAuditTotal] = useState(0)
  const [auditPage, setAuditPage] = useState(1)
  const [auditFilters, setAuditFilters] = useState({
    actorUserId: '', action: '', entityType: '', from: '', to: '',
  })
  const [auditLoading, setAuditLoading] = useState(false)
  const [verifyResult, setVerifyResult] = useState('')

  async function loadAudit(page = 1) {
    setAuditLoading(true); setError('')
    try {
      const params = new URLSearchParams({ page: String(page), pageSize: '50' })
      if (auditFilters.actorUserId) params.set('actorUserId', auditFilters.actorUserId)
      if (auditFilters.action.trim()) params.set('action', auditFilters.action.trim())
      if (auditFilters.entityType.trim()) params.set('entityType', auditFilters.entityType.trim())
      if (auditFilters.from) params.set('fromUtc', new Date(auditFilters.from).toISOString())
      if (auditFilters.to) params.set('toUtc', new Date(auditFilters.to).toISOString())
      const response = await apiFetch(`/api/v1/audit-logs?${params.toString()}`)
      const body = await readBody(response)
      if (!response.ok) throw new Error(body?.error || 'دریافت گزارش ممیزی ناموفق بود.')
      setAuditItems(body.items as AuditItem[])
      setAuditTotal(body.total as number)
      setAuditPage(page)
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای گزارش ممیزی')
    } finally { setAuditLoading(false) }
  }

  async function verifyChain() {
    setVerifyResult('در حال بررسی زنجیره…'); setError('')
    try {
      const response = await apiFetch('/api/v1/audit-logs/verify')
      const body = await readBody(response)
      if (!response.ok) throw new Error(body?.error || 'بررسی زنجیره ممیزی ناموفق بود.')
      setVerifyResult(body.valid
        ? `زنجیره ممیزی سالم است؛ ${money(body.count)} رکورد بررسی شد و دست‌کاری‌ای دیده نشد.`
        : `هشدار: زنجیره ممیزی در رکورد شماره ${money(body.brokenAtId ?? 0)} شکسته است؛ موضوع را فوراً بررسی کنید.`)
    } catch (err) {
      setVerifyResult('')
      setError(err instanceof Error ? err.message : 'خطای بررسی زنجیره ممیزی')
    }
  }

  useEffect(() => {
    if (tab === 'audit' && canAudit) void loadAudit(1)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [tab])

  return (
    <section className="page-content">
      <div className="page-heading">
        <div>
          <div className="eyebrow">مدیریت سیستم</div>
          <h1>کاربران، نقش‌ها و ممیزی</h1>
          <p>حساب کارکنان، دسترسی هر نقش و گزارش تغییرناپذیر عملیات حساس را اینجا مدیریت کنید.</p>
        </div>
      </div>

      <div className="admin-tabs">
        {canUsers && (
          <button className={tab === 'users' ? 'selected' : ''}
            onClick={() => setTab('users')}>کاربران</button>
        )}
        {canRoles && (
          <button className={tab === 'roles' ? 'selected' : ''}
            onClick={() => setTab('roles')}>نقش‌ها و دسترسی‌ها</button>
        )}
        {canAudit && (
          <button className={tab === 'audit' ? 'selected' : ''}
            onClick={() => setTab('audit')}>گزارش ممیزی</button>
        )}
      </div>

      {error && <div className="auth-error" role="alert">{error}</div>}
      {notice && <div className="admin-notice" role="status">{notice}</div>}

      {tab === 'users' && canUsers && (
        <>
          <form className="admin-form" onSubmit={saveUser}>
            <h2>{userForm.id === 0 ? 'کاربر تازه' : `ویرایش ${userForm.username}`}</h2>
            <div className="admin-form-grid">
              <label>نام کاربری
                <input value={userForm.username} dir="ltr" disabled={userForm.id !== 0}
                  onChange={e => setUserForm({ ...userForm, username: e.target.value })}
                  placeholder="مثلاً sara.sales" />
              </label>
              <label>نام و نام خانوادگی
                <input value={userForm.displayName}
                  onChange={e => setUserForm({ ...userForm, displayName: e.target.value })} />
              </label>
              {userForm.id === 0 && (
                <label>رمز موقت (دست‌کم ۱۰ نویسه، حرف و رقم)
                  <input type="password" value={userForm.temporaryPassword}
                    autoComplete="new-password"
                    onChange={e => setUserForm({ ...userForm, temporaryPassword: e.target.value })} />
                </label>
              )}
              {userForm.id !== 0 && (
                <label className="admin-check">
                  <input type="checkbox" checked={userForm.isActive}
                    onChange={e => setUserForm({ ...userForm, isActive: e.target.checked })} />
                  کاربر فعال است
                </label>
              )}
            </div>
            <fieldset>
              <legend>نقش‌ها</legend>
              {roles.length === 0
                ? <p>فهرست نقش‌ها در دسترس نیست (دسترسی roles.manage ندارید)؛ نقش‌های فعلی کاربر حفظ می‌شود.</p>
                : roles.map(role => (
                  <label key={role.code} className="admin-check">
                    <input type="checkbox"
                      checked={userForm.roleCodes.includes(role.code)}
                      onChange={() => toggleUserRole(role.code)} />
                    {role.nameFa} <small dir="ltr">({role.code})</small>
                  </label>
                ))}
            </fieldset>
            <div className="admin-actions">
              <button className="primary-button" disabled={userSaving}>
                {userSaving ? 'در حال ذخیره…' : userForm.id === 0 ? 'ساخت کاربر' : 'ذخیره تغییرات'}
              </button>
              {userForm.id !== 0 && (
                <button type="button" className="secondary-button" onClick={newUser}>
                  انصراف و کاربر تازه
                </button>
              )}
            </div>
          </form>

          <div className="table-wrap">
            <table>
              <thead><tr>
                <th>کاربر</th><th>نقش‌ها</th><th>وضعیت</th>
                <th>آخرین ورود</th><th>عملیات</th>
              </tr></thead>
              <tbody>
                {users.map(user => (
                  <tr key={user.id}>
                    <td><strong>{user.displayName}</strong><br />
                      <small dir="ltr">{user.username}</small></td>
                    <td>{user.roles.map(roleName).join('، ') || 'بدون نقش'}</td>
                    <td>{user.isActive ? 'فعال' : 'غیرفعال'}
                      {user.mustChangePassword ? ' — در انتظار تغییر رمز' : ''}</td>
                    <td>{dateTime(user.lastLoginAtUtc)}</td>
                    <td>
                      <button className="text-button" onClick={() => editUser(user)}>ویرایش</button>
                      <button className="text-button" onClick={() => resetPassword(user)}>بازنشانی رمز</button>
                      <button className="text-button" onClick={() => toggleActive(user)}>
                        {user.isActive ? 'غیرفعال‌سازی' : 'فعال‌سازی'}
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </>
      )}

      {tab === 'roles' && canRoles && (
        <>
          <div className="table-wrap">
            <table>
              <thead><tr>
                <th>نقش</th><th>شرح</th><th>کاربران</th>
                <th>دسترسی‌ها</th><th>عملیات</th>
              </tr></thead>
              <tbody>
                {roles.map(role => (
                  <tr key={role.code}>
                    <td><strong>{role.nameFa}</strong><br />
                      <small dir="ltr">{role.code}</small>
                      {role.isSystem ? ' — سیستمی' : ''}</td>
                    <td>{role.descriptionFa || '—'}</td>
                    <td>{money(role.userCount)}</td>
                    <td>{money(role.permissions.length)} دسترسی</td>
                    <td>
                      <button className="text-button" onClick={() => selectRole(role)}>
                        ماتریس دسترسی
                      </button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          <form className="admin-form" onSubmit={createRole}>
            <h2>نقش تازه</h2>
            <div className="admin-form-grid">
              <label>کد نقش (انگلیسی)
                <input value={roleForm.code} dir="ltr"
                  onChange={e => setRoleForm({ ...roleForm, code: e.target.value })}
                  placeholder="مثلاً senior-sales" />
              </label>
              <label>نام فارسی
                <input value={roleForm.nameFa}
                  onChange={e => setRoleForm({ ...roleForm, nameFa: e.target.value })} />
              </label>
              <label>شرح
                <input value={roleForm.descriptionFa}
                  onChange={e => setRoleForm({ ...roleForm, descriptionFa: e.target.value })} />
              </label>
            </div>
            <button className="primary-button" disabled={roleSaving}>
              {roleSaving ? 'در حال ساخت…' : 'ساخت نقش'}
            </button>
          </form>

          {selectedRole && (
            <div className="admin-form">
              <h2>ماتریس دسترسی «{selectedRole.nameFa}»</h2>
              {selectedRole.code === 'system-admin' ? (
                <p>
                  نقش مدیر سیستم همیشه همه‌ی دسترسی‌ها را دارد و ماتریسش
                  قابل ویرایش نیست؛ این قفل سمت سرور هم اعمال می‌شود.
                </p>
              ) : (
                <p>دسترسی‌های این نقش را انتخاب و ذخیره کنید. سرور مرجع نهایی است و هر عملیات بدون دسترسی با خطای ۴۰۳ رد می‌شود.</p>
              )}
              {permissionCategories.map(([category, items]) => (
                <fieldset key={category}>
                  <legend>{category}</legend>
                  {items.map(permission => (
                    <label key={permission.code} className="admin-check">
                      <input type="checkbox"
                        disabled={selectedRole.code === 'system-admin'}
                        checked={matrixDraft.includes(permission.code)}
                        onChange={() => toggleMatrixPermission(permission.code)} />
                      {permission.nameFa} <small dir="ltr">({permission.code})</small>
                    </label>
                  ))}
                </fieldset>
              ))}
              {selectedRole.code !== 'system-admin' && (
                <button className="primary-button" disabled={roleSaving}
                  onClick={saveMatrix}>
                  {roleSaving ? 'در حال ذخیره…' : 'ذخیره ماتریس دسترسی'}
                </button>
              )}
            </div>
          )}
        </>
      )}

      {tab === 'audit' && canAudit && (
        <>
          <div className="admin-form">
            <h2>فیلتر گزارش ممیزی</h2>
            <div className="admin-form-grid">
              <label>کاربر انجام‌دهنده
                {users.length > 0 ? (
                  <select value={auditFilters.actorUserId}
                    onChange={e => setAuditFilters({ ...auditFilters, actorUserId: e.target.value })}>
                    <option value="">همه کاربران</option>
                    {users.map(user => (
                      <option key={user.id} value={user.id}>
                        {user.displayName} ({user.username})
                      </option>
                    ))}
                  </select>
                ) : (
                  <input value={auditFilters.actorUserId} inputMode="numeric"
                    placeholder="شناسه کاربر"
                    onChange={e => setAuditFilters({ ...auditFilters, actorUserId: e.target.value })} />
                )}
              </label>
              <label>عملیات (کد)
                <input value={auditFilters.action} dir="ltr"
                  placeholder="مثلاً order.confirm"
                  onChange={e => setAuditFilters({ ...auditFilters, action: e.target.value })} />
              </label>
              <label>نوع موجودیت
                <input value={auditFilters.entityType} dir="ltr"
                  placeholder="مثلاً SalesOrder"
                  onChange={e => setAuditFilters({ ...auditFilters, entityType: e.target.value })} />
              </label>
              <label>از تاریخ
                <input type="datetime-local" value={auditFilters.from}
                  onChange={e => setAuditFilters({ ...auditFilters, from: e.target.value })} />
              </label>
              <label>تا تاریخ
                <input type="datetime-local" value={auditFilters.to}
                  onChange={e => setAuditFilters({ ...auditFilters, to: e.target.value })} />
              </label>
            </div>
            <div className="admin-actions">
              <button className="primary-button" disabled={auditLoading}
                onClick={() => loadAudit(1)}>
                {auditLoading ? 'در حال دریافت…' : 'اعمال فیلتر'}
              </button>
              <button className="secondary-button" onClick={verifyChain}>
                بررسی سلامت زنجیره ممیزی
              </button>
            </div>
            {verifyResult && <div className="admin-notice" role="status">{verifyResult}</div>}
            <p>{money(auditTotal)} رکورد ممیزی با این فیلترها پیدا شد. این گزارش فقط خواندنی است و در پایگاه داده هم ویرایش و حذف آن ممنوع است.</p>
          </div>

          <div className="table-wrap">
            <table>
              <thead><tr>
                <th>زمان</th><th>انجام‌دهنده</th><th>عملیات</th>
                <th>موجودیت</th><th>نتیجه</th><th>دلیل</th>
              </tr></thead>
              <tbody>
                {auditItems.map(item => (
                  <tr key={item.id}>
                    <td>{dateTime(item.occurredAtUtc)}</td>
                    <td>{item.actorDisplayName || item.actorUsername || 'سیستم'}
                      {item.actorUsername && <><br /><small dir="ltr">{item.actorUsername}</small></>}</td>
                    <td dir="ltr">{item.action}</td>
                    <td>{item.entityType}{item.entityId ? ` #${item.entityId}` : ''}</td>
                    <td>{item.outcome}</td>
                    <td>{item.reason || '—'}</td>
                  </tr>
                ))}
                {auditItems.length === 0 && (
                  <tr><td colSpan={6}>رکوردی با این فیلترها نیست.</td></tr>
                )}
              </tbody>
            </table>
          </div>
          <div className="admin-actions">
            <button className="secondary-button" disabled={auditPage <= 1 || auditLoading}
              onClick={() => loadAudit(auditPage - 1)}>صفحه قبل</button>
            <span>صفحه {money(auditPage)}</span>
            <button className="secondary-button"
              disabled={auditLoading || auditPage * 50 >= auditTotal}
              onClick={() => loadAudit(auditPage + 1)}>صفحه بعد</button>
          </div>
        </>
      )}
    </section>
  )
}
