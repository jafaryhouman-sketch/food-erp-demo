import { useCallback, useEffect, useRef, useState } from 'react'
import { apiFetch, hasPermission } from './api'
import {
  formatJalali, jalaliInputOf, parseJalaliInput, todayJalaliInput,
} from './jalali'
import { loadTreasuryAccounts, type TreasuryAccount } from './FinancePage'

// سفر توزیع و وصول راننده (فاز B) و بستن سفر و تسویه (فاز C؛ سند
// طراحی docs/design/distribution-fleet-fa.md بخش‌های ۴ تا ۷):
// برنامه‌ریز سفر برای مدیر توزیع/انبار و نمای موبایل «سفرهای من»
// برای راننده. سرور مرجع نهایی دسترسی و مالکیت است؛ مخفی‌کردن
// دکمه‌ها فقط تجربه‌ی کاربری است. تاریخ‌ها جلالی نمایش داده و
// ذخیره‌سازی UTC است.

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

// بستن سفر و تسویه (فاز C): چک‌لیست، تعیین‌تکلیف موجودی خودرو،
// تحویل وجه به خزانه و گزارش عملکرد و هشدارهای توزیع.
type ClosingVehicleStock = {
  productId: number; productName: string; unit: string
  stockBatchId: number | null; batchCode?: string | null
  expiryDate?: string | null; quantity: number
}
type Closing = {
  trip: {
    id: number; tripNumber: string; status: string; statusLabel: string
    tripDate: string; vehiclePlate?: string | null
    driverName?: string | null; closedAt?: string | null
    distanceKm?: number | null; fuelAmount?: number | null
  }
  checklist: {
    stopsTotal: number; deliveredStops: number; partialStops: number
    failedStops: number; vehicleStock: ClosingVehicleStock[]
    pendingCollections: {
      id: number; collectionNumber: string; customerName?: string | null
      amount: number; method: string; methodLabel: string
      collectedAt: string
    }[]
    pendingCash: number; pendingCard: number; pendingCheque: number
    pendingTotal: number; blockers: string[]; canClose: boolean
  }
  dispositions: {
    id: number; documentNumber: string; type: string; typeLabel: string
    reason?: string | null; createdAt: string
    lines: {
      productName?: string | null; batchCode?: string | null
      quantity: number; destinationLabel?: string | null
    }[]
  }[]
  handovers: {
    id: number; handoverNumber: string; expectedCashCard: number
    actualAmount: number; varianceAmount: number; chequeAmount: number
    treasuryAccountName?: string | null; createdAt: string
  }[]
  summary: {
    orders: number; deliveredStops: number; partialStops: number
    failedStops: number; returnsCount: number; collectedCash: number
    collectedCard: number; collectedCheque: number
    collectedTotal: number; shortageQuantity: number
    distanceKm?: number | null; fuelAmount?: number | null
  }
}
type Performance = {
  from: string; to: string
  drivers: {
    driverId: number; driverName: string; trips: number
    closedTrips: number; stops: number; deliveredStops: number
    failedStops: number; successRatePercent: number
    collectedTotal: number; shortageQuantity: number
    distanceKm: number; fuelAmount: number
  }[]
  vehicles: {
    vehicleId: number; plateNumber: string; trips: number
    closedTrips: number; deliveredStops: number; failedStops: number
    successRatePercent: number; distanceKm: number; fuelAmount: number
  }[]
  totals: {
    trips: number; closedTrips: number; deliveredStops: number
    failedStops: number; successRatePercent: number
    collectedTotal: number; shortageQuantity: number
    distanceKm: number; fuelAmount: number
  }
}
type DistributionAlert = {
  type: string; typeLabel: string; severity: string
  severityLabel: string; title: string; message: string
  tripId?: number | null; tripNumber?: string | null
  driverName?: string | null; vehiclePlate?: string | null
  amount?: number | null; ageHours?: number | null
}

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

