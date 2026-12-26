import { useEffect, useState } from 'react'
import { apiFetch, hasPermission } from './api'
import { formatJalali, parseJalaliInput } from './jalali'

// مدیریت ناوگان و مسیرهای توزیع (فاز A؛ سند طراحی
// docs/design/distribution-fleet-fa.md): خودرو با انبار در راه
// اختصاصی، راننده با اتصال اختیاری به حساب کاربری و مسیر با انتساب
// مشتری. سفر و بارگیری روی خودرو در فاز B می‌آید. سرور مرجع نهایی
// دسترسی است؛ مخفی‌کردن دکمه‌ها فقط تجربه‌ی کاربری است.

type Vehicle = {
  id: number; plateNumber: string; type: string; typeLabel: string
  capacityWeightKg?: number | null; capacityVolumeM3?: number | null
  isRefrigerated: boolean; status: string; statusLabel: string
  warehouseId: number; warehouseCode?: string; warehouseName?: string
  warehouseIsActive?: boolean; stockQuantity: number
  notes?: string | null
}
type Driver = {
  id: number; fullName: string; phone: string
  licenseNumber?: string | null; licenseType?: string | null
  licenseExpiryDate?: string | null; licenseExpired: boolean
  isActive: boolean; userId?: number | null; username?: string | null
  userDisplayName?: string | null; notes?: string | null
}
type Route = {
  id: number; code: string; name: string; city?: string | null
  area?: string | null; description?: string | null; isActive: boolean
  centerLatitude?: number | null; centerLongitude?: number | null
  customerCount: number
}
type UserOption = {
  id: number; username: string; displayName: string; isActive: boolean
  linkedDriverId?: number | null; linkedDriverName?: string | null
}
type CustomerOption = {
  id: number; code: string; name: string; city?: string | null
  isActive: boolean; routeId?: number | null; routeName?: string | null
}

const faNumber = (value?: number | null) =>
  value === null || value === undefined
    ? 'نامشخص'
    : new Intl.NumberFormat('fa-IR', { maximumFractionDigits: 3 }).format(value)

async function readBody(response: Response) {
  return response.json().catch(() => null)
}

async function request(path: string, init: RequestInit = {}) {
  const response = await apiFetch(path, {
    ...init,
    headers: { 'Content-Type': 'application/json', ...(init.headers ?? {}) },
  })
  const body = await readBody(response)
  if (!response.ok)
    throw new Error(body?.error || 'درخواست انجام نشد؛ دوباره تلاش کنید.')
  return body
}

const vehicleTypes = [
  ['Pickup', 'وانت'], ['Truck', 'کامیون'], ['Van', 'ون'],
  ['Motorcycle', 'موتورسیکلت'], ['Other', 'سایر'],
] as const
const vehicleStatuses = [
  ['Active', 'فعال'], ['Maintenance', 'در تعمیر'], ['Inactive', 'غیرفعال'],
] as const

