import { useCallback, useEffect, useState } from 'react'
import { apiFetch, hasPermission } from './api'
import { formatJalali, parseJalaliInput, todayJalaliInput } from './jalali'

// سفر توزیع و وصول راننده (فاز B؛ سند طراحی
// docs/design/distribution-fleet-fa.md بخش‌های ۴ تا ۷): برنامه‌ریز
// سفر برای مدیر توزیع/انبار و نمای موبایل «سفرهای من» برای راننده.
// سرور مرجع نهایی دسترسی و مالکیت است؛ مخفی‌کردن دکمه‌ها فقط تجربه‌ی
// کاربری است. تاریخ‌ها جلالی نمایش داده و ذخیره‌سازی UTC است.

type Capacity = {
  weightKg?: number | null; volumeM3?: number | null
  capacityWeightKg?: number | null; capacityVolumeM3?: number | null
  unknownWeightLines: number; unknownVolumeLines: number
  overWeight: boolean; overVolume: boolean; coldChainViolation: boolean
  warnings: string[]
}
type TripSummary = {
  id: number; tripNumber: string; tripDate: string
  status: string; statusLabel: string; allowedTransitions: string[]
  vehicleId: number; vehiclePlate?: string; vehicleTypeLabel?: string
  isRefrigerated?: boolean
  capacityWeightKg?: number | null; capacityVolumeM3?: number | null
  driverId: number; driverName?: string; driverPhone?: string
  routeId?: number | null; routeName?: string | null
  notes?: string | null; stopCount: number
  deliveredStopCount: number; failedStopCount: number
  capacity?: Capacity | null
}
type StopLine = {
  orderLineId: number; productId: number; productName?: string
  unit?: string; baseQuantity: number; loadedQuantity: number
  deliveredQuantity: number; returnedQuantity: number
  remainingToLoad: number; loadedUndelivered: number
  unitPrice: number; lineTotal: number
}
type Stop = {
  id: number; sequence: number; status: string; statusLabel: string
  salesOrderId: number; orderNumber?: string; orderStatus?: string
  orderStatusLabel?: string; orderGrandTotal?: number
  customerId: number; customerName?: string; customerPhone?: string
  customerCity?: string; customerAddress?: string
  failureReason?: string | null; receiverName?: string | null
  deliveryNotes?: string | null; lines: StopLine[]
}
type Collection = {
  id: number; collectionNumber: string; tripId: number
  tripNumber?: string; driverId: number; driverName?: string
  customerName?: string; paymentNumber?: string; amount: number
  method: string; methodLabel: string; status: string
  statusLabel: string; collectedAt: string
}
type Balance = {
  driverId: number; driverName: string; cashPending: number
  cardPending: number; chequePending: number; totalPending: number
  pendingCount: number; oldestCollectedAt?: string | null
}
type TripDetail = {
  trip: TripSummary; stops: Stop[]; collections: Collection[]
  pendingCollectionTotal: number
  vehicleStock: { productId: number; productName: string; unit: string; quantity: number }[]
  invoices: {
    id: number; invoiceNumber: string; salesOrderId: number
    grandTotal: number; amountPaid: number; amountRemaining: number
    dueDate: string
  }[]
  returns: {
    id: number; returnNumber: string; salesOrderId: number
    status: string; statusLabel: string; reason: string
    lines: { productId: number; productName?: string; quantity: number }[]
  }[]
}
type AssignableOrder = {
  orderId: number; orderNumber: string; status: string
  statusLabel: string; customerName?: string; customerCity?: string
  routeSequence?: number | null; grandTotal: number
  weightKg?: number | null; volumeM3?: number | null
  unknownWeightLines: number; requiresRefrigeration: boolean
  lineCount: number
}
type Option = { id: number; label: string }

const faNumber = (value?: number | null) =>
  value === null || value === undefined
    ? 'نامشخص'
    : new Intl.NumberFormat('fa-IR', { maximumFractionDigits: 3 }).format(value)
const faMoney = (value?: number | null) =>
  `${new Intl.NumberFormat('fa-IR').format(value ?? 0)} تومان`

const transitionLabels: Record<string, string> = {
  Loading: 'شروع بارگیری',
  Loaded: 'بارگیری کامل شد',
  Departed: 'حرکت خودرو',
  InProgress: 'شروع تحویل‌ها',
  Completed: 'تکمیل سفر',
  Cancelled: 'لغو سفر',
}

async function request(path: string, init: RequestInit = {}) {
  const response = await apiFetch(path, {
    ...init,
    headers: { 'Content-Type': 'application/json', ...(init.headers ?? {}) },
  })
  const body = await response.json().catch(() => null)
  if (!response.ok)
    throw new Error(body?.error || 'درخواست انجام نشد؛ دوباره تلاش کنید.')
  return body
}