// پنل «بستن سفر و تسویه» (فاز C) در نمای مدیر: چک‌لیست بستن،
// برگشت موجودی خودرو به انبار اصلی/قرنطینه، ثبت کسری، تحویل وجه
// راننده به خزانه و بستن نهایی سفر. کلید ضدتکرار هر فرم در همان
// تلاش ثابت می‌ماند و فقط پس از موفقیت تازه می‌شود تا تلاش دوباره
// پس از خطای شبکه سند تکراری نسازد. سرور مرجع نهایی مانع‌ها،
// دسترسی و مبلغ‌هاست؛ خطای فارسی سرور همان‌جا نشان داده می‌شود.
function ClosingPanel({
  tripId, status, busy, run,
}: {
  tripId: number; status: string; busy: boolean
  run: (action: () => Promise<unknown>) => Promise<void>
}) {
  const canView = hasPermission('distribution.trips.view')
  const canCloseTrip = hasPermission('distribution.trips.close')
  const canShortage = hasPermission('distribution.shortages.approve')
  const canHandover = hasPermission('distribution.handovers.create')
  const canViewAccounts = hasPermission('finance.accounts.view')
  const [closing, setClosing] = useState<Closing | null>(null)
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [accounts, setAccounts] = useState<TreasuryAccount[]>([])
  const [accountsLoaded, setAccountsLoaded] = useState(false)
  const [returnQty, setReturnQty] = useState<Record<string, string>>({})
  const [returnDest, setReturnDest] = useState<Record<string, string>>({})
  const [returnReason, setReturnReason] = useState('')
  const [shortageQty, setShortageQty] = useState<Record<string, string>>({})
  const [shortageReason, setShortageReason] = useState('')
  // null یعنی «پیش‌فرض سرور/چک‌لیست» (مبلغ مورد انتظار، مسافت و
  // سوخت ثبت‌شده) تا پس از هر تازه‌سازی مقدار درست نشان داده شود.
  const [handoverActual, setHandoverActual] = useState<string | null>(null)
  const [varianceReason, setVarianceReason] = useState('')
  const [handoverAccountId, setHandoverAccountId] = useState('')
  const [handoverNotes, setHandoverNotes] = useState('')
  const [distanceKm, setDistanceKm] = useState<string | null>(null)
  const [fuelAmount, setFuelAmount] = useState<string | null>(null)
  const [fuelAccountId, setFuelAccountId] = useState('')
  const [closeNotes, setCloseNotes] = useState('')
  const returnKey = useRef(newKey('vehicle-stock-return'))
  const shortageKey = useRef(newKey('trip-shortage'))
  const handoverKey = useRef(newKey('trip-handover'))
  const closeKey = useRef(newKey('trip-close'))

  const loadClosing = useCallback(async () => {
    setLoading(true)
    try {
      const body = await request(
        `/api/v1/distribution/trips/${tripId}/closing`)
      setClosing(body as Closing)
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setLoading(false)
    }
  }, [tripId])

  useEffect(() => {
    if (canView) void loadClosing()
  }, [canView, loadClosing, status])

  useEffect(() => {
    if (!canViewAccounts) return
    loadTreasuryAccounts().then(setAccounts).catch(() => setAccounts([]))
      .finally(() => setAccountsLoaded(true))
  }, [canViewAccounts])

  if (!canView) return null

  // اجرای یک اقدام تسویه از مسیر run والد (تازه‌سازی فهرست و جزئیات
  // سفر و نمایش هشدارهای سرور) با نمایش خطای فارسی در خود پنل.
  // eslint-disable-next-line @typescript-eslint/no-explicit-any
  const submit = async (
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    action: () => Promise<any>,
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    onSuccess: (result: any) => void,
  ) => {
    setError('')
    setNotice('')
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    let result: any
    let succeeded = false
    await run(async () => {
      try {
        result = await action()
        succeeded = true
        return result
      } catch (err) {
        setError((err as Error).message)
        return undefined
      }
    })
    if (succeeded) {
      onSuccess(result)
      await loadClosing()
    }
  }

  const lineKey = (line: ClosingVehicleStock) =>
    `${line.productId}-${line.stockBatchId ?? 'none'}`

  const checklist = closing?.checklist
  const summary = closing?.summary
  const stock = checklist?.vehicleStock ?? []
  const isClosed = status === 'Closed' || closing?.trip.status === 'Closed'
  const expectedCashCard =
    (checklist?.pendingCash ?? 0) + (checklist?.pendingCard ?? 0)
  const actualValue = handoverActual ?? String(expectedCashCard)
  const actualAmount = Number(actualValue)
  const distanceValue = distanceKm
    ?? (closing?.trip.distanceKm != null
      ? String(closing.trip.distanceKm) : '')
  const fuelValue = fuelAmount
    ?? (closing?.trip.fuelAmount != null
      ? String(closing.trip.fuelAmount) : '')

  const accountSelect = (
    label: string, value: string, onChange: (value: string) => void,
  ) => accounts.length > 0 ? (
    <label>{label}
      <select value={value} onChange={(e) => onChange(e.target.value)}>
        <option value="">حساب پیش‌فرض خزانه</option>
        {accounts.filter((account) => account.isActive).map((account) => (
          <option key={account.id} value={account.id}>
            {account.name} ({account.typeLabel}، مانده{' '}
            {faMoney(account.balance)})
          </option>
        ))}
      </select>
    </label>
  ) : (
    <div className="trip-warning">
      {canViewAccounts && !accountsLoaded
        ? 'در حال دریافت حساب‌های خزانه…'
        : canViewAccounts
        ? 'حساب خزانه‌ی فعالی برای انتخاب در دسترس نیست؛ حساب را خالی بگذارید تا حساب پیش‌فرض خزانه استفاده شود.'
        : 'به فهرست حساب‌های خزانه دسترسی ندارید؛ تحویل وجه را با هماهنگی واحد مالی انجام دهید یا حساب را خالی بگذارید تا حساب پیش‌فرض خزانه استفاده شود.'}
    </div>
  )

  const submitReturn = async () => {
    const lines = stock.map((line) => ({
      line,
      quantity: returnQty[lineKey(line)] === undefined
        ? line.quantity
        : Number(returnQty[lineKey(line)]),
      destination: returnDest[lineKey(line)] ?? 'Main',
    }))
    const invalid = lines.find((item) =>
      !Number.isFinite(item.quantity) || item.quantity < 0
      || item.quantity > item.line.quantity)
    if (invalid) {
      setError(`مقدار برگشت «${invalid.line.productName}» معتبر نیست و `
        + 'نمی‌تواند از موجودی روی خودرو بیشتر باشد.')
      return
    }
    const selected = lines.filter((item) => item.quantity > 0)
    if (selected.length === 0) {
      setError('دست‌کم برای یک ردیف مقدار برگشت وارد کنید.')
      return
    }
    await submit(() => request(
      `/api/v1/distribution/trips/${tripId}/vehicle-stock-return`, {
        method: 'POST',
        body: JSON.stringify({
          lines: selected.map((item) => ({
            productId: item.line.productId,
            stockBatchId: item.line.stockBatchId,
            quantity: item.quantity,
            destination: item.destination,
          })),
          reason: returnReason.trim(),
          idempotencyKey: returnKey.current,
        }),
      }), (result) => {
      setReturnQty({})
      setReturnDest({})
      setReturnReason('')
      returnKey.current = newKey('vehicle-stock-return')
      setNotice('برگشت موجودی خودرو ثبت شد'
        + (result?.disposition?.documentNumber
          ? ` (سند ${result.disposition.documentNumber})` : '') + '.')
    })
  }

  const submitShortage = async () => {
    if (!shortageReason.trim()) {
      setError('دلیل کسری الزامی است.')
      return
    }
    const lines = stock.map((line) => ({
      line,
      quantity: shortageQty[lineKey(line)]
        ? Number(shortageQty[lineKey(line)]) : 0,
    }))
    const invalid = lines.find((item) =>
      !Number.isFinite(item.quantity) || item.quantity < 0
      || item.quantity > item.line.quantity)
    if (invalid) {
      setError(`مقدار کسری «${invalid.line.productName}» معتبر نیست و `
        + 'نمی‌تواند از موجودی روی خودرو بیشتر باشد.')
      return
    }
    const selected = lines.filter((item) => item.quantity > 0)
    if (selected.length === 0) {
      setError('دست‌کم برای یک ردیف مقدار کسری وارد کنید.')
      return
    }
    if (!window.confirm(
      'کسری ثبت و موجودی خودرو به همان مقدار کم شود؟ این اقدام سند '
      + 'تعیین‌تکلیف می‌سازد و برگشت‌پذیر نیست.')) return
    await submit(() => request(
      `/api/v1/distribution/trips/${tripId}/shortage`, {
        method: 'POST',
        body: JSON.stringify({
          lines: selected.map((item) => ({
            productId: item.line.productId,
            stockBatchId: item.line.stockBatchId,
            quantity: item.quantity,
          })),
          reason: shortageReason.trim(),
          idempotencyKey: shortageKey.current,
        }),
      }), (result) => {
      setShortageQty({})
      setShortageReason('')
      shortageKey.current = newKey('trip-shortage')
      setNotice('کسری سفر ثبت شد'
        + (result?.disposition?.documentNumber
          ? ` (سند ${result.disposition.documentNumber})` : '') + '.')
    })
  }

  const submitHandover = async () => {
    if (actualValue.trim() === '' || !Number.isFinite(actualAmount)
      || actualAmount < 0) {
      setError('مبلغ تحویلی معتبر وارد کنید.')
      return
    }
    if (actualAmount > expectedCashCard) {
      setError('مبلغ تحویلی نمی‌تواند از مبلغ مورد انتظار (نقد و کارت '
        + 'در انتظار تحویل) بیشتر باشد.')
      return
    }
    if (actualAmount < expectedCashCard && !varianceReason.trim()) {
      setError('مبلغ تحویلی از مبلغ مورد انتظار کمتر است؛ دلیل کسری '
        + 'تحویل وجه الزامی است.')
      return
    }
    await submit(() => request(
      `/api/v1/distribution/trips/${tripId}/handover`, {
        method: 'POST',
        body: JSON.stringify({
          treasuryAccountId: handoverAccountId
            ? Number(handoverAccountId) : null,
          actualAmount,
          varianceReason: varianceReason.trim() || null,
          notes: handoverNotes.trim() || null,
          idempotencyKey: handoverKey.current,
        }),
      }), (result) => {
      setHandoverActual(null)
      setVarianceReason('')
      setHandoverNotes('')
      handoverKey.current = newKey('trip-handover')
      const handover = result?.handover
      setNotice('تحویل وجه به خزانه ثبت شد'
        + (handover?.handoverNumber
          ? ` (سند ${handover.handoverNumber})` : '')
        + (handover && handover.varianceAmount < 0
          ? `؛ کسری ${faMoney(-handover.varianceAmount)} ثبت شد.` : '.'))
    })
  }

  const submitClose = async () => {
    if (distanceValue.trim() === '' || fuelValue.trim() === '') {
      setError('مسافت سفر و مبلغ سوخت را وارد کنید؛ اگر سوختی مصرف '
        + 'نشده است، صفر وارد کنید.')
      return
    }
    const distance = Number(distanceValue)
    const fuel = Number(fuelValue)
    if (!Number.isFinite(distance) || distance < 0
      || !Number.isFinite(fuel) || fuel < 0) {
      setError('مسافت و مبلغ سوخت باید عدد معتبر و نامنفی باشند.')
      return
    }
    if (!window.confirm(
      'سفر بسته شود؟ پس از بستن، اقدامی روی این سفر ثبت نمی‌شود.')) return
    await submit(() => request(
      `/api/v1/distribution/trips/${tripId}/close`, {
        method: 'POST',
        body: JSON.stringify({
          distanceKm: distance,
          fuelAmount: fuel,
          fuelTreasuryAccountId: fuelAccountId
            ? Number(fuelAccountId) : null,
          notes: closeNotes.trim() || null,
          idempotencyKey: closeKey.current,
        }),
      }), () => {
      setCloseNotes('')
      closeKey.current = newKey('trip-close')
      setNotice('سفر بسته و تسویه‌ی آن نهایی شد.')
    })
  }

  return (
    <div className="table-card">
      <div className="table-heading">
        <h3>بستن سفر و تسویه</h3>
        <span>
          {closing
            ? `${closing.trip.tripNumber} — ${closing.trip.statusLabel}`
            : 'چک‌لیست بستن سفر'}
        </span>
      </div>
      <div className="closing-body">
        {error && <div className="auth-error">{error}</div>}
        {notice && <div className="admin-notice">{notice}</div>}
        {loading && !closing && (
          <div className="empty-state">در حال دریافت چک‌لیست بستن سفر…</div>
        )}
        {closing && checklist && summary && (
          <>
            {(closing.trip.closedAt || closing.trip.distanceKm != null
              || closing.trip.fuelAmount != null) && (
              <div className="stop-meta">
                {closing.trip.closedAt
                  ? `بسته‌شده در ${formatJalali(closing.trip.closedAt)}` : ''}
                {closing.trip.distanceKm != null
                  ? ` | مسافت ${faNumber(closing.trip.distanceKm)} کیلومتر`
                  : ''}
                {closing.trip.fuelAmount != null
                  ? ` | سوخت ${faMoney(closing.trip.fuelAmount)}` : ''}
              </div>
            )}
            {!isClosed && (checklist.canClose
              ? <div className="admin-notice">
                  همه‌ی مانع‌ها برطرف شده و سفر آماده‌ی بستن است.
                </div>
              : <div className="auth-error">
                  سفر هنوز قابل بستن نیست:
                  <ul className="closing-blockers">
                    {checklist.blockers.length === 0 && (
                      <li>مانع مشخصی از سرور اعلام نشده است.</li>
                    )}
                    {checklist.blockers.map((blocker) => (
                      <li key={blocker}>{blocker}</li>
                    ))}
                  </ul>
                </div>)}
            <div className="report-summary">
              <span>توقف‌ها: {faNumber(checklist.stopsTotal)}</span>
              <span>تحویل‌شده: {faNumber(checklist.deliveredStops)}</span>
              <span>تحویل جزئی: {faNumber(checklist.partialStops)}</span>
              <span>ناموفق: {faNumber(checklist.failedStops)}</span>
            </div>

            <h4>موجودی روی خودرو (به تفکیک بچ)</h4>
            {stock.length === 0
              ? <div className="stop-meta">موجودی روی خودرو نیست.</div>
              : (
                <div className="table-wrap">
                  <table>
                    <thead>
                      <tr>
                        <th>کالا</th><th>بچ</th><th>انقضا</th><th>مقدار</th>
                      </tr>
                    </thead>
                    <tbody>
                      {stock.map((line) => (
                        <tr key={lineKey(line)}>
                          <td className="product-name">{line.productName}</td>
                          <td>{line.batchCode || 'بدون بچ'}</td>
                          <td>{formatJalali(line.expiryDate)}</td>
                          <td>{faNumber(line.quantity)} {line.unit}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}

            <h4>وصول‌های در انتظار تحویل به خزانه</h4>
            <div className="report-summary">
              <span>نقد: {faMoney(checklist.pendingCash)}</span>
              <span>کارت: {faMoney(checklist.pendingCard)}</span>
              <span>چک: {faMoney(checklist.pendingCheque)}</span>
              <span>
                <strong>جمع: {faMoney(checklist.pendingTotal)}</strong>
              </span>
            </div>
            {checklist.pendingCollections.map((collection) => (
              <div key={collection.id} className="stop-meta">
                {collection.collectionNumber} — {collection.customerName}:{' '}
                {faMoney(collection.amount)} ({collection.methodLabel}) —{' '}
                {formatJalali(collection.collectedAt)}
              </div>
            ))}

            <h4>خلاصه‌ی سفر</h4>
            <div className="report-summary">
              <span>سفارش‌ها: {faNumber(summary.orders)}</span>
              <span>تحویل‌شده: {faNumber(summary.deliveredStops)}</span>
              <span>تحویل جزئی: {faNumber(summary.partialStops)}</span>
              <span>ناموفق: {faNumber(summary.failedStops)}</span>
              <span>مرجوعی‌ها: {faNumber(summary.returnsCount)}</span>
              <span>وصول نقد: {faMoney(summary.collectedCash)}</span>
              <span>وصول کارت: {faMoney(summary.collectedCard)}</span>
              <span>وصول چک: {faMoney(summary.collectedCheque)}</span>
              <span>
                <strong>جمع وصول: {faMoney(summary.collectedTotal)}</strong>
              </span>
              <span>کسری: {faNumber(summary.shortageQuantity)}</span>
              <span>مسافت: {faNumber(summary.distanceKm)} کیلومتر</span>
              <span>
                سوخت: {summary.fuelAmount != null
                  ? faMoney(summary.fuelAmount) : 'نامشخص'}
              </span>
            </div>

            {!isClosed && stock.length > 0 && canCloseTrip && (
              <div className="stop-panel">
                <strong>برگشت موجودی خودرو به انبار</strong>
                <p>مقدار برگشت هر ردیف (پیش‌فرض همه‌ی موجودی) و مقصد آن
                  را مشخص کنید؛ فقط ردیف‌های با مقدار بیشتر از صفر ثبت
                  می‌شوند.</p>
                {stock.map((line) => (
                  <div key={lineKey(line)} className="stop-line-row">
                    <span>
                      {line.productName}
                      {line.batchCode ? ` (بچ ${line.batchCode})` : ''} —{' '}
                      موجودی {faNumber(line.quantity)} {line.unit}
                    </span>
                    <span className="closing-line-controls">
                      <input type="number" min="0" step="any"
                        aria-label={`مقدار برگشت ${line.productName}`}
                        value={returnQty[lineKey(line)]
                          ?? String(line.quantity)}
                        onChange={(e) => setReturnQty({
                          ...returnQty, [lineKey(line)]: e.target.value,
                        })} />
                      <select
                        aria-label={`مقصد برگشت ${line.productName}`}
                        value={returnDest[lineKey(line)] ?? 'Main'}
                        onChange={(e) => setReturnDest({
                          ...returnDest, [lineKey(line)]: e.target.value,
                        })}>
                        <option value="Main">انبار اصلی</option>
                        <option value="Quarantine">قرنطینه</option>
                      </select>
                    </span>
                  </div>
                ))}
                <label>دلیل برگشت
                  <input value={returnReason}
                    onChange={(e) => setReturnReason(e.target.value)}
                    placeholder="مثلاً کالای تحویل‌نشده‌ی توقف ناموفق" />
                </label>
                <button className="primary-button" disabled={busy || loading}
                  onClick={() => void submitReturn()}>
                  ثبت برگشت موجودی خودرو
                </button>
              </div>
            )}

            {!isClosed && stock.length > 0 && canShortage && (
              <div className="stop-panel">
                <strong>ثبت کسری موجودی خودرو</strong>
                <p>مقدار کسری هر ردیف را وارد کنید؛ کسری با سند
                  تعیین‌تکلیف از موجودی خودرو کم می‌شود و دلیل آن
                  الزامی است.</p>
                {stock.map((line) => (
                  <label key={lineKey(line)} className="stop-line-row">
                    <span>
                      {line.productName}
                      {line.batchCode ? ` (بچ ${line.batchCode})` : ''} —{' '}
                      موجودی {faNumber(line.quantity)} {line.unit}
                    </span>
                    <input type="number" min="0" step="any" placeholder="۰"
                      aria-label={`مقدار کسری ${line.productName}`}
                      value={shortageQty[lineKey(line)] ?? ''}
                      onChange={(e) => setShortageQty({
                        ...shortageQty, [lineKey(line)]: e.target.value,
                      })} />
                  </label>
                ))}
                <label>دلیل کسری *
                  <input value={shortageReason}
                    onChange={(e) => setShortageReason(e.target.value)}
                    placeholder="مثلاً آسیب‌دیدگی هنگام تخلیه" />
                </label>
                <button className="secondary-button" disabled={busy || loading}
                  onClick={() => void submitShortage()}>
                  ثبت کسری
                </button>
              </div>
            )}

            {!isClosed && checklist.pendingTotal > 0 && canHandover && (
              <div className="stop-panel">
                <strong>تحویل وجه راننده به خزانه</strong>
                <div className="report-summary">
                  <span>
                    نقد و کارت مورد انتظار: {faMoney(expectedCashCard)}
                  </span>
                  <span>چک: {faMoney(checklist.pendingCheque)}</span>
                </div>
                <label>مبلغ تحویلی نقد و کارت (تومان) *
                  <input type="number" min="0" value={actualValue}
                    onChange={(e) => setHandoverActual(e.target.value)} />
                </label>
                {Number.isFinite(actualAmount)
                  && actualAmount < expectedCashCard && (
                  <div className="trip-warning">
                    کسری تحویل: {faMoney(expectedCashCard - actualAmount)}
                    {' '}— دلیل کسری الزامی است و در سند تحویل ثبت می‌شود.
                  </div>
                )}
                {Number.isFinite(actualAmount)
                  && actualAmount > expectedCashCard && (
                  <div className="auth-error">
                    مبلغ تحویلی نمی‌تواند از مبلغ مورد انتظار (نقد و
                    کارت در انتظار تحویل) بیشتر باشد.
                  </div>
                )}
                <label>
                  دلیل کسری{actualAmount < expectedCashCard ? ' *' : ''}
                  <input value={varianceReason}
                    onChange={(e) => setVarianceReason(e.target.value)} />
                </label>
                {accountSelect('حساب خزانه‌ی تحویل', handoverAccountId,
                  setHandoverAccountId)}
                <label>یادداشت
                  <input value={handoverNotes}
                    onChange={(e) => setHandoverNotes(e.target.value)} />
                </label>
                <button className="primary-button" disabled={busy || loading}
                  onClick={() => void submitHandover()}>
                  ثبت تحویل وجه
                </button>
              </div>
            )}

            {!isClosed && canCloseTrip && (
              <div className="stop-panel">
                <strong>بستن نهایی سفر</strong>
                {!checklist.canClose && (
                  <p>تا برطرف‌شدن مانع‌های چک‌لیست، بستن سفر ممکن نیست.</p>
                )}
                <div className="admin-form-grid">
                  <label>مسافت سفر (کیلومتر) *
                    <input type="number" min="0" step="any"
                      value={distanceValue}
                      onChange={(e) => setDistanceKm(e.target.value)} />
                  </label>
                  <label>مبلغ سوخت (تومان) *
                    <input type="number" min="0" value={fuelValue}
                      onChange={(e) => setFuelAmount(e.target.value)} />
                  </label>
                </div>
                {accountSelect('حساب خزانه‌ی سوخت', fuelAccountId,
                  setFuelAccountId)}
                <label>یادداشت بستن سفر
                  <input value={closeNotes}
                    onChange={(e) => setCloseNotes(e.target.value)} />
                </label>
                <button className="primary-button"
                  disabled={busy || loading || !checklist.canClose}
                  onClick={() => void submitClose()}>
                  بستن سفر
                </button>
              </div>
            )}

            {closing.dispositions.length > 0 && (
              <>
                <h4>اسناد تعیین‌تکلیف موجودی خودرو</h4>
                {closing.dispositions.map((disposition) => (
                  <div key={disposition.id} className="stop-meta">
                    {disposition.documentNumber} — {disposition.typeLabel}
                    {disposition.reason ? ` — ${disposition.reason}` : ''}
                    {' '}— {formatJalali(disposition.createdAt)}:{' '}
                    {disposition.lines.map((line) =>
                      `${line.productName ?? ''}`
                      + `${line.batchCode ? ` (بچ ${line.batchCode})` : ''}`
                      + ` ${faNumber(line.quantity)}`
                      + `${line.destinationLabel
                        ? ` به ${line.destinationLabel}` : ''}`)
                      .join('، ')}
                  </div>
                ))}
              </>
            )}
            {closing.handovers.length > 0 && (
              <>
                <h4>تحویل‌های وجه به خزانه</h4>
                {closing.handovers.map((handover) => (
                  <div key={handover.id} className="stop-meta">
                    {handover.handoverNumber} — مورد انتظار{' '}
                    {faMoney(handover.expectedCashCard)}، تحویلی{' '}
                    {faMoney(handover.actualAmount)}
                    {handover.varianceAmount !== 0
                      ? `، مغایرت ${faMoney(handover.varianceAmount)}` : ''}
                    {' '}، چک {faMoney(handover.chequeAmount)}
                    {handover.treasuryAccountName
                      ? ` — حساب ${handover.treasuryAccountName}` : ''}
                    {' '}— {formatJalali(handover.createdAt)}
                  </div>
                ))}
              </>
            )}
          </>
        )}
      </div>
    </div>
  )
}

function TripDetailView({
  detail, basePath, canLoad, canDeliver, canCollect, canManage,
  busy, run, reload, showClosing = false,
}: {
  detail: TripDetail; basePath: string
  canLoad: boolean; canDeliver: boolean; canCollect: boolean
  canManage: boolean; busy: boolean
  run: (action: () => Promise<unknown>) => Promise<void>
  reload: () => Promise<void>
  // پنل بستن سفر و تسویه فقط در نمای مدیر است، نه نمای راننده.
  showClosing?: boolean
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
      {showClosing && ['Completed', 'Closed'].includes(trip.status) && (
        <ClosingPanel key={trip.id} tripId={trip.id} status={trip.status}
          busy={busy} run={run} />
      )}
    </div>
  )
}

// هشدارهای توزیع (فاز C): سفر بسته‌نشده، وصول تحویل‌نشده و مانند آن؛
// شدت و متن را سرور می‌فرستد.
function DistributionAlerts() {
  const [alerts, setAlerts] = useState<DistributionAlert[]>([])
  const [error, setError] = useState('')
  const [loading, setLoading] = useState(false)

  const load = useCallback(async () => {
    setLoading(true)
    setError('')
    try {
      const body = await request('/api/v1/distribution/alerts')
      setAlerts(body.alerts ?? [])
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    void load()
  }, [load])

  const severityClass = (severity: string) => {
    const value = severity.toLowerCase()
    if (value.includes('crit') || value.includes('high'))
      return 'severity-critical'
    if (value.includes('warn') || value.includes('medium'))
      return 'severity-warning'
    return 'severity-info'
  }

  return (
    <div className="table-card">
      <div className="table-heading">
        <h3>هشدارهای توزیع</h3>
        <button className="secondary-button" disabled={loading}
          onClick={() => void load()}>
          {loading ? 'در حال دریافت…' : 'تازه‌سازی'}
        </button>
      </div>
      <div className="closing-body">
        {error && <div className="auth-error">{error}</div>}
        {!error && alerts.length === 0 && (
          <div className="empty-state">
            {loading ? 'در حال دریافت هشدارها…' : 'هشدار فعالی نیست.'}
          </div>
        )}
        {alerts.map((alert, index) => (
          <div key={`${alert.type}-${alert.tripId ?? ''}-${index}`}
            className="stop-meta">
            <span className={`severity-badge ${severityClass(alert.severity)}`}>
              {alert.severityLabel || alert.typeLabel}
            </span>
            <strong>{alert.title}</strong> — {alert.message}
            {alert.tripNumber ? ` | سفر ${alert.tripNumber}` : ''}
            {alert.driverName ? ` | راننده ${alert.driverName}` : ''}
            {alert.vehiclePlate ? ` | خودرو ${alert.vehiclePlate}` : ''}
            {alert.amount != null ? ` | ${faMoney(alert.amount)}` : ''}
            {alert.ageHours != null
              ? ` | از ${faNumber(alert.ageHours)} ساعت پیش` : ''}
          </div>
        ))}
      </div>
    </div>
  )
}

// گزارش عملکرد راننده‌ها و خودروها (فاز C) در بازه‌ی جلالی انتخابی؛
// جمع‌ها و نرخ موفقیت را سرور محاسبه می‌کند.
function PerformanceReport() {
  const [from, setFrom] = useState(
    () => jalaliInputOf(new Date(Date.now() - 29 * 24 * 60 * 60 * 1000)))
  const [to, setTo] = useState(todayJalaliInput())
  const [report, setReport] = useState<Performance | null>(null)
  const [error, setError] = useState('')
  const [loading, setLoading] = useState(false)

  const load = useCallback(async (fromJalali: string, toJalali: string) => {
    const fromIso = parseJalaliInput(fromJalali)
    const toIso = parseJalaliInput(toJalali)
    if (!fromIso || !toIso) {
      setError('تاریخ جلالی معتبر وارد کنید؛ مثل ۱۴۰۵/۰۱/۱۵.')
      return
    }
    setLoading(true)
    setError('')
    try {
      const body = await request(
        `/api/v1/distribution/reports/performance?from=${fromIso}&to=${toIso}`)
      setReport(body as Performance)
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setLoading(false)
    }
  }, [])

  useEffect(() => {
    void load(from, to)
    // فقط بارگذاری نخست با بازه‌ی پیش‌فرض؛ بازه‌های بعدی با دکمه است.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [load])

  const percent = (value: number) => `${faNumber(value)}٪`

  return (
    <div className="table-card">
      <div className="table-heading">
        <h3>گزارش عملکرد توزیع</h3>
        {report && (
          <span>
            {formatJalali(report.from)} تا {formatJalali(report.to)}
          </span>
        )}
      </div>
      <div className="report-filters">
        <label>از تاریخ (جلالی)
          <input value={from} onChange={(e) => setFrom(e.target.value)} />
        </label>
        <label>تا تاریخ (جلالی)
          <input value={to} onChange={(e) => setTo(e.target.value)} />
        </label>
        <button className="primary-button" disabled={loading}
          onClick={() => void load(from, to)}>
          {loading ? 'در حال دریافت…' : 'نمایش گزارش'}
        </button>
      </div>
      <div className="closing-body">
        {error && <div className="auth-error">{error}</div>}
        {report && (
          <>
            <div className="report-summary">
              <span>سفرها: {faNumber(report.totals.trips)}</span>
              <span>بسته‌شده: {faNumber(report.totals.closedTrips)}</span>
              <span>
                تحویل‌شده: {faNumber(report.totals.deliveredStops)}
              </span>
              <span>ناموفق: {faNumber(report.totals.failedStops)}</span>
              <span>
                نرخ موفقیت: {percent(report.totals.successRatePercent)}
              </span>
              <span>وصول: {faMoney(report.totals.collectedTotal)}</span>
              <span>کسری: {faNumber(report.totals.shortageQuantity)}</span>
              <span>مسافت: {faNumber(report.totals.distanceKm)} کیلومتر</span>
              <span>سوخت: {faMoney(report.totals.fuelAmount)}</span>
            </div>
            <h4>عملکرد راننده‌ها</h4>
            {report.drivers.length === 0
              ? <div className="empty-state">
                  در این بازه سفری برای راننده‌ای ثبت نشده است.
                </div>
              : (
                <div className="table-wrap">
                  <table>
                    <thead>
                      <tr>
                        <th>راننده</th><th>سفر</th><th>بسته‌شده</th>
                        <th>توقف</th><th>تحویل‌شده</th><th>ناموفق</th>
                        <th>نرخ موفقیت</th><th>وصول</th><th>کسری</th>
                        <th>مسافت (کیلومتر)</th><th>سوخت</th>
                      </tr>
                    </thead>
                    <tbody>
                      {report.drivers.map((driver) => (
                        <tr key={driver.driverId}>
                          <td className="product-name">{driver.driverName}</td>
                          <td>{faNumber(driver.trips)}</td>
                          <td>{faNumber(driver.closedTrips)}</td>
                          <td>{faNumber(driver.stops)}</td>
                          <td>{faNumber(driver.deliveredStops)}</td>
                          <td>{faNumber(driver.failedStops)}</td>
                          <td>{percent(driver.successRatePercent)}</td>
                          <td>{faMoney(driver.collectedTotal)}</td>
                          <td>{faNumber(driver.shortageQuantity)}</td>
                          <td>{faNumber(driver.distanceKm)}</td>
                          <td>{faMoney(driver.fuelAmount)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            <h4>عملکرد خودروها</h4>
            {report.vehicles.length === 0
              ? <div className="empty-state">
                  در این بازه سفری برای خودرویی ثبت نشده است.
                </div>
              : (
                <div className="table-wrap">
                  <table>
                    <thead>
                      <tr>
                        <th>خودرو</th><th>سفر</th><th>بسته‌شده</th>
                        <th>تحویل‌شده</th><th>ناموفق</th>
                        <th>نرخ موفقیت</th><th>مسافت (کیلومتر)</th>
                        <th>سوخت</th>
                      </tr>
                    </thead>
                    <tbody>
                      {report.vehicles.map((vehicle) => (
                        <tr key={vehicle.vehicleId}>
                          <td className="product-name">
                            {vehicle.plateNumber}
                          </td>
                          <td>{faNumber(vehicle.trips)}</td>
                          <td>{faNumber(vehicle.closedTrips)}</td>
                          <td>{faNumber(vehicle.deliveredStops)}</td>
                          <td>{faNumber(vehicle.failedStops)}</td>
                          <td>{percent(vehicle.successRatePercent)}</td>
                          <td>{faNumber(vehicle.distanceKm)}</td>
                          <td>{faMoney(vehicle.fuelAmount)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
          </>
        )}
      </div>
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
  const canViewTrips = hasPermission('distribution.trips.view')
  const canViewReports = hasPermission('distribution.reports.view')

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
          <p>برنامه‌ریزی سفر، بارگیری روی خودرو، تحویل توقف‌ها، وصول راننده و بستن سفر و تسویه</p>
        </div>
      </div>
      {error && <div className="auth-error">{error}</div>}
      {notice && <div className="trip-warning">{notice}</div>}

      {canViewTrips && <DistributionAlerts />}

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
            busy={busy} run={run} showClosing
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

      {canViewReports && <PerformanceReport />}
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