export default function FleetPage() {
  const canVehiclesView = hasPermission('fleet.vehicles.view')
  const canVehiclesManage = hasPermission('fleet.vehicles.manage')
  const canVehiclesDelete = hasPermission('fleet.vehicles.delete')
  const canDriversView = hasPermission('fleet.drivers.view')
  const canDriversManage = hasPermission('fleet.drivers.manage')
  const canDriversDelete = hasPermission('fleet.drivers.delete')
  const canRoutesView = hasPermission('fleet.routes.view')
  const canRoutesManage = hasPermission('fleet.routes.manage')
  const canRoutesDelete = hasPermission('fleet.routes.delete')
  const canAssign = hasPermission('fleet.routes.assign')
  const canCustomersView = hasPermission('customers.view')

  const [tab, setTab] = useState<'vehicles' | 'drivers' | 'routes'>(
    canVehiclesView ? 'vehicles' : canDriversView ? 'drivers' : 'routes')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [saving, setSaving] = useState(false)
  const [vehicles, setVehicles] = useState<Vehicle[]>([])
  const [drivers, setDrivers] = useState<Driver[]>([])
  const [routes, setRoutes] = useState<Route[]>([])
  const [userOptions, setUserOptions] = useState<UserOption[]>([])
  const [customers, setCustomers] = useState<CustomerOption[]>([])

  const [vehicleForm, setVehicleForm] = useState({
    id: 0, plateNumber: '', type: 'Pickup', capacityWeightKg: '',
    capacityVolumeM3: '', isRefrigerated: false, status: 'Active',
    notes: '',
  })
  const [driverForm, setDriverForm] = useState({
    id: 0, fullName: '', phone: '', licenseNumber: '', licenseType: '',
    licenseExpiryJalali: '', isActive: true, userId: '', notes: '',
  })
  const [routeForm, setRouteForm] = useState({
    id: 0, code: '', name: '', city: '', area: '', description: '',
    isActive: true, centerLatitude: '', centerLongitude: '',
  })
  const [assignRouteId, setAssignRouteId] = useState('')
  const [assignCustomerIds, setAssignCustomerIds] = useState<number[]>([])

  async function loadAll() {
    const jobs: Promise<void>[] = []
    if (canVehiclesView)
      jobs.push(request('/api/v1/fleet/vehicles')
        .then(body => setVehicles(body.items as Vehicle[])))
    if (canDriversView)
      jobs.push(request('/api/v1/fleet/drivers')
        .then(body => setDrivers(body.items as Driver[])))
    if (canRoutesView)
      jobs.push(request('/api/v1/fleet/routes')
        .then(body => setRoutes(body.items as Route[])))
    if (canDriversManage)
      jobs.push(request('/api/v1/fleet/driver-user-options')
        .then(body => setUserOptions(body.items as UserOption[])))
    if (canAssign && canCustomersView)
      jobs.push(request('/api/v1/customers?pageSize=500')
        .then(body => setCustomers(body.items as CustomerOption[])))
    await Promise.all(jobs)
  }

  useEffect(() => {
    loadAll().catch((err: Error) => setError(err.message))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  async function run(action: () => Promise<string>) {
    setSaving(true); setError(''); setNotice('')
    try {
      setNotice(await action())
      await loadAll()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setSaving(false)
    }
  }

  function submitVehicle() {
    const body = {
      plateNumber: vehicleForm.plateNumber.trim(),
      type: vehicleForm.type,
      capacityWeightKg: vehicleForm.capacityWeightKg === ''
        ? null : Number(vehicleForm.capacityWeightKg),
      capacityVolumeM3: vehicleForm.capacityVolumeM3 === ''
        ? null : Number(vehicleForm.capacityVolumeM3),
      isRefrigerated: vehicleForm.isRefrigerated,
      status: vehicleForm.status,
      notes: vehicleForm.notes.trim() || null,
      idempotencyKey: vehicleForm.id === 0
        ? `fleet-vehicle-${Date.now()}` : null,
    }
    return run(async () => {
      if (vehicleForm.id === 0)
        await request('/api/v1/fleet/vehicles', {
          method: 'POST', body: JSON.stringify(body),
        })
      else
        await request(`/api/v1/fleet/vehicles/${vehicleForm.id}`, {
          method: 'PUT', body: JSON.stringify(body),
        })
      setVehicleForm({
        id: 0, plateNumber: '', type: 'Pickup', capacityWeightKg: '',
        capacityVolumeM3: '', isRefrigerated: false, status: 'Active',
        notes: '',
      })
      return vehicleForm.id === 0
        ? 'خودرو ثبت شد و انبار در راه اختصاصی آن ساخته شد.'
        : 'خودرو به‌روز شد.'
    })
  }

  function submitDriver() {
    let licenseExpiryDate: string | null = null
    if (driverForm.licenseExpiryJalali.trim()) {
      licenseExpiryDate = parseJalaliInput(driverForm.licenseExpiryJalali)
      if (!licenseExpiryDate) {
        setError('تاریخ انقضای گواهینامه معتبر نیست؛ جلالی و به شکل ۱۴۰۶/۰۱/۱۵ وارد کنید.')
        return
      }
    }
    const body = {
      fullName: driverForm.fullName.trim(),
      phone: driverForm.phone.trim(),
      licenseNumber: driverForm.licenseNumber.trim() || null,
      licenseType: driverForm.licenseType.trim() || null,
      licenseExpiryDate,
      isActive: driverForm.isActive,
      userId: driverForm.userId === '' ? null : Number(driverForm.userId),
      notes: driverForm.notes.trim() || null,
      idempotencyKey: driverForm.id === 0
        ? `fleet-driver-${Date.now()}` : null,
    }
    return run(async () => {
      if (driverForm.id === 0)
        await request('/api/v1/fleet/drivers', {
          method: 'POST', body: JSON.stringify(body),
        })
      else
        await request(`/api/v1/fleet/drivers/${driverForm.id}`, {
          method: 'PUT', body: JSON.stringify(body),
        })
      setDriverForm({
        id: 0, fullName: '', phone: '', licenseNumber: '',
        licenseType: '', licenseExpiryJalali: '', isActive: true,
        userId: '', notes: '',
      })
      return driverForm.id === 0 ? 'راننده ثبت شد.' : 'راننده به‌روز شد.'
    })
  }

  function submitRoute() {
    const body = {
      code: routeForm.code.trim(),
      name: routeForm.name.trim(),
      city: routeForm.city.trim() || null,
      area: routeForm.area.trim() || null,
      description: routeForm.description.trim() || null,
      isActive: routeForm.isActive,
      centerLatitude: routeForm.centerLatitude === ''
        ? null : Number(routeForm.centerLatitude),
      centerLongitude: routeForm.centerLongitude === ''
        ? null : Number(routeForm.centerLongitude),
      idempotencyKey: routeForm.id === 0
        ? `fleet-route-${Date.now()}` : null,
    }
    return run(async () => {
      if (routeForm.id === 0)
        await request('/api/v1/fleet/routes', {
          method: 'POST', body: JSON.stringify(body),
        })
      else
        await request(`/api/v1/fleet/routes/${routeForm.id}`, {
          method: 'PUT', body: JSON.stringify(body),
        })
      setRouteForm({
        id: 0, code: '', name: '', city: '', area: '', description: '',
        isActive: true, centerLatitude: '', centerLongitude: '',
      })
      return routeForm.id === 0 ? 'مسیر توزیع ثبت شد.' : 'مسیر به‌روز شد.'
    })
  }

  function selectAssignRoute(routeId: string) {
    setAssignRouteId(routeId)
    const id = Number(routeId)
    setAssignCustomerIds(customers
      .filter(customer => customer.routeId === id)
      .map(customer => customer.id))
  }

  function submitAssignment() {
    if (!assignRouteId) {
      setError('اول مسیر را برای انتساب مشتری انتخاب کنید.')
      return
    }
    return run(async () => {
      const body = await request(
        `/api/v1/fleet/routes/${assignRouteId}/customers`, {
          method: 'PUT',
          body: JSON.stringify({ customerIds: assignCustomerIds }),
        })
      const moved = (body.movedCustomerIds as number[]).length
      const removed = (body.removedCustomerIds as number[]).length
      return `انتساب مشتری‌های مسیر ذخیره شد${moved ? `؛ ${faNumber(moved)} مشتری از مسیر دیگری منتقل شد` : ''}${removed ? ` و ${faNumber(removed)} مشتری بی‌مسیر شد` : ''}.`
    })
  }

  const activeVehicles = vehicles.filter(v => v.status === 'Active').length
  const maintenanceVehicles = vehicles
    .filter(v => v.status === 'Maintenance').length
  const activeDrivers = drivers.filter(d => d.isActive).length
  const activeRoutes = routes.filter(r => r.isActive).length

  return (
    <section className="page-content">
      <div className="page-heading">
        <div>
          <div className="eyebrow">مدیریت توزیع</div>
          <h1>ناوگان و مسیرهای توزیع</h1>
          <p>
            خودرو با انبار در راه اختصاصی، راننده با اتصال اختیاری به حساب
            کاربری و مسیر توزیع با انتساب مشتری. سفر و بارگیری روی خودرو
            در فاز بعد می‌آید.
          </p>
        </div>
      </div>
      {error && <div className="auth-error" role="alert">{error}</div>}
      {notice && <div className="admin-notice">{notice}</div>}

      <div className="stats-grid">
        <div className="stat-card"><div className="stat-icon violet">▣</div>
          <div><span>خودروی فعال</span><strong>{faNumber(activeVehicles)}</strong></div></div>
        <div className="stat-card"><div className="stat-icon orange">⚙</div>
          <div><span>در تعمیر / راننده‌ی فعال</span>
            <strong>{faNumber(maintenanceVehicles)} / {faNumber(activeDrivers)}</strong></div></div>
        <div className="stat-card"><div className="stat-icon green">↗</div>
          <div><span>مسیر فعال</span><strong>{faNumber(activeRoutes)}</strong></div></div>
      </div>

      <div className="admin-tabs">
        {canVehiclesView && (
          <button className={tab === 'vehicles' ? 'selected' : ''}
            onClick={() => setTab('vehicles')}>خودروها</button>)}
        {canDriversView && (
          <button className={tab === 'drivers' ? 'selected' : ''}
            onClick={() => setTab('drivers')}>راننده‌ها</button>)}
        {canRoutesView && (
          <button className={tab === 'routes' ? 'selected' : ''}
            onClick={() => setTab('routes')}>مسیرها و انتساب مشتری</button>)}
      </div>

      {tab === 'vehicles' && canVehiclesView && (
        <>
          {canVehiclesManage && (
            <section className="admin-form">
              <h2>{vehicleForm.id ? 'ویرایش خودرو' : 'خودروی تازه'}</h2>
              <div className="admin-form-grid">
                <label>پلاک
                  <input value={vehicleForm.plateNumber}
                    onChange={e => setVehicleForm({ ...vehicleForm, plateNumber: e.target.value })}
                    placeholder="مثلاً ۱۲ ب ۳۴۵" /></label>
                <label>نوع خودرو
                  <select value={vehicleForm.type}
                    onChange={e => setVehicleForm({ ...vehicleForm, type: e.target.value })}>
                    {vehicleTypes.map(([value, label]) => (
                      <option key={value} value={value}>{label}</option>))}
                  </select></label>
                <label>ظرفیت وزن (کیلوگرم، اختیاری)
                  <input inputMode="decimal" value={vehicleForm.capacityWeightKg}
                    onChange={e => setVehicleForm({ ...vehicleForm, capacityWeightKg: e.target.value })} /></label>
                <label>ظرفیت حجم (مترمکعب، اختیاری)
                  <input inputMode="decimal" value={vehicleForm.capacityVolumeM3}
                    onChange={e => setVehicleForm({ ...vehicleForm, capacityVolumeM3: e.target.value })} /></label>
                <label>وضعیت
                  <select value={vehicleForm.status}
                    onChange={e => setVehicleForm({ ...vehicleForm, status: e.target.value })}>
                    {vehicleStatuses.map(([value, label]) => (
                      <option key={value} value={value}>{label}</option>))}
                  </select></label>
                <label className="admin-check">
                  <input type="checkbox" checked={vehicleForm.isRefrigerated}
                    onChange={e => setVehicleForm({ ...vehicleForm, isRefrigerated: e.target.checked })} />
                  یخچال‌دار</label>
                <label>توضیحات
                  <input value={vehicleForm.notes}
                    onChange={e => setVehicleForm({ ...vehicleForm, notes: e.target.value })} /></label>
              </div>
              <div className="admin-actions">
                <button className="primary-button" disabled={saving}
                  onClick={submitVehicle}>
                  {vehicleForm.id ? 'ذخیره‌ی ویرایش' : 'ثبت خودرو'}</button>
                {vehicleForm.id !== 0 && (
                  <button className="secondary-button" onClick={() => setVehicleForm({
                    id: 0, plateNumber: '', type: 'Pickup',
                    capacityWeightKg: '', capacityVolumeM3: '',
                    isRefrigerated: false, status: 'Active', notes: '',
                  })}>انصراف از ویرایش</button>)}
              </div>
            </section>
          )}
          <section className="table-card">
            <div className="table-heading"><div><h2>خودروها</h2>
              <span>موجودی هر خودرو در انبار در راه اختصاصی خودش است و قابل فروش نیست.</span></div></div>
            <div className="table-wrap"><table>
              <thead><tr><th>پلاک</th><th>نوع</th><th>ظرفیت</th><th>یخچال</th>
                <th>وضعیت</th><th>انبار خودرو</th><th>موجودی روی خودرو</th><th>عملیات</th></tr></thead>
              <tbody>
                {vehicles.map(vehicle => (
                  <tr key={vehicle.id}>
                    <td className="product-name">{vehicle.plateNumber}</td>
                    <td>{vehicle.typeLabel}</td>
                    <td>{faNumber(vehicle.capacityWeightKg)} کیلوگرم / {faNumber(vehicle.capacityVolumeM3)} مترمکعب</td>
                    <td>{vehicle.isRefrigerated ? 'دارد' : 'ندارد'}</td>
                    <td><span className={`status ${vehicle.status === 'Active' ? 'status-active' : 'status-inactive'}`}>
                      <i />{vehicle.statusLabel}</span></td>
                    <td>{vehicle.warehouseName ?? '—'}
                      {vehicle.warehouseCode && <> (<span className="product-code">{vehicle.warehouseCode}</span>)</>}</td>
                    <td>{faNumber(vehicle.stockQuantity)}</td>
                    <td><div className="row-actions">
                      {canVehiclesManage && (
                        <button title="ویرایش" onClick={() => setVehicleForm({
                          id: vehicle.id, plateNumber: vehicle.plateNumber,
                          type: vehicle.type,
                          capacityWeightKg: vehicle.capacityWeightKg?.toString() ?? '',
                          capacityVolumeM3: vehicle.capacityVolumeM3?.toString() ?? '',
                          isRefrigerated: vehicle.isRefrigerated,
                          status: vehicle.status, notes: vehicle.notes ?? '',
                        })}>✎</button>)}
                      {canVehiclesManage && vehicle.status !== 'Active' && (
                        <button title="فعال‌سازی" onClick={() => run(async () => {
                          await request(`/api/v1/fleet/vehicles/${vehicle.id}/status`, {
                            method: 'POST', body: JSON.stringify({ status: 'Active' }),
                          })
                          return 'خودرو فعال شد.'
                        })}>✓</button>)}
                      {canVehiclesManage && vehicle.status === 'Active' && (
                        <button title="غیرفعال‌سازی" onClick={() => run(async () => {
                          await request(`/api/v1/fleet/vehicles/${vehicle.id}/status`, {
                            method: 'POST', body: JSON.stringify({ status: 'Inactive' }),
                          })
                          return 'خودرو غیرفعال شد.'
                        })}>⊘</button>)}
                      {canVehiclesDelete && (
                        <button className="delete-action" title="حذف" onClick={() => {
                          if (window.confirm('خودرو حذف شود؟ اگر سابقه‌ی بارگیری داشته باشد سرور حذف را رد می‌کند.'))
                            run(async () => {
                              await request(`/api/v1/fleet/vehicles/${vehicle.id}`,
                                { method: 'DELETE' })
                              return 'خودرو حذف شد.'
                            })
                        }}>🗑</button>)}
                    </div></td>
                  </tr>))}
                {vehicles.length === 0 && (
                  <tr><td colSpan={8} className="empty-state">هنوز خودرویی ثبت نشده است.</td></tr>)}
              </tbody>
            </table></div>
          </section>
        </>
      )}

      {tab === 'drivers' && canDriversView && (
        <>
          {canDriversManage && (
            <section className="admin-form">
              <h2>{driverForm.id ? 'ویرایش راننده' : 'راننده‌ی تازه'}</h2>
              <div className="admin-form-grid">
                <label>نام و نام خانوادگی
                  <input value={driverForm.fullName}
                    onChange={e => setDriverForm({ ...driverForm, fullName: e.target.value })} /></label>
                <label>شماره تماس
                  <input value={driverForm.phone}
                    onChange={e => setDriverForm({ ...driverForm, phone: e.target.value })}
                    placeholder="۰۹۱۲…" /></label>
                <label>شماره گواهینامه (اختیاری)
                  <input value={driverForm.licenseNumber}
                    onChange={e => setDriverForm({ ...driverForm, licenseNumber: e.target.value })} /></label>
                <label>نوع گواهینامه (اختیاری)
                  <input value={driverForm.licenseType}
                    onChange={e => setDriverForm({ ...driverForm, licenseType: e.target.value })}
                    placeholder="مثلاً پایه دو" /></label>
                <label>انقضای گواهینامه (جلالی، اختیاری)
                  <input value={driverForm.licenseExpiryJalali}
                    onChange={e => setDriverForm({ ...driverForm, licenseExpiryJalali: e.target.value })}
                    placeholder="۱۴۰۶/۰۱/۱۵" /></label>
                <label>حساب کاربری متصل (اختیاری)
                  <select value={driverForm.userId}
                    onChange={e => setDriverForm({ ...driverForm, userId: e.target.value })}>
                    <option value="">بدون حساب کاربری</option>
                    {userOptions.map(user => (
                      <option key={user.id} value={user.id}
                        disabled={!user.isActive
                          || (user.linkedDriverId !== null
                            && user.linkedDriverId !== undefined
                            && user.linkedDriverId !== driverForm.id)}>
                        {user.displayName} ({user.username})
                        {!user.isActive ? ' — غیرفعال' : ''}
                        {user.linkedDriverName && user.linkedDriverId !== driverForm.id
                          ? ` — وصل به ${user.linkedDriverName}` : ''}
                      </option>))}
                  </select></label>
                <label className="admin-check">
                  <input type="checkbox" checked={driverForm.isActive}
                    onChange={e => setDriverForm({ ...driverForm, isActive: e.target.checked })} />
                  فعال</label>
                <label>توضیحات
                  <input value={driverForm.notes}
                    onChange={e => setDriverForm({ ...driverForm, notes: e.target.value })} /></label>
              </div>
              <div className="admin-actions">
                <button className="primary-button" disabled={saving}
                  onClick={submitDriver}>
                  {driverForm.id ? 'ذخیره‌ی ویرایش' : 'ثبت راننده'}</button>
                {driverForm.id !== 0 && (
                  <button className="secondary-button" onClick={() => setDriverForm({
                    id: 0, fullName: '', phone: '', licenseNumber: '',
                    licenseType: '', licenseExpiryJalali: '', isActive: true,
                    userId: '', notes: '',
                  })}>انصراف از ویرایش</button>)}
              </div>
            </section>
          )}
          <section className="table-card">
            <div className="table-heading"><div><h2>راننده‌ها</h2>
              <span>اتصال به حساب کاربری برای دیدن سفرهای خود راننده در فاز بعد لازم است.</span></div></div>
            <div className="table-wrap"><table>
              <thead><tr><th>نام</th><th>تماس</th><th>گواهینامه</th>
                <th>حساب کاربری</th><th>وضعیت</th><th>عملیات</th></tr></thead>
              <tbody>
                {drivers.map(driver => (
                  <tr key={driver.id}>
                    <td className="product-name">{driver.fullName}</td>
                    <td>{driver.phone}</td>
                    <td>{driver.licenseType ?? '—'}
                      {driver.licenseNumber && <> · {driver.licenseNumber}</>}
                      {driver.licenseExpiryDate && (
                        <> · انقضا {formatJalali(driver.licenseExpiryDate)}
                          {driver.licenseExpired && (
                            <span className="severity-badge severity-warning">منقضی</span>)}</>)}
                    </td>
                    <td>{driver.username
                      ? `${driver.userDisplayName ?? ''} (${driver.username})`
                      : 'بدون حساب'}</td>
                    <td><span className={`status ${driver.isActive ? 'status-active' : 'status-inactive'}`}>
                      <i />{driver.isActive ? 'فعال' : 'غیرفعال'}</span></td>
                    <td><div className="row-actions">
                      {canDriversManage && (
                        <button title="ویرایش" onClick={() => setDriverForm({
                          id: driver.id, fullName: driver.fullName,
                          phone: driver.phone,
                          licenseNumber: driver.licenseNumber ?? '',
                          licenseType: driver.licenseType ?? '',
                          licenseExpiryJalali: driver.licenseExpiryDate
                            ? formatJalali(driver.licenseExpiryDate) : '',
                          isActive: driver.isActive,
                          userId: driver.userId?.toString() ?? '',
                          notes: driver.notes ?? '',
                        })}>✎</button>)}
                      {canDriversManage && (
                        <button title={driver.isActive ? 'غیرفعال‌سازی' : 'فعال‌سازی'}
                          onClick={() => run(async () => {
                            await request(
                              `/api/v1/fleet/drivers/${driver.id}/${driver.isActive ? 'deactivate' : 'activate'}`,
                              { method: 'POST', body: JSON.stringify({}) })
                            return driver.isActive
                              ? 'راننده غیرفعال شد.' : 'راننده فعال شد.'
                          })}>{driver.isActive ? '⊘' : '✓'}</button>)}
                      {canDriversDelete && (
                        <button className="delete-action" title="حذف" onClick={() => {
                          if (window.confirm('راننده حذف شود؟'))
                            run(async () => {
                              await request(`/api/v1/fleet/drivers/${driver.id}`,
                                { method: 'DELETE' })
                              return 'راننده حذف شد.'
                            })
                        }}>🗑</button>)}
                    </div></td>
                  </tr>))}
                {drivers.length === 0 && (
                  <tr><td colSpan={6} className="empty-state">هنوز راننده‌ای ثبت نشده است.</td></tr>)}
              </tbody>
            </table></div>
          </section>
        </>
      )}

      {tab === 'routes' && canRoutesView && (
        <>
          {canRoutesManage && (
            <section className="admin-form">
              <h2>{routeForm.id ? 'ویرایش مسیر' : 'مسیر تازه'}</h2>
              <div className="admin-form-grid">
                <label>کد مسیر
                  <input value={routeForm.code}
                    onChange={e => setRouteForm({ ...routeForm, code: e.target.value })}
                    placeholder="مثلاً R-1" /></label>
                <label>نام مسیر
                  <input value={routeForm.name}
                    onChange={e => setRouteForm({ ...routeForm, name: e.target.value })}
                    placeholder="مثلاً مسیر شمال تهران" /></label>
                <label>شهر
                  <input value={routeForm.city}
                    onChange={e => setRouteForm({ ...routeForm, city: e.target.value })} /></label>
                <label>ناحیه
                  <input value={routeForm.area}
                    onChange={e => setRouteForm({ ...routeForm, area: e.target.value })} /></label>
                <label>عرض جغرافیایی مرکز (اختیاری)
                  <input inputMode="decimal" value={routeForm.centerLatitude}
                    onChange={e => setRouteForm({ ...routeForm, centerLatitude: e.target.value })} /></label>
                <label>طول جغرافیایی مرکز (اختیاری)
                  <input inputMode="decimal" value={routeForm.centerLongitude}
                    onChange={e => setRouteForm({ ...routeForm, centerLongitude: e.target.value })} /></label>
                <label className="admin-check">
                  <input type="checkbox" checked={routeForm.isActive}
                    onChange={e => setRouteForm({ ...routeForm, isActive: e.target.checked })} />
                  فعال</label>
                <label>شرح
                  <input value={routeForm.description}
                    onChange={e => setRouteForm({ ...routeForm, description: e.target.value })} /></label>
              </div>
              <div className="admin-actions">
                <button className="primary-button" disabled={saving}
                  onClick={submitRoute}>
                  {routeForm.id ? 'ذخیره‌ی ویرایش' : 'ثبت مسیر'}</button>
                {routeForm.id !== 0 && (
                  <button className="secondary-button" onClick={() => setRouteForm({
                    id: 0, code: '', name: '', city: '', area: '',
                    description: '', isActive: true, centerLatitude: '',
                    centerLongitude: '',
                  })}>انصراف از ویرایش</button>)}
              </div>
            </section>
          )}
          <section className="table-card">
            <div className="table-heading"><div><h2>مسیرهای توزیع</h2>
              <span>هر مشتری یک مسیر اصلی دارد؛ ترتیب ویزیت از ترتیب انتساب ساخته می‌شود.</span></div></div>
            <div className="table-wrap"><table>
              <thead><tr><th>کد</th><th>نام</th><th>شهر / ناحیه</th>
                <th>مشتری منتسب</th><th>وضعیت</th><th>عملیات</th></tr></thead>
              <tbody>
                {routes.map(route => (
                  <tr key={route.id}>
                    <td><span className="product-code">{route.code}</span></td>
                    <td className="product-name">{route.name}</td>
                    <td>{route.city ?? '—'}{route.area && <> / {route.area}</>}</td>
                    <td>{faNumber(route.customerCount)}</td>
                    <td><span className={`status ${route.isActive ? 'status-active' : 'status-inactive'}`}>
                      <i />{route.isActive ? 'فعال' : 'غیرفعال'}</span></td>
                    <td><div className="row-actions">
                      {canRoutesManage && (
                        <button title="ویرایش" onClick={() => setRouteForm({
                          id: route.id, code: route.code, name: route.name,
                          city: route.city ?? '', area: route.area ?? '',
                          description: route.description ?? '',
                          isActive: route.isActive,
                          centerLatitude: route.centerLatitude?.toString() ?? '',
                          centerLongitude: route.centerLongitude?.toString() ?? '',
                        })}>✎</button>)}
                      {canRoutesManage && (
                        <button title={route.isActive ? 'غیرفعال‌سازی' : 'فعال‌سازی'}
                          onClick={() => run(async () => {
                            await request(
                              `/api/v1/fleet/routes/${route.id}/${route.isActive ? 'deactivate' : 'activate'}`,
                              { method: 'POST', body: JSON.stringify({}) })
                            return route.isActive
                              ? 'مسیر غیرفعال شد.' : 'مسیر فعال شد.'
                          })}>{route.isActive ? '⊘' : '✓'}</button>)}
                      {canRoutesDelete && (
                        <button className="delete-action" title="حذف" onClick={() => {
                          if (window.confirm('مسیر حذف شود؟ اگر مشتری منتسب داشته باشد سرور حذف را رد می‌کند.'))
                            run(async () => {
                              await request(`/api/v1/fleet/routes/${route.id}`,
                                { method: 'DELETE' })
                              return 'مسیر حذف شد.'
                            })
                        }}>🗑</button>)}
                    </div></td>
                  </tr>))}
                {routes.length === 0 && (
                  <tr><td colSpan={6} className="empty-state">هنوز مسیری ثبت نشده است.</td></tr>)}
              </tbody>
            </table></div>
          </section>

          {canAssign && (
            <section className="admin-form">
              <h2>انتساب مشتری به مسیر</h2>
              {!canCustomersView
                ? <p>برای انتساب مشتری، دسترسی مشاهده‌ی مشتریان هم لازم است.</p>
                : (
                  <>
                    <div className="admin-form-grid">
                      <label>مسیر
                        <select value={assignRouteId}
                          onChange={e => selectAssignRoute(e.target.value)}>
                          <option value="">مسیر را انتخاب کنید</option>
                          {routes.filter(route => route.isActive).map(route => (
                            <option key={route.id} value={route.id}>
                              {route.code} — {route.name}
                              ({faNumber(route.customerCount)} مشتری)
                            </option>))}
                        </select></label>
                    </div>
                    {assignRouteId && (
                      <fieldset>
                        <legend>مشتری‌های این مسیر (ترتیب انتخاب، ترتیب ویزیت است)</legend>
                        {customers.map(customer => (
                          <label key={customer.id} className="admin-check">
                            <input type="checkbox"
                              checked={assignCustomerIds.includes(customer.id)}
                              onChange={e => setAssignCustomerIds(current =>
                                e.target.checked
                                  ? [...current, customer.id]
                                  : current.filter(id => id !== customer.id))} />
                            {customer.code} — {customer.name}
                            {customer.city && <> ({customer.city})</>}
                            {!customer.isActive && ' — غیرفعال'}
                            {customer.routeId !== null
                              && customer.routeId !== undefined
                              && customer.routeId !== Number(assignRouteId)
                              && ` — اکنون در مسیر ${customer.routeName ?? ''}`}
                          </label>))}
                        {customers.length === 0 && (
                          <span>مشتری‌ای برای انتساب نیست.</span>)}
                      </fieldset>
                    )}
                    <div className="admin-actions">
                      <button className="primary-button" disabled={saving}
                        onClick={submitAssignment}>
                        ذخیره‌ی انتساب‌ها</button>
                    </div>
                  </>
                )}
            </section>
          )}
        </>
      )}
    </section>
  )
}