const newKey = (prefix: string) =>
  `${prefix}-${Date.now()}-${Math.random().toString(36).slice(2, 8)}`

function CapacityBar({ capacity }: { capacity?: Capacity | null }) {
  if (!capacity) return null
  const percent = (used?: number | null, total?: number | null) =>
    used == null || total == null || total <= 0
      ? null
      : Math.min(100, Math.round((used / total) * 100))
  const weightPercent = percent(capacity.weightKg, capacity.capacityWeightKg)
  const volumePercent = percent(capacity.volumeM3, capacity.capacityVolumeM3)
  return (
    <div className="capacity-box">
      <div className="capacity-row">
        <span>وزن بار: {faNumber(capacity.weightKg)} از {faNumber(capacity.capacityWeightKg)} کیلوگرم</span>
        {weightPercent !== null && (
          <div className="capacity-track">
            <div className={`capacity-fill ${capacity.overWeight ? 'over' : ''}`}
              style={{ width: `${weightPercent}%` }} />
          </div>
        )}
      </div>
      <div className="capacity-row">
        <span>حجم بار: {faNumber(capacity.volumeM3)} از {faNumber(capacity.capacityVolumeM3)} مترمکعب</span>
        {volumePercent !== null && (
          <div className="capacity-track">
            <div className={`capacity-fill ${capacity.overVolume ? 'over' : ''}`}
              style={{ width: `${volumePercent}%` }} />
          </div>
        )}
      </div>
      {capacity.warnings.map((warning) => (
        <div key={warning} className="trip-warning">⚠ {warning}</div>
      ))}
    </div>
  )
}

// اقدام‌های یک توقف: بارگیری (مدیر/انبار)، تحویل، ناموفق، مرجوعی و
// وصول. در نمای راننده دکمه‌ها بزرگ و لمسی‌اند.
function StopActions({
  trip, stop, basePath, canLoad, canDeliver, canCollect, busy, run,
}: {
  trip: TripSummary; stop: Stop; basePath: string
  canLoad: boolean; canDeliver: boolean; canCollect: boolean
  busy: boolean
  run: (action: () => Promise<unknown>) => Promise<void>
}) {
  const [panel, setPanel] = useState<string | null>(null)
  const [quantities, setQuantities] = useState<Record<number, string>>({})
  const [receiver, setReceiver] = useState('')
  const [reason, setReason] = useState('')
  const [amount, setAmount] = useState('')
  const [method, setMethod] = useState('Cash')
  const [chequeNumber, setChequeNumber] = useState('')
  const [bankName, setBankName] = useState('')
  const [chequeDue, setChequeDue] = useState('')
  const [allowOver, setAllowOver] = useState(false)

  const qtyOf = (line: StopLine, fallback: number) => {
    const raw = quantities[line.orderLineId]
    return raw === undefined || raw === '' ? fallback : Number(raw)
  }
  const linesFor = (fallback: (line: StopLine) => number) =>
    stop.lines
      .map((line) => ({
        orderLineId: line.orderLineId,
        quantity: qtyOf(line, fallback(line)),
      }))
      .filter((line) => line.quantity > 0)

  const inWarehousePhase = ['Planned', 'Loading'].includes(trip.status)
  const onRoute = ['Departed', 'InProgress'].includes(trip.status)
  const stopOpen = !['Delivered', 'Failed', 'Cancelled'].includes(stop.status)

  const quantityInputs = (fallback: (line: StopLine) => number) => (
    <div className="stop-lines">
      {stop.lines.map((line) => (
        <label key={line.orderLineId} className="stop-line-row">
          <span>
            {line.productName} ({line.unit}) — سفارش {faNumber(line.baseQuantity)}
            ، بارگیری‌شده {faNumber(line.loadedQuantity)}
            ، تحویل‌شده {faNumber(line.deliveredQuantity)}
          </span>
          <input type="number" min="0" step="any"
            placeholder={String(fallback(line))}
            value={quantities[line.orderLineId] ?? ''}
            onChange={(e) => setQuantities({
              ...quantities, [line.orderLineId]: e.target.value,
            })} />
        </label>
      ))}
    </div>
  )

  return (
    <div className="stop-actions">
      <div className="row-actions">
        {canLoad && inWarehousePhase && stop.status !== 'Loaded' && (
          <button className="secondary-button" disabled={busy}
            onClick={() => setPanel(panel === 'load' ? null : 'load')}>
            بارگیری
          </button>
        )}
        {canDeliver && onRoute && stopOpen && (
          <>
            <button className="primary-button" disabled={busy}
              onClick={() => setPanel(panel === 'deliver' ? null : 'deliver')}>
              تحویل
            </button>
            <button className="secondary-button" disabled={busy}
              onClick={() => setPanel(panel === 'fail' ? null : 'fail')}>
              تحویل ناموفق
            </button>
            <button className="secondary-button" disabled={busy}
              onClick={() => setPanel(panel === 'return' ? null : 'return')}>
              مرجوعی
            </button>
          </>
        )}
        {canCollect && onRoute && (
          <button className="secondary-button" disabled={busy}
            onClick={() => setPanel(panel === 'collect' ? null : 'collect')}>
            وصول وجه
          </button>
        )}
      </div>

      {panel === 'load' && (
        <div className="stop-panel">
          <p>مقدار بارگیری هر ردیف (خالی یعنی همه‌ی باقی‌مانده)؛
            بارگیری جزئی صریح ثبت می‌شود و کالا روی خودروی سفر می‌رود.</p>
          {quantityInputs((line) => line.remainingToLoad)}
          <label className="admin-check">
            <input type="checkbox" checked={allowOver}
              onChange={(e) => setAllowOver(e.target.checked)} />
            تأیید عبور از ظرفیت/زنجیره‌ی سرد (فقط مدیر توزیع)
          </label>
          <button className="primary-button" disabled={busy} onClick={() =>
            run(async () => {
              await request(`${basePath}/stops/${stop.id}/load`, {
                method: 'POST',
                body: JSON.stringify({
                  lines: linesFor((line) => line.remainingToLoad),
                  allowOverCapacity: allowOver,
                  idempotencyKey: newKey('load'),
                }),
              })
              setPanel(null)
            })}>ثبت بارگیری</button>
        </div>
      )}

      {panel === 'deliver' && (
        <div className="stop-panel">
          <p>مقدار تحویل هر ردیف (خالی یعنی همه‌ی بارگیری‌شده‌ی
            تحویل‌نشده)؛ تحویل جزئی فاکتور همان مقدار را صادر می‌کند و
            باقی‌مانده روی خودرو می‌ماند.</p>
          {quantityInputs((line) => line.loadedUndelivered)}
          <label>نام گیرنده‌ی کالا *
            <input value={receiver} onChange={(e) => setReceiver(e.target.value)} />
          </label>
          <button className="primary-button" disabled={busy} onClick={() =>
            run(async () => {
              await request(`${basePath}/stops/${stop.id}/deliver`, {
                method: 'POST',
                body: JSON.stringify({
                  lines: linesFor((line) => line.loadedUndelivered),
                  receiverName: receiver,
                  idempotencyKey: newKey('deliver'),
                }),
              })
              setPanel(null)
            })}>ثبت تحویل و صدور فاکتور</button>
        </div>
      )}

      {panel === 'fail' && (
        <div className="stop-panel">
          <label>دلیل تحویل ناموفق *
            <input value={reason} onChange={(e) => setReason(e.target.value)}
              placeholder="مثلاً مشتری در محل نبود" />
          </label>
          <p>کالا روی خودرو می‌ماند و با برگشت خودرو تعیین‌تکلیف می‌شود.</p>
          <button className="primary-button" disabled={busy} onClick={() =>
            run(async () => {
              await request(`${basePath}/stops/${stop.id}/fail`, {
                method: 'POST', body: JSON.stringify({ reason }),
              })
              setPanel(null)
            })}>ثبت تحویل ناموفق</button>
        </div>
      )}

      {panel === 'return' && (
        <div className="stop-panel">
          <p>مرجوعی کالای تحویل‌شده؛ کالا روی خودرو می‌نشیند و پس از
            برگشت خودرو به قرنطینه می‌رود و بررسی می‌شود.</p>
          {quantityInputs(() => 0)}
          <label>دلیل مرجوعی *
            <input value={reason} onChange={(e) => setReason(e.target.value)} />
          </label>
          <button className="primary-button" disabled={busy} onClick={() =>
            run(async () => {
              await request(`${basePath}/stops/${stop.id}/return`, {
                method: 'POST',
                body: JSON.stringify({
                  lines: linesFor(() => 0), reason,
                  idempotencyKey: newKey('return'),
                }),
              })
              setPanel(null)
            })}>ثبت مرجوعی روی خودرو</button>
        </div>
      )}

      {panel === 'collect' && (
        <div className="stop-panel">
          <p>وصول نزد راننده می‌ماند و «در انتظار تحویل به خزانه» ثبت
            می‌شود؛ مانده‌ی مشتری همان لحظه کم می‌شود و مبلغ به
            فاکتورهای پرداخت‌نشده‌ی همین سفارش تخصیص می‌یابد.</p>
          <label>مبلغ (تومان) *
            <input type="number" min="0" value={amount}
              onChange={(e) => setAmount(e.target.value)} />
          </label>
          <label>روش وصول
            <select value={method} onChange={(e) => setMethod(e.target.value)}>
              <option value="Cash">نقد</option>
              <option value="Card">کارت</option>
              <option value="Cheque">چک</option>
            </select>
          </label>
          {method === 'Cheque' && (
            <>
              <label>شماره چک *
                <input value={chequeNumber}
                  onChange={(e) => setChequeNumber(e.target.value)} />
              </label>
              <label>بانک *
                <input value={bankName}
                  onChange={(e) => setBankName(e.target.value)} />
              </label>
              <label>تاریخ سررسید چک (جلالی، مثل ۱۴۰۵/۰۱/۱۵) *
                <input value={chequeDue}
                  onChange={(e) => setChequeDue(e.target.value)} />
              </label>
            </>
          )}
          <button className="primary-button" disabled={busy} onClick={() =>
            run(async () => {
              await request(`${basePath}/stops/${stop.id}/collect`, {
                method: 'POST',
                body: JSON.stringify({
                  amount: Number(amount), method,
                  cheque: method === 'Cheque'
                    ? {
                        chequeNumber, bankName,
                        dueDate: parseJalaliInput(chequeDue),
                      }
                    : null,
                  idempotencyKey: newKey('collect'),
                }),
              })
              setPanel(null)
            })}>ثبت وصول</button>
        </div>
      )}
    </div>
  )
}

function TripDetailView({
  detail, basePath, canLoad, canDeliver, canCollect, canManage,
  busy, run, reload,
}: {
  detail: TripDetail; basePath: string
  canLoad: boolean; canDeliver: boolean; canCollect: boolean
  canManage: boolean; busy: boolean
  run: (action: () => Promise<unknown>) => Promise<void>
  reload: () => Promise<void>
}) {
  const { trip } = detail
  const [cancelReason, setCancelReason] = useState('')
  const move = (stop: Stop, direction: -1 | 1) => {
    const ids = detail.stops.map((s) => s.id)
    const index = ids.indexOf(stop.id)
    const target = index + direction
    if (target < 0 || target >= ids.length) return
    ;[ids[index], ids[target]] = [ids[target], ids[index]]
    void run(async () => {
      await request(`${basePath}/stops/order`, {
        method: 'PUT', body: JSON.stringify({ stopIds: ids }),
      })
    })
  }
  return (
    <div>
      <div className="table-heading">
        <h3>{trip.tripNumber} — {trip.statusLabel}</h3>
        <span>
          {formatJalali(trip.tripDate)} | خودرو {trip.vehiclePlate}
          {trip.isRefrigerated ? ' (یخچال‌دار)' : ''} | راننده {trip.driverName}
          {trip.routeName ? ` | مسیر ${trip.routeName}` : ''}
        </span>
      </div>
      <CapacityBar capacity={trip.capacity} />
      <div className="row-actions trip-transitions">
        {trip.allowedTransitions
          .filter((target) => canManage
            || ['Departed', 'InProgress', 'Completed'].includes(target))
          .map((target) => (
            <button key={target}
              className={target === 'Cancelled'
                ? 'delete-action' : 'primary-button'}
              disabled={busy}
              onClick={() => run(async () => {
                await request(`${basePath}/transition`, {
                  method: 'POST',
                  body: JSON.stringify({
                    targetStatus: target,
                    reason: target === 'Cancelled' ? cancelReason : null,
                  }),
                })
              })}>
              {transitionLabels[target] ?? target}
            </button>
          ))}
        {canManage && trip.allowedTransitions.includes('Cancelled') && (
          <input placeholder="دلیل لغو سفر" value={cancelReason}
            onChange={(e) => setCancelReason(e.target.value)} />
        )}
      </div>

      {detail.stops.map((stop) => (
        <div key={stop.id} className="stop-card">
          <div className="stop-head">
            <strong>
              توقف {faNumber(stop.sequence)}: {stop.customerName}
            </strong>
            <span className="severity-badge severity-warning">
              {stop.statusLabel}
            </span>
          </div>
          <div className="stop-meta">
            سفارش {stop.orderNumber} ({stop.orderStatusLabel}) — جمع{' '}
            {faMoney(stop.orderGrandTotal)}
            {stop.customerCity ? ` | ${stop.customerCity}` : ''}
            {stop.customerAddress ? `، ${stop.customerAddress}` : ''}
            {stop.customerPhone ? ` | ${stop.customerPhone}` : ''}
          </div>
          {stop.receiverName && (
            <div className="stop-meta">گیرنده: {stop.receiverName}</div>
          )}
          {stop.failureReason && (
            <div className="trip-warning">
              دلیل تحویل ناموفق: {stop.failureReason}
            </div>
          )}
          <div className="stop-lines-summary">
            {stop.lines.map((line) => (
              <div key={line.orderLineId}>
                {line.productName}: سفارش {faNumber(line.baseQuantity)}{' '}
                {line.unit}، بارگیری {faNumber(line.loadedQuantity)}،
                تحویل {faNumber(line.deliveredQuantity)}
                {line.returnedQuantity > 0
                  ? `، مرجوعی ${faNumber(line.returnedQuantity)}` : ''}
              </div>
            ))}
          </div>
          {detail.invoices
            .filter((invoice) => invoice.salesOrderId === stop.salesOrderId)
            .map((invoice) => (
              <div key={invoice.id} className="stop-meta">
                فاکتور {invoice.invoiceNumber}: {faMoney(invoice.grandTotal)}
                {' '}— مانده {faMoney(invoice.amountRemaining)} (سررسید{' '}
                {formatJalali(invoice.dueDate)})
              </div>
            ))}
          <div className="row-actions">
            {canManage && ['Planned', 'Loading', 'Loaded'].includes(trip.status) && (
              <>
                <button className="secondary-button" disabled={busy}
                  onClick={() => move(stop, -1)}>↑ بالاتر</button>
                <button className="secondary-button" disabled={busy}
                  onClick={() => move(stop, 1)}>↓ پایین‌تر</button>
              </>
            )}
            {canManage && ['Planned', 'Loading'].includes(trip.status)
              && stop.status === 'Pending' && (
              <button className="delete-action" disabled={busy}
                onClick={() => run(async () => {
                  await request(`${basePath}/stops/${stop.id}`,
                    { method: 'DELETE' })
                })}>حذف توقف</button>
            )}
          </div>
          <StopActions trip={trip} stop={stop} basePath={basePath}
            canLoad={canLoad} canDeliver={canDeliver}
            canCollect={canCollect} busy={busy} run={run} />
        </div>
      ))}

      {detail.collections.length > 0 && (
        <div className="table-card">
          <div className="table-heading">
            <h3>وصول‌های سفر</h3>
            <span>در انتظار تحویل به خزانه: {faMoney(detail.pendingCollectionTotal)}</span>
          </div>
          {detail.collections.map((collection) => (
            <div key={collection.id} className="stop-meta">
              {collection.collectionNumber} — {collection.customerName}:{' '}
              {faMoney(collection.amount)} ({collection.methodLabel}) —{' '}
              {collection.statusLabel} — {formatJalali(collection.collectedAt)}
            </div>
          ))}
        </div>
      )}
      {detail.vehicleStock.length > 0 && (
        <div className="table-card">
          <div className="table-heading"><h3>موجودی روی خودرو</h3></div>
          {detail.vehicleStock.map((item) => (
            <div key={item.productId} className="stop-meta">
              {item.productName}: {faNumber(item.quantity)} {item.unit}
            </div>
          ))}
        </div>
      )}
      {detail.returns.length > 0 && (
        <div className="table-card">
          <div className="table-heading"><h3>مرجوعی‌های سفر</h3></div>
          {detail.returns.map((item) => (
            <div key={item.id} className="stop-meta">
              {item.returnNumber} — {item.statusLabel} — {item.reason}:{' '}
              {item.lines.map((line) =>
                `${line.productName} ${faNumber(line.quantity)}`).join('، ')}
              {canManage && item.status === 'OnVehicle' && (
                <button className="secondary-button" disabled={busy}
                  onClick={() => run(async () => {
                    await request(
                      `/api/v1/distribution/vehicle-returns/${item.id}/receive`,
                      { method: 'POST', body: '{}' })
                    await reload()
                  })}>دریافت در قرنطینه</button>
              )}
            </div>
          ))}
        </div>
      )}
    </div>
  )
}

// برنامه‌ریز سفر مدیر توزیع/انبار.
export default function TripsPage() {
  const [trips, setTrips] = useState<TripSummary[]>([])
  const [detail, setDetail] = useState<TripDetail | null>(null)
  const [assignable, setAssignable] = useState<AssignableOrder[]>([])
  const [vehicles, setVehicles] = useState<Option[]>([])
  const [drivers, setDrivers] = useState<Option[]>([])
  const [routes, setRoutes] = useState<Option[]>([])
  const [balances, setBalances] = useState<Balance[]>([])
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [busy, setBusy] = useState(false)
  const [form, setForm] = useState({
    tripDate: todayJalaliInput(), vehicleId: '', driverId: '',
    routeId: '', notes: '', allowOverCapacity: false,
  })
  const [selectedOrders, setSelectedOrders] = useState<number[]>([])
  const [assignSelection, setAssignSelection] = useState<number[]>([])

  const canManage = hasPermission('distribution.trips.manage')
  const canLoad = hasPermission('distribution.trips.load')
  const canSeeBalances = hasPermission('distribution.collections.view')

  const loadDetail = useCallback(async (tripId: number) => {
    const body = await request(`/api/v1/distribution/trips/${tripId}`)
    setDetail(body as TripDetail)
  }, [])

  const loadAll = useCallback(async () => {
    const [tripBody, orderBody, vehicleBody, driverBody, routeBody] =
      await Promise.all([
        request('/api/v1/distribution/trips'),
        request('/api/v1/distribution/assignable-orders'),
        hasPermission('fleet.vehicles.view')
          ? request('/api/v1/fleet/vehicles?status=Active')
          : Promise.resolve({ items: [] }),
        hasPermission('fleet.drivers.view')
          ? request('/api/v1/fleet/drivers?isActive=true')
          : Promise.resolve({ items: [] }),
        hasPermission('fleet.routes.view')
          ? request('/api/v1/fleet/routes')
          : Promise.resolve({ items: [] }),
      ])
    setTrips(tripBody.items ?? [])
    setAssignable(orderBody.items ?? [])
    setVehicles((vehicleBody.items ?? []).map((v: any) => ({
      id: v.id,
      label: `${v.plateNumber} (${v.typeLabel}${v.isRefrigerated ? '، یخچال‌دار' : ''}، ظرفیت ${faNumber(v.capacityWeightKg)} کیلو)`,
    })))
    setDrivers((driverBody.items ?? []).map((d: any) => ({
      id: d.id,
      label: `${d.fullName}${d.username ? '' : ' (بدون حساب کاربری)'}`,
    })))
    setRoutes((routeBody.items ?? [])
      .filter((r: any) => r.isActive)
      .map((r: any) => ({ id: r.id, label: `${r.code} — ${r.name}` })))
    if (canSeeBalances) {
      const balanceBody = await request('/api/v1/distribution/driver-balances')
      setBalances(balanceBody.items ?? [])
    }
  }, [canSeeBalances])

  useEffect(() => {
    loadAll().catch((err: Error) => setError(err.message))
  }, [loadAll])

  const run = async (action: () => Promise<unknown>) => {
    setBusy(true)
    setError('')
    setNotice('')
    try {
      const result = await action() as any
      const warnings: string[] = result?.warnings ?? []
      if (warnings.length > 0)
        setNotice(warnings.join(' '))
      await loadAll()
      if (detail) await loadDetail(detail.trip.id)
      return result
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  const selectedWeight = assignable
    .filter((order) => selectedOrders.includes(order.orderId))
    .reduce((sum, order) => sum + (order.weightKg ?? 0), 0)

  return (
    <section className="page-content">
      <div className="page-heading">
        <div>
          <div className="eyebrow">مدیریت توزیع</div>
          <h1>سفرهای توزیع</h1>
          <p>برنامه‌ریزی سفر، بارگیری روی خودرو، تحویل توقف‌ها و وصول راننده</p>
        </div>
      </div>
      {error && <div className="auth-error">{error}</div>}
      {notice && <div className="trip-warning">{notice}</div>}

      {canManage && (
        <div className="table-card">
          <div className="table-heading"><h3>سفر تازه</h3></div>
          <div className="admin-form-grid">
            <label>تاریخ سفر (جلالی)
              <input value={form.tripDate}
                onChange={(e) => setForm({ ...form, tripDate: e.target.value })} />
            </label>
            <label>خودرو *
              <select value={form.vehicleId}
                onChange={(e) => setForm({ ...form, vehicleId: e.target.value })}>
                <option value="">انتخاب کنید</option>
                {vehicles.map((v) => (
                  <option key={v.id} value={v.id}>{v.label}</option>
                ))}
              </select>
            </label>
            <label>راننده *
              <select value={form.driverId}
                onChange={(e) => setForm({ ...form, driverId: e.target.value })}>
                <option value="">انتخاب کنید</option>
                {drivers.map((d) => (
                  <option key={d.id} value={d.id}>{d.label}</option>
                ))}
              </select>
            </label>
            <label>مسیر (اختیاری)
              <select value={form.routeId}
                onChange={(e) => setForm({ ...form, routeId: e.target.value })}>
                <option value="">بدون مسیر</option>
                {routes.map((r) => (
                  <option key={r.id} value={r.id}>{r.label}</option>
                ))}
              </select>
            </label>
            <label>یادداشت
              <input value={form.notes}
                onChange={(e) => setForm({ ...form, notes: e.target.value })} />
            </label>
            <label className="admin-check">
              <input type="checkbox" checked={form.allowOverCapacity}
                onChange={(e) => setForm({
                  ...form, allowOverCapacity: e.target.checked,
                })} />
              تأیید عبور از ظرفیت/زنجیره‌ی سرد
            </label>
          </div>
          <div className="table-heading">
            <h3>سفارش‌های آماده‌ی انتساب</h3>
            <span>وزن انتخاب‌شده: {faNumber(selectedWeight)} کیلوگرم</span>
          </div>
          {assignable.length === 0
            ? <div className="empty-state">سفارش تأییدشده/رزروشده‌ی بدون سفر نیست.</div>
            : assignable.map((order) => (
              <label key={order.orderId} className="admin-check assignable-row">
                <input type="checkbox"
                  checked={selectedOrders.includes(order.orderId)}
                  onChange={(e) => setSelectedOrders(e.target.checked
                    ? [...selectedOrders, order.orderId]
                    : selectedOrders.filter((id) => id !== order.orderId))} />
                {order.orderNumber} — {order.customerName}
                {order.customerCity ? ` (${order.customerCity})` : ''} —{' '}
                {order.statusLabel} — {faMoney(order.grandTotal)} — وزن{' '}
                {faNumber(order.weightKg)} کیلو
                {order.requiresRefrigeration ? ' — نیازمند یخچال' : ''}
              </label>
            ))}
          <div className="admin-actions">
            <button className="primary-button" disabled={busy}
              onClick={() => run(async () => {
                const result = await request('/api/v1/distribution/trips', {
                  method: 'POST',
                  body: JSON.stringify({
                    tripDate: parseJalaliInput(form.tripDate),
                    vehicleId: Number(form.vehicleId),
                    driverId: Number(form.driverId),
                    routeId: form.routeId ? Number(form.routeId) : null,
                    notes: form.notes || null,
                    orderIds: selectedOrders,
                    allowOverCapacity: form.allowOverCapacity,
                    idempotencyKey: newKey('trip'),
                  }),
                })
                setSelectedOrders([])
                if (result?.detail?.trip?.id)
                  await loadDetail(result.detail.trip.id)
                return result
              })}>ساخت سفر</button>
          </div>
        </div>
      )}

      <div className="table-card">
        <div className="table-heading"><h3>سفرها</h3></div>
        {trips.length === 0
          ? <div className="empty-state">هنوز سفری ساخته نشده است.</div>
          : trips.map((trip) => (
            <button key={trip.id} className="trip-row"
              onClick={() => loadDetail(trip.id)
                .catch((err: Error) => setError(err.message))}>
              <strong>{trip.tripNumber}</strong>
              <span>{formatJalali(trip.tripDate)}</span>
              <span>{trip.vehiclePlate} — {trip.driverName}</span>
              <span>{trip.statusLabel}</span>
              <span>
                توقف {faNumber(trip.stopCount)}، تحویل{' '}
                {faNumber(trip.deliveredStopCount)}، ناموفق{' '}
                {faNumber(trip.failedStopCount)}
              </span>
            </button>
          ))}
      </div>

      {detail && (
        <div className="table-card">
          <TripDetailView detail={detail}
            basePath={`/api/v1/distribution/trips/${detail.trip.id}`}
            canLoad={canLoad} canDeliver={canManage}
            canCollect={canManage} canManage={canManage}
            busy={busy} run={run}
            reload={() => loadDetail(detail.trip.id)} />
          {canManage && ['Planned', 'Loading'].includes(detail.trip.status) && (
            <div>
              <div className="table-heading">
                <h3>انتساب سفارش تازه به این سفر</h3>
              </div>
              {assignable.map((order) => (
                <label key={order.orderId} className="admin-check assignable-row">
                  <input type="checkbox"
                    checked={assignSelection.includes(order.orderId)}
                    onChange={(e) => setAssignSelection(e.target.checked
                      ? [...assignSelection, order.orderId]
                      : assignSelection.filter((id) => id !== order.orderId))} />
                  {order.orderNumber} — {order.customerName} —{' '}
                  {order.statusLabel} — وزن {faNumber(order.weightKg)} کیلو
                </label>
              ))}
              <button className="secondary-button" disabled={busy}
                onClick={() => run(async () => {
                  const result = await request(
                    `/api/v1/distribution/trips/${detail.trip.id}/orders`, {
                      method: 'POST',
                      body: JSON.stringify({ orderIds: assignSelection }),
                    })
                  setAssignSelection([])
                  return result
                })}>انتساب به سفر</button>
            </div>
          )}
        </div>
      )}

      {canSeeBalances && balances.length > 0 && (
        <div className="table-card">
          <div className="table-heading">
            <h3>مانده‌ی وصول راننده‌ها (در انتظار تحویل به خزانه)</h3>
          </div>
          {balances.map((balance) => (
            <div key={balance.driverId} className="stop-meta">
              {balance.driverName}: نقد {faMoney(balance.cashPending)}،
              کارت {faMoney(balance.cardPending)}، چک{' '}
              {faMoney(balance.chequePending)} — جمع{' '}
              {faMoney(balance.totalPending)} ({faNumber(balance.pendingCount)} سند)
            </div>
          ))}
        </div>
      )}
    </section>
  )
}

// نمای موبایل راننده: فقط سفرهای خودش و مانده‌ی وصول خودش.
export function DriverTripsPage() {
  const [trips, setTrips] = useState<TripSummary[]>([])
  const [detail, setDetail] = useState<TripDetail | null>(null)
  const [balance, setBalance] = useState<Balance | null>(null)
  const [driverName, setDriverName] = useState('')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [busy, setBusy] = useState(false)

  const loadDetail = useCallback(async (tripId: number) => {
    const body = await request(`/api/v1/distribution/my-trips/${tripId}`)
    setDetail(body as TripDetail)
  }, [])

  const loadAll = useCallback(async () => {
    const body = await request('/api/v1/distribution/my-trips')
    setTrips(body.items ?? [])
    setBalance(body.balance ?? null)
    setDriverName(body.driver?.fullName ?? '')
  }, [])

  useEffect(() => {
    loadAll().catch((err: Error) => setError(err.message))
  }, [loadAll])

  const run = async (action: () => Promise<unknown>) => {
    setBusy(true)
    setError('')
    setNotice('')
    try {
      const result = await action() as any
      const warnings: string[] = result?.warnings ?? []
      if (warnings.length > 0)
        setNotice(warnings.join(' '))
      await loadAll()
      if (detail) await loadDetail(detail.trip.id)
      return result
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="page-content driver-page">
      <div className="page-heading">
        <div>
          <div className="eyebrow">توزیع</div>
          <h1>سفرهای من{driverName ? ` — ${driverName}` : ''}</h1>
          <p>تحویل، مرجوعی و وصول توقف‌های سفر خودتان را همین‌جا ثبت کنید.</p>
        </div>
      </div>
      {error && <div className="auth-error">{error}</div>}
      {notice && <div className="trip-warning">{notice}</div>}
      {balance && balance.totalPending > 0 && (
        <div className="table-card">
          <div className="table-heading"><h3>مانده‌ی وصول من</h3></div>
          <div className="stop-meta">
            نقد {faMoney(balance.cashPending)}، کارت{' '}
            {faMoney(balance.cardPending)}، چک {faMoney(balance.chequePending)}
            {' '}— جمع در انتظار تحویل به خزانه:{' '}
            <strong>{faMoney(balance.totalPending)}</strong>
          </div>
        </div>
      )}
      <div className="table-card">
        <div className="table-heading"><h3>سفرهای من</h3></div>
        {trips.length === 0
          ? <div className="empty-state">سفری برای شما ثبت نشده است.</div>
          : trips.map((trip) => (
            <button key={trip.id} className="trip-row"
              onClick={() => loadDetail(trip.id)
                .catch((err: Error) => setError(err.message))}>
              <strong>{trip.tripNumber}</strong>
              <span>{formatJalali(trip.tripDate)}</span>
              <span>{trip.vehiclePlate}</span>
              <span>{trip.statusLabel}</span>
              <span>توقف {faNumber(trip.stopCount)}</span>
            </button>
          ))}
      </div>
      {detail && (
        <div className="table-card">
          <TripDetailView detail={detail}
            basePath={`/api/v1/distribution/my-trips/${detail.trip.id}`}
            canLoad={false}
            canDeliver={hasPermission('distribution.my-trips.deliver')}
            canCollect={hasPermission('distribution.my-trips.collect')}
            canManage={false}
            busy={busy} run={run}
            reload={() => loadDetail(detail.trip.id)} />
        </div>
      )}
    </section>
  )
}
