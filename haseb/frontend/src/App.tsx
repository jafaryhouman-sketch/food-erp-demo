import { Suspense, lazy, useEffect, useMemo, useRef, useState } from 'react'
import './App.css'
import {
  apiFetch, getCurrentUser, logout as apiLogout, onAuthEvent,
  refreshSession, type CurrentUser,
} from './api'
import { ChangePasswordScreen, LoginScreen } from './AuthScreens'
// کد-اسپلیت صفحه‌ها (فاز D کارایی): هر صفحه chunk جدا دارد و فقط هنگام
// بازشدن بارگذاری می‌شود؛ بار اول برنامه (ورود + صفحه‌ی اصلی) سبک‌تر است
// و chunkهای هش‌دار در nginx یک سال کش می‌شوند. نوع‌ها با import type
// می‌آیند تا هیچ وابستگی اجرایی به chunk صفحه ساخته نشود.
import type { TreasuryAccount } from './FinancePage'
import type { DashboardTarget } from './DashboardPage'
const AdminPage = lazy(() => import('./AdminPage'))
const PurchasingPage = lazy(() => import('./PurchasingPage'))
const FinancePage = lazy(() => import('./FinancePage'))
const ReportsPage = lazy(() => import('./ReportsPage'))
const DashboardPage = lazy(() => import('./DashboardPage'))
const FinanceAlertsPanel = lazy(() =>
  import('./DashboardPage').then(m => ({ default: m.FinanceAlertsPanel })))
const PortalPage = lazy(() =>
  import('./PortalPage').then(m => ({ default: m.PortalPage })))
const RetailPage = lazy(() =>
  import('./RetailPage').then(m => ({ default: m.RetailPage })))
const ReviewToolsPage = lazy(() => import('./ReviewToolsPage'))
const NextFeaturesPage = lazy(() =>
  import('./NextFeaturesPage').then(m => ({ default: m.NextFeaturesPage })))
const FleetPage = lazy(() => import('./FleetPage'))
const TripsPage = lazy(() => import('./TripsPage'))
const DriverTripsPage = lazy(() =>
  import('./TripsPage').then(m => ({ default: m.DriverTripsPage })))
import { parseJalaliInput } from './jalali'

type UnitConversion = { id?: number; unitName: string; factorToBase: number; isDefaultForPurchase: boolean; isDefaultForSale: boolean }
type Product = {
  id: number
  code: string
  name: string
  category: string
  unit: string
  price: number
  isActive: boolean
  trackBatch: boolean
  trackExpiry: boolean
  shelfLifeDays?: number | null
  weightKgPerUnit?: number | null
  volumeM3PerUnit?: number | null
  requiresRefrigeration?: boolean
  unitConversions?: UnitConversion[]
}
type Warehouse = { id: number; code: string; name: string; type: string; isActive: boolean }
type Customer = {
  id: number; code: string; name: string; type: string; typeLabel: string
  contactName?: string | null; phone?: string | null; city?: string | null
  address?: string | null; taxId?: string | null
  creditLimit: number; paymentTermsDays: number
  priceListId?: number | null; priceListName?: string | null; isActive: boolean
  receivables: number; balance: number; availableCredit: number
  confirmedOrderExposure?: number; creditExposure?: number
}
type PriceList = {
  id: number; code: string; name: string; description?: string | null
  isActive: boolean; isDefault: boolean; itemCount: number; customerCount: number
}
type PriceListItem = {
  id: number; priceListId: number; productId: number
  productCode?: string; productName?: string; unit?: string; basePrice?: number
  unitPrice: number; effectiveFrom?: string | null; effectiveTo?: string | null
}

// سفارش فروش (فاز B چرخه‌ی مشتری و سفارش)
type OrderLine = {
  id: number; productId: number; productCode?: string; productName?: string
  baseUnit?: string; quantity: number; unit: string; baseQuantity: number
  unitPrice: number; priceSource: string; priceSourceLabel: string
  isPriceOverridden: boolean; discountPercent: number; taxRatePercent: number
  lineSubtotal: number; lineDiscountAmount: number; orderDiscountAllocated: number
  lineTaxAmount: number; lineTotal: number
  loadedQuantity?: number; deliveredQuantity: number; returnedQuantity: number
  remainingCancelledQuantity?: number
  remainingToLoadQuantity?: number; loadedUndeliveredQuantity?: number
  returnableQuantity?: number
}
type SalesOrder = {
  id: number; orderNumber: string; customerId: number
  customerCode?: string; customerName?: string
  warehouseId: number; warehouseName?: string
  status: string; statusLabel: string; allowedTransitions: string[]
  notes?: string | null; orderDiscountPercent: number; orderDiscountAmount: number
  taxRatePercent: number; subtotal: number; lineDiscountTotal: number
  orderDiscountTotal: number; discountTotal: number; taxTotal: number
  grandTotal: number
  creditApproved: boolean; creditApprovalReason?: string | null
  discountApproved: boolean; discountApprovalReason?: string | null
  approvedBy?: string | null
  reservationId?: number | null; needsReReservation: boolean
  reservationStatusLabel?: string | null; reservationExpiresAt?: string | null
  createdAt: string; confirmedAt?: string | null
  cancelledAt?: string | null; cancelReason?: string | null
  completedAt?: string | null; completionReason?: string | null
  lines: OrderLine[]
}
type OrderLineForm = {
  productId: string; quantity: string; unit: string
  unitPrice: string; priceHint: string; discountPercent: string
}
const emptyOrderLineForm: OrderLineForm = {
  productId: '', quantity: '1', unit: '', unitPrice: '', priceHint: '', discountPercent: '0',
}
const orderStatusLabels: Record<string, string> = {
  Draft: 'پیش‌نویس', Confirmed: 'تأییدشده (بدون رزرو)',
  Reserved: 'رزروشده / آماده‌ی بارگیری', Loaded: 'بارگیری‌شده',
  PartiallyDelivered: 'تحویل جزئی', Delivered: 'تحویل‌شده',
  Completed: 'تکمیل‌شده', Cancelled: 'لغوشده',
}

// بارگیری، تحویل، فاکتور، مرجوعی و وصول (فاز C چرخه‌ی مشتری و سفارش)
type InvoiceLine = {
  id: number; salesOrderLineId: number; productId: number
  productCode?: string; productName?: string; baseUnit?: string
  quantity: number; unitPrice: number; discountPercent: number
  taxRatePercent: number; lineSubtotal: number; lineDiscountAmount: number
  orderDiscountAllocated: number; lineTaxAmount: number; lineTotal: number
}
type SalesInvoice = {
  id: number; invoiceNumber: string; customerId: number
  customerCode?: string; customerName?: string
  salesOrderId: number; orderNumber?: string
  salesDeliveryId: number; deliveryNumber?: string
  issuedAt: string; dueDate: string; paymentTermsDays: number
  subtotal: number; lineDiscountTotal: number; orderDiscountTotal: number
  discountTotal: number; taxTotal: number; grandTotal: number
  amountPaid: number; amountRemaining: number
  status: string; statusLabel: string; lines: InvoiceLine[]
}
type PaymentAllocation = {
  id: number; salesInvoiceId: number; invoiceNumber?: string; amount: number
}
type CustomerPayment = {
  id: number; paymentNumber: string; customerId: number
  customerCode?: string; customerName?: string
  amount: number; method: string; methodLabel: string
  paymentDate: string; reference?: string | null; notes?: string | null
  isReversed: boolean; reversedAt?: string | null
  reversalReason?: string | null
  treasuryAccountId?: number | null; treasuryAccountName?: string | null
  allocatedAmount: number; unallocatedAmount: number
  allocations: PaymentAllocation[]
}
type SalesReturnLine = {
  id: number; salesOrderLineId: number; productId: number
  productCode?: string; productName?: string; baseUnit?: string
  stockBatchId: number; batchCode?: string; expiryDate?: string | null
  quantity: number; acceptedQuantity?: number | null
  unitPrice: number; creditAmount: number
}
type SalesReturn = {
  id: number; returnNumber: string; customerId: number
  customerCode?: string; customerName?: string
  salesOrderId: number; orderNumber?: string
  salesInvoiceId?: number | null; invoiceNumber?: string | null
  status: string; statusLabel: string; reason: string
  notes?: string | null; createdAt: string
  creditNoteNumber?: string | null; creditAmount: number
  inspectedAt?: string | null; inspectedBy?: string | null
  lines: SalesReturnLine[]
}
type LoadingLine = {
  id: number; salesOrderLineId: number; productId: number
  productCode?: string; productName?: string; baseUnit?: string
  batchCode?: string; expiryDate?: string | null
  quantity: number; deliveredQuantity: number
  returnedToWarehouseQuantity: number; onVehicleQuantity: number
}
type SalesLoading = {
  id: number; loadingNumber: string; salesOrderId: number
  orderNumber?: string; fromWarehouseName?: string
  transitWarehouseName?: string; notes?: string | null; createdAt: string
  lines: LoadingLine[]
}
type SalesDelivery = {
  id: number; deliveryNumber: string; salesOrderId: number
  orderNumber?: string; customerName?: string
  receiverName?: string | null; notes?: string | null; deliveredAt: string
  invoiceId?: number | null; invoiceNumber?: string | null
  lines: { id: number; productName?: string; batchCode?: string; quantity: number; baseUnit?: string }[]
}
type OrderDocuments = {
  order: SalesOrder; loadings: SalesLoading[]; deliveries: SalesDelivery[]
  invoices: SalesInvoice[]; returns: SalesReturn[]
}
type TimelineEvent = {
  at: string; type: string; title: string
  description?: string | null; documentNumber?: string | null
}
type StatementEntry = {
  date: string; type: string; typeLabel: string; documentNumber: string
  description?: string | null; debit: number; credit: number
  runningBalance: number
}
type CustomerStatement = {
  balance: {
    customerId: number; customerCode: string; customerName: string
    creditLimit: number; paymentTermsDays: number
    openInvoiceTotal: number; returnCreditTotal: number; paymentTotal: number
    balance: number; availableCredit: number
    confirmedOrderExposure: number; creditExposure: number
    unappliedCredit: number; overdueInvoiceTotal: number
    overdueInvoiceCount: number
  }
  entries: StatementEntry[]
  invoices: SalesInvoice[]
  payments: CustomerPayment[]
  returns: SalesReturn[]
}
const invoiceStatusLabels: Record<string, string> = {
  Unpaid: 'پرداخت‌نشده', PartiallyPaid: 'پرداخت جزئی',
  Paid: 'تسویه‌شده', Overdue: 'سررسیدگذشته',
}
const paymentMethodLabels: Record<string, string> = {
  Cash: 'نقد', Card: 'کارت', Cheque: 'چک', Transfer: 'حواله/کارت‌به‌کارت', Other: 'سایر',
}

type CustomerForm = {
  code: string; name: string; type: string; contactName: string; phone: string
  city: string; address: string; taxId: string; creditLimit: string
  paymentTermsDays: string; priceListId: string; isActive: boolean
}
type PriceListForm = {
  code: string; name: string; description: string; isActive: boolean; isDefault: boolean
}
const emptyCustomerForm: CustomerForm = {
  code: '', name: '', type: 'Retail', contactName: '', phone: '', city: '',
  address: '', taxId: '', creditLimit: '0', paymentTermsDays: '30',
  priceListId: '', isActive: true,
}
const emptyPriceListForm: PriceListForm = {
  code: '', name: '', description: '', isActive: true, isDefault: false,
}
const customerTypeLabels: Record<string, string> = {
  Retail: 'خرده‌فروش', Wholesale: 'عمده‌فروش', Distributor: 'پخش‌کننده', Other: 'سایر',
}
type Balance = { id: number; warehouseId: number; warehouseName: string; warehouseType?: string; isReturnBatch?: boolean; productId: number; productCode: string; productName: string; unit: string; stockBatchId: number; batchCode: string; productionDate?: string | null; expiryDate?: string | null; isLegacyBatch: boolean; quantity: number; reservedQuantity: number; availableQuantity: number }

type InventoryRow = { productId: number; code: string; name: string; category: string; unit: string; quantity: number; reservedQuantity: number; availableQuantity: number; minimumQuantity: number; isLowStock: boolean }
type ReservationAllocation = { id: number; productId: number; productCode?: string; productName?: string; unit?: string; stockBatchId: number; batchCode?: string; expiryDate?: string | null; quantity: number; consumedQuantity: number; releasedQuantity: number; remainingQuantity: number }
type Reservation = { id: number; warehouseId: number; warehouseName?: string; referenceType?: string | null; referenceId?: number | null; status: string; statusLabel: string; expiresAt: string; createdAt: string; allocations: ReservationAllocation[] }
type TransferLine = { id: number; productId: number; productCode?: string; productName?: string; unit?: string; stockBatchId: number; batchCode?: string; expiryDate?: string | null; quantity: number; receivedQuantity: number; shortageQuantity: number; remainingQuantity: number }
type Transfer = { id: number; fromWarehouseId: number; fromWarehouseName?: string; toWarehouseId: number; toWarehouseName?: string; toWarehouseType?: string; transitWarehouseName?: string | null; status: string; statusLabel: string; reason?: string | null; createdAt: string; shippedAt?: string | null; receivedAt?: string | null; lines: TransferLine[] }
type Movement = { id: number; productId: number; productName: string; productCode: string; type: string; movementType?: string; warehouseName?: string; batchCode?: string; expiryDate?: string | null; quantity: number; balanceAfter: number; originalQuantity?: number | null; originalUnit?: string | null; description?: string; createdAt: string; unit: string }
type AlertItem = { productId: number; productCode?: string | null; productName?: string | null; unit?: string | null; stockBatchId?: number | null; batchCode?: string | null; expiryDate?: string | null; quantity: number }
type InventoryAlert = {
  type: string; typeLabel: string; severity: string; severityLabel: string
  title: string; message: string
  warehouseId?: number | null; warehouseName?: string | null; warehouseType?: string | null
  productId?: number | null; productCode?: string | null; productName?: string | null; unit?: string | null
  stockBatchId?: number | null; batchCode?: string | null; expiryDate?: string | null; daysToExpiry?: number | null
  quantity?: number | null; physicalQuantity?: number | null; reservedQuantity?: number | null
  availableQuantity?: number | null; expiredQuantity?: number | null; minimumQuantity?: number | null
  reservationId?: number | null; reservationExpiresAt?: string | null; hoursToReservationExpiry?: number | null
  transferId?: number | null; transferStatus?: string | null
  fromWarehouseName?: string | null; toWarehouseName?: string | null
  shippedAt?: string | null; ageDays?: number | null; remainingQuantity?: number | null
  items?: AlertItem[] | null
}
type AlertReport = {
  generatedAt: string
  thresholds: { nearExpiryDays: number; reservationExpiringWithinHours: number; transferStaleDays: number }
  countsByType: Record<string, number>
  countsBySeverity: Record<string, number>
  alerts: InventoryAlert[]
}
type FefoLine = { stockBatchId: number; batchCode: string; expiryDate?: string | null; daysToExpiry?: number | null; isLegacyBatch: boolean; physicalQuantity: number; reservedQuantity: number; availableQuantity: number; suggestedQuantity: number }
type FefoSuggestion = {
  warehouseId: number; warehouseName: string; productId: number; productCode: string; productName: string
  baseUnit: string; requestedQuantity: number; requestedUnit: string; requestedBaseQuantity: number
  availableQuantity: number; allocatedQuantity: number; shortfallQuantity: number; isFullyCovered: boolean
  lines: FefoLine[]
}

type ProductForm = {
  code: string
  name: string
  category: string
  unit: string
  price: number
  isActive: boolean
  trackBatch: boolean
  trackExpiry: boolean
  shelfLifeDays: string
  weightKgPerUnit: string
  volumeM3PerUnit: string
  requiresRefrigeration: boolean
  conversionUnit: string
  conversionFactor: string
}

const emptyForm: ProductForm = {
  code: '',
  name: '',
  category: '',
  unit: 'عدد',
  price: 0,
  isActive: true,
  trackBatch: true,
  trackExpiry: true,
  shelfLifeDays: '',
  weightKgPerUnit: '',
  volumeM3PerUnit: '',
  requiresRefrigeration: false,
  conversionUnit: '',
  conversionFactor: '',
}

const money = (value: number) =>
  new Intl.NumberFormat('fa-IR').format(value || 0)

type Page = 'products' | 'inventory' | 'customers' | 'orders' | 'finance'
  | 'purchasing' | 'treasury' | 'reports' | 'dashboard' | 'fleet' | 'trips'
  | 'my-trips' | 'admin' | 'portal' | 'retail' | 'review-tools' | 'next-features'
// مسیرنما هم‌نام با گروه و عنوان منوی اصلی است تا عنوان صفحه‌ها گم نشود.
const breadcrumbs: Record<Page, [string, string]> = {
  dashboard: ['مدیریت', 'داشبورد مدیریتی'],
  portal: ['حساب مشتری', 'حساب من'],
  retail: ['معاملات', 'صندوق و انبارگردانی تصویری'],
  orders: ['معاملات', 'فروش و سفارش‌ها'],
  products: ['لیست‌ها', 'کالاها و خدمات'],
  inventory: ['لیست‌ها', 'انبار و موجودی'],
  finance: ['مالی و وصول', 'فاکتورها و وصول'],
  customers: ['مالی و وصول', 'مشتریان و قیمت‌ها'],
  purchasing: ['مالی و وصول', 'خرید و تأمین‌کنندگان'],
  treasury: ['مالی و وصول', 'خزانه‌داری، چک و اسناد مالی'],
  reports: ['مالی و وصول', 'گزارش‌های مالی و عملیاتی'],
  fleet: ['توزیع', 'ناوگان و مسیرهای توزیع'],
  trips: ['توزیع', 'سفرهای توزیع'],
  'my-trips': ['توزیع', 'سفرهای من'],
  'review-tools': ['سیستم', 'ورود اطلاعات، انبارگردانی و چاپ برچسب'],
  admin: ['سیستم', 'کاربران، نقش‌ها و ممیزی'],
  'next-features': ['مالی و وصول', 'حسابداری، حقوق، مودیان، GPS و شمارش تصویری'],
}

export default function App() {
  const [products, setProducts] = useState<Product[]>([])
  const [activePage, setActivePage] = useState<Page>('products')
  // نشست کاربر (فاز C): null یعنی هنوز بررسی نشده یا وارد نشده است.
  const [authUser, setAuthUser] = useState<CurrentUser | null>(null)
  const [authChecked, setAuthChecked] = useState(false)
  const [toast, setToast] = useState('')
  const can = (code: string) => authUser?.permissions.includes(code) ?? false
  const canAny = (codes: string[]) => codes.some(code => can(code))
  const [inventory, setInventory] = useState<InventoryRow[]>([])
  const [movements, setMovements] = useState<Movement[]>([])
  const [movementProductId, setMovementProductId] = useState('')
  const [movementType, setMovementType] = useState<'in' | 'out'>('in')
  const [movementQuantity, setMovementQuantity] = useState('')
  const [movementDescription, setMovementDescription] = useState('')
  const [movementSaving, setMovementSaving] = useState(false)
  const [warehouses, setWarehouses] = useState<Warehouse[]>([])
  const [balances, setBalances] = useState<Balance[]>([])
  const [warehouseFilter, setWarehouseFilter] = useState('')
  const [alertReport, setAlertReport] = useState<AlertReport | null>(null)
  const [alertsLoading, setAlertsLoading] = useState(false)
  const [alertsError, setAlertsError] = useState('')
  const [alertTypeFilter, setAlertTypeFilter] = useState('')
  const [onlyExpiryBalances, setOnlyExpiryBalances] = useState(false)
  const [highlight, setHighlight] = useState<{ balanceKey?: string; productId?: number; reservationId?: number; transferId?: number }>({})
  const [reservationFefo, setReservationFefo] = useState<FefoSuggestion | null>(null)
  const [reservationFefoError, setReservationFefoError] = useState('')
  const [reservationFefoLoading, setReservationFefoLoading] = useState(false)
  const [movementFefo, setMovementFefo] = useState<FefoSuggestion | null>(null)
  const [movementFefoError, setMovementFefoError] = useState('')
  const [movementFefoLoading, setMovementFefoLoading] = useState(false)
  const [movementWarehouseId, setMovementWarehouseId] = useState('')
  const [receiptProductId, setReceiptProductId] = useState('')
  const [receiptWarehouseId, setReceiptWarehouseId] = useState('')
  const [receiptQuantity, setReceiptQuantity] = useState('')
  const [receiptUnit, setReceiptUnit] = useState('')
  const [receiptBatchCode, setReceiptBatchCode] = useState('')
  const [receiptProductionDate, setReceiptProductionDate] = useState('')
  const [receiptExpiryDate, setReceiptExpiryDate] = useState('')
  const [receiptUnitCost, setReceiptUnitCost] = useState('')
  const [receiptDescription, setReceiptDescription] = useState('')
  const [receiptSaving, setReceiptSaving] = useState(false)
  const receiptIdempotencyKey = useRef<string | null>(null)
  const [reservations, setReservations] = useState<Reservation[]>([])
  const [reservationProductId, setReservationProductId] = useState('')
  const [reservationWarehouseId, setReservationWarehouseId] = useState('')
  const [reservationQuantity, setReservationQuantity] = useState('')
  const [reservationUnit, setReservationUnit] = useState('')
  const [reservationReference, setReservationReference] = useState('')
  const [reservationSaving, setReservationSaving] = useState(false)
  const [reservationActionId, setReservationActionId] = useState<number | null>(null)
  const reservationIdempotencyKey = useRef<string | null>(null)
  const reservationActionKeys = useRef<Record<string, string>>({})
  const [transfers, setTransfers] = useState<Transfer[]>([])
  const [transferProductId, setTransferProductId] = useState('')
  const [transferFromWarehouseId, setTransferFromWarehouseId] = useState('')
  const [transferToWarehouseId, setTransferToWarehouseId] = useState('')
  const [transferQuantity, setTransferQuantity] = useState('')
  const [transferUnit, setTransferUnit] = useState('')
  const [transferBatchId, setTransferBatchId] = useState('')
  const [transferReason, setTransferReason] = useState('')
  const [transferSaving, setTransferSaving] = useState(false)
  const [transferActionId, setTransferActionId] = useState<number | null>(null)
  const transferCreateKey = useRef<string | null>(null)
  const transferActionKeys = useRef<Record<string, string>>({})
  const [receiveDrafts, setReceiveDrafts] = useState<Record<number, { quantity: string; shortage: string }>>({})
  const [shortageReasons, setShortageReasons] = useState<Record<number, string>>({})
  const [warehouseCode, setWarehouseCode] = useState('')
  const [warehouseName, setWarehouseName] = useState('')
  const [warehouseType, setWarehouseType] = useState('Main')
  const [warehouseSaving, setWarehouseSaving] = useState(false)
  const [returnProductId, setReturnProductId] = useState('')
  const [returnQuantity, setReturnQuantity] = useState('')
  const [returnUnit, setReturnUnit] = useState('')
  const [returnBatchId, setReturnBatchId] = useState('')
  const [returnBatchCode, setReturnBatchCode] = useState('')
  const [returnExpiryDate, setReturnExpiryDate] = useState('')
  const [returnReason, setReturnReason] = useState('')
  const [returnReference, setReturnReference] = useState('')
  const [returnSaving, setReturnSaving] = useState(false)
  const returnIdempotencyKey = useRef<string | null>(null)
  const [releaseBalanceKey, setReleaseBalanceKey] = useState('')
  const [releaseQuantity, setReleaseQuantity] = useState('')
  const [releaseReason, setReleaseReason] = useState('')
  const [releaseSaving, setReleaseSaving] = useState(false)
  const releaseIdempotencyKey = useRef<string | null>(null)
  const [writeOffWarehouseId, setWriteOffWarehouseId] = useState('')
  const [writeOffBalanceKey, setWriteOffBalanceKey] = useState('')
  const [writeOffKind, setWriteOffKind] = useState('Damage')
  const [writeOffQuantity, setWriteOffQuantity] = useState('')
  const [writeOffReason, setWriteOffReason] = useState('')
  const [writeOffSaving, setWriteOffSaving] = useState(false)
  const writeOffIdempotencyKey = useRef<string | null>(null)
  // کلید Idempotency یک تلاش ثبت گردش؛ در تلاش دوباره با همان ورودی‌ها ثابت می‌ماند
  // تا ثبت دوباره موجودی را دوبار تغییر ندهد و با تغییر ورودی یا موفقیت، تازه می‌شود.
  const movementIdempotencyKey = useRef<string | null>(null)
  const [minimumDrafts, setMinimumDrafts] = useState<Record<number, string>>({})
  const [inventorySearch, setInventorySearch] = useState('')
  const [onlyLowStock, setOnlyLowStock] = useState(false)
  const [inventorySort, setInventorySort] = useState<'name' | 'quantity'>('name')
  const [movementFilter, setMovementFilter] = useState<'all' | 'in' | 'out'>('all')
  const [search, setSearch] = useState('')
  const [loading, setLoading] = useState(true)
  const [error, setError] = useState('')
  const [modalOpen, setModalOpen] = useState(false)
  const [editingId, setEditingId] = useState<number | null>(null)
  const [form, setForm] = useState<ProductForm>(emptyForm)
  const [saving, setSaving] = useState(false)
  const [apiConnected, setApiConnected] = useState<boolean | null>(null)
  // مشتری و لیست قیمت (فاز A چرخه‌ی مشتری و سفارش)
  const [customers, setCustomers] = useState<Customer[]>([])
  const [customerSearch, setCustomerSearch] = useState('')
  const [customerActiveFilter, setCustomerActiveFilter] = useState('')
  const [customerModalOpen, setCustomerModalOpen] = useState(false)
  const [editingCustomerId, setEditingCustomerId] = useState<number | null>(null)
  const [customerForm, setCustomerForm] = useState<CustomerForm>(emptyCustomerForm)
  const [customerSaving, setCustomerSaving] = useState(false)
  const customerCreateKey = useRef<string | null>(null)
  const [priceLists, setPriceLists] = useState<PriceList[]>([])
  const [priceListModalOpen, setPriceListModalOpen] = useState(false)
  const [editingPriceListId, setEditingPriceListId] = useState<number | null>(null)
  const [priceListForm, setPriceListForm] = useState<PriceListForm>(emptyPriceListForm)
  const [priceListSaving, setPriceListSaving] = useState(false)
  const priceListCreateKey = useRef<string | null>(null)
  const [selectedPriceListId, setSelectedPriceListId] = useState('')
  const [priceItems, setPriceItems] = useState<PriceListItem[]>([])
  const [priceItemProductId, setPriceItemProductId] = useState('')
  const [priceItemUnitPrice, setPriceItemUnitPrice] = useState('')
  const [priceItemFrom, setPriceItemFrom] = useState('')
  const [priceItemTo, setPriceItemTo] = useState('')
  const [priceItemSaving, setPriceItemSaving] = useState(false)


  // سفارش فروش (فاز B چرخه‌ی مشتری و سفارش)
  const [orders, setOrders] = useState<SalesOrder[]>([])
  const [orderSearch, setOrderSearch] = useState('')
  const [orderStatusFilter, setOrderStatusFilter] = useState('')
  const [orderNeedsFilter, setOrderNeedsFilter] = useState(false)
  const [selectedOrder, setSelectedOrder] = useState<SalesOrder | null>(null)
  const [orderModalOpen, setOrderModalOpen] = useState(false)
  const [editingOrderId, setEditingOrderId] = useState<number | null>(null)
  const [orderCustomerId, setOrderCustomerId] = useState('')
  const [orderWarehouseId, setOrderWarehouseId] = useState('')
  const [orderLinesForm, setOrderLinesForm] = useState<OrderLineForm[]>([{ ...emptyOrderLineForm }])
  const [orderDiscountPercent, setOrderDiscountPercent] = useState('0')
  const [orderDiscountAmount, setOrderDiscountAmount] = useState('0')
  const [orderNotes, setOrderNotes] = useState('')
  const [orderSaving, setOrderSaving] = useState(false)
  const [orderActionId, setOrderActionId] = useState<number | null>(null)
  const [salesTaxRate, setSalesTaxRate] = useState(10)
  const [salesMaxDiscount, setSalesMaxDiscount] = useState(10)
  const orderCreateKey = useRef<string | null>(null)
  const orderActionKeys = useRef<Record<string, string>>({})

  // فاکتور، وصول و مرجوعی (فاز C چرخه‌ی مشتری و سفارش)
  const [invoices, setInvoices] = useState<SalesInvoice[]>([])
  const [invoiceSearch, setInvoiceSearch] = useState('')
  const [invoiceStatusFilter, setInvoiceStatusFilter] = useState('')
  const [invoiceOverdueOnly, setInvoiceOverdueOnly] = useState(false)
  const [selectedInvoice, setSelectedInvoice] = useState<SalesInvoice | null>(null)
  const [payments, setPayments] = useState<CustomerPayment[]>([])
  const [salesReturns, setSalesReturns] = useState<SalesReturn[]>([])
  const [financeActionId, setFinanceActionId] = useState<number | null>(null)
  const [orderDocuments, setOrderDocuments] = useState<OrderDocuments | null>(null)
  const [orderTimeline, setOrderTimeline] = useState<TimelineEvent[]>([])
  const [statementCustomerId, setStatementCustomerId] = useState('')
  const [statement, setStatement] = useState<CustomerStatement | null>(null)
  const [paymentCustomerId, setPaymentCustomerId] = useState('')
  const [paymentAmount, setPaymentAmount] = useState('')
  const [paymentMethod, setPaymentMethod] = useState('Cash')
  const [paymentDate, setPaymentDate] = useState('')
  const [paymentReference, setPaymentReference] = useState('')
  const [treasuryAccounts, setTreasuryAccounts] = useState<TreasuryAccount[]>([])
  const [paymentTreasuryAccountId, setPaymentTreasuryAccountId] = useState('')
  // مشخصات چک دریافتی (فاز B مالی)؛ سررسید جلالی وارد می‌شود.
  const [chequeNumber, setChequeNumber] = useState('')
  const [chequeBank, setChequeBank] = useState('')
  const [chequeDueJalali, setChequeDueJalali] = useState('')
  const [paymentAllocations, setPaymentAllocations] = useState<Record<number, string>>({})
  const [paymentSaving, setPaymentSaving] = useState(false)
  const paymentCreateKey = useRef<string | null>(null)

  async function loadProducts() {
    try {
      const response = await apiFetch('/api/v1/products')
      if (!response.ok) {
        setApiConnected(false)
        throw new Error('دریافت فهرست کالاها ناموفق بود.')
      }
      const data = (await response.json()) as Product[]
      setProducts(data)
      setApiConnected(true)
    } catch (err) {
      setApiConnected(false)
      throw err
    }
  }

  async function loadInventory() {
    const [stockResponse, movementResponse, warehouseResponse, balanceResponse, reservationResponse, transferResponse] = await Promise.all([
      apiFetch('/api/v1/inventory'), apiFetch('/api/v1/inventory/movements'),
      apiFetch('/api/v1/warehouses'), apiFetch('/api/v1/inventory/balances'),
      apiFetch('/api/v1/inventory/reservations'),
      apiFetch('/api/v1/inventory/transfers'),
    ])
    if (!stockResponse.ok || !movementResponse.ok) throw new Error('دریافت اطلاعات انبار ناموفق بود.')
    setInventory(await stockResponse.json())
    setMovements(await movementResponse.json())
    if (warehouseResponse.ok) setWarehouses(await warehouseResponse.json())
    if (balanceResponse.ok) setBalances(await balanceResponse.json())
    if (reservationResponse.ok) setReservations(await reservationResponse.json())
    if (transferResponse.ok) setTransfers(await transferResponse.json())
    await loadAlerts()
  }

  // هشدارهای انبار (فاز ۵)؛ خطای آن جدا از بقیه انبار نشان داده می‌شود تا
  // یک خطای هشدارها کل صفحه انبار را از کار نیندازد.
  async function loadAlerts() {
    setAlertsLoading(true)
    try {
      const response = await apiFetch('/api/v1/inventory/alerts')
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'دریافت هشدارهای انبار ناموفق بود.')
      setAlertReport(body as AlertReport)
      setAlertsError('')
    } catch (err) {
      setAlertsError(err instanceof Error ? err.message : 'خطای دریافت هشدارها')
    } finally { setAlertsLoading(false) }
  }

  async function saveMinimum(productId: number, current: number) {
    const raw = minimumDrafts[productId] ?? String(current)
    const minimumQuantity = Number(raw)
    if (!Number.isFinite(minimumQuantity) || minimumQuantity < 0) {
      setError('حداقل موجودی باید صفر یا بیشتر باشد.')
      return
    }
    setError('')
    try {
      const response = await apiFetch(`/api/v1/inventory/${productId}/minimum`, {
        method: 'PUT', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ minimumQuantity }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ذخیره حداقل موجودی ناموفق بود.')
      setMinimumDrafts(previous => { const next = { ...previous }; delete next[productId]; return next })
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ذخیره حداقل موجودی')
    }
  }

  useEffect(() => {
    movementIdempotencyKey.current = null
  }, [movementProductId, movementType, movementQuantity, movementDescription, movementWarehouseId])

  async function saveMovement(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const quantity = Number(movementQuantity)
    if (!movementProductId || !Number.isFinite(quantity) || quantity <= 0) {
      setError('کالا و مقدار مثبت را وارد کنید.')
      return
    }
    setMovementSaving(true)
    setError('')
    if (!movementIdempotencyKey.current) {
      movementIdempotencyKey.current = typeof crypto !== 'undefined' && 'randomUUID' in crypto
        ? crypto.randomUUID()
        : `movement-${Date.now()}-${Math.random().toString(36).slice(2)}`
    }
    try {
      const response = await apiFetch('/api/v1/inventory/movements', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': movementIdempotencyKey.current },
        body: JSON.stringify({ productId: Number(movementProductId), type: movementType, quantity, description: movementDescription, warehouseId: movementWarehouseId ? Number(movementWarehouseId) : null, idempotencyKey: movementIdempotencyKey.current }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ثبت گردش انبار ناموفق بود.')
      movementIdempotencyKey.current = null
      setMovementQuantity('')
      setMovementDescription('')
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ثبت گردش')
    } finally { setMovementSaving(false) }
  }

  useEffect(() => {
    receiptIdempotencyKey.current = null
  }, [receiptProductId, receiptWarehouseId, receiptQuantity, receiptUnit, receiptBatchCode, receiptProductionDate, receiptExpiryDate, receiptUnitCost, receiptDescription])

  const receiptProduct = products.find(p => p.id === Number(receiptProductId))

  async function saveReceipt(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const quantity = Number(receiptQuantity)
    if (!receiptProductId || !Number.isFinite(quantity) || quantity <= 0) {
      setError('کالا و مقدار مثبت رسید را وارد کنید.')
      return
    }
    if (receiptProduct?.trackBatch && !receiptBatchCode.trim()) {
      setError('این کالا بچ‌محور است و کد بچ الزامی است.')
      return
    }
    if (receiptProduct?.trackExpiry && !receiptExpiryDate) {
      setError('این کالا تاریخ‌دار است و تاریخ انقضا در رسید الزامی است.')
      return
    }
    setReceiptSaving(true)
    setError('')
    if (!receiptIdempotencyKey.current) {
      receiptIdempotencyKey.current = typeof crypto !== 'undefined' && 'randomUUID' in crypto
        ? crypto.randomUUID()
        : `receipt-${Date.now()}-${Math.random().toString(36).slice(2)}`
    }
    try {
      const response = await apiFetch('/api/v1/inventory/receipts', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': receiptIdempotencyKey.current },
        body: JSON.stringify({
          productId: Number(receiptProductId),
          warehouseId: receiptWarehouseId ? Number(receiptWarehouseId) : null,
          quantity,
          unit: receiptUnit || null,
          batchCode: receiptProduct?.trackBatch ? receiptBatchCode.trim() : null,
          productionDate: receiptProductionDate || null,
          expiryDate: receiptProduct?.trackExpiry ? receiptExpiryDate : null,
          unitCost: receiptUnitCost ? Number(receiptUnitCost) : null,
          description: receiptDescription || null,
          idempotencyKey: receiptIdempotencyKey.current,
        }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ثبت رسید ناموفق بود.')
      receiptIdempotencyKey.current = null
      setReceiptQuantity('')
      setReceiptBatchCode('')
      setReceiptDescription('')
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ثبت رسید')
    } finally { setReceiptSaving(false) }
  }

  useEffect(() => {
    reservationIdempotencyKey.current = null
  }, [reservationProductId, reservationWarehouseId, reservationQuantity, reservationUnit, reservationReference])

  const reservationProduct = products.find(p => p.id === Number(reservationProductId))
  const newIdempotencyKey = (prefix: string) =>
    typeof crypto !== 'undefined' && 'randomUUID' in crypto
      ? crypto.randomUUID()
      : `${prefix}-${Date.now()}-${Math.random().toString(36).slice(2)}`

  async function saveReservation(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const quantity = Number(reservationQuantity)
    if (!reservationProductId || !Number.isFinite(quantity) || quantity <= 0) {
      setError('کالا و مقدار مثبت رزرو را وارد کنید.')
      return
    }
    setReservationSaving(true)
    setError('')
    if (!reservationIdempotencyKey.current)
      reservationIdempotencyKey.current = newIdempotencyKey('reservation')
    try {
      const referenceId = reservationReference.trim() ? Number(reservationReference) : null
      const response = await apiFetch('/api/v1/inventory/reservations', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': reservationIdempotencyKey.current },
        body: JSON.stringify({
          warehouseId: reservationWarehouseId ? Number(reservationWarehouseId) : null,
          referenceType: referenceId !== null && Number.isFinite(referenceId) ? 'Order' : null,
          referenceId: referenceId !== null && Number.isFinite(referenceId) ? referenceId : null,
          items: [{ productId: Number(reservationProductId), quantity, unit: reservationUnit || null }],
          idempotencyKey: reservationIdempotencyKey.current,
        }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ثبت رزرو ناموفق بود.')
      reservationIdempotencyKey.current = null
      setReservationQuantity('')
      setReservationReference('')
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ثبت رزرو')
    } finally { setReservationSaving(false) }
  }

  async function reservationAction(reservation: Reservation, action: 'release' | 'consume') {
    const label = action === 'release' ? 'آزادسازی کامل رزرو' : 'مصرف کامل رزرو و ثبت خروج فروش'
    if (!window.confirm(`${label} شماره ${reservation.id} انجام شود؟`)) return
    setReservationActionId(reservation.id)
    setError('')
    const mapKey = `${reservation.id}-${action}`
    if (!reservationActionKeys.current[mapKey])
      reservationActionKeys.current[mapKey] = newIdempotencyKey(action)
    try {
      const response = await apiFetch(`/api/v1/inventory/reservations/${reservation.id}/${action}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': reservationActionKeys.current[mapKey] },
        body: JSON.stringify({ idempotencyKey: reservationActionKeys.current[mapKey] }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'عملیات رزرو ناموفق بود.')
      delete reservationActionKeys.current[mapKey]
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای عملیات رزرو')
    } finally { setReservationActionId(null) }
  }

  const reservationExpiryLabel = (reservation: Reservation) => {
    if (reservation.status !== 'Active' && reservation.status !== 'PartiallyConsumed')
      return '—'
    const hours = Math.round((new Date(reservation.expiresAt).getTime() - Date.now()) / 3600000)
    if (hours <= 0) return 'مهلت تمام شده'
    if (hours < 24) return `${money(hours)} ساعت مانده`
    return `${money(Math.round(hours / 24))} روز مانده`
  }


  // پیش‌نمایش تخصیص FEFO (فاز ۵): پیش از ثبت رزرو/خروج دستی نشان می‌دهد
  // کدام بچ‌ها برداشته می‌شوند؛ فقط خواندنی است و موجودی را تغییر نمی‌دهد.
  async function fetchFefoSuggestion(productId: string, warehouseId: string, quantity: string, unit: string) {
    const params = new URLSearchParams({ productId, quantity })
    if (warehouseId) params.set('warehouseId', warehouseId)
    if (unit) params.set('unit', unit)
    const response = await apiFetch(`/api/v1/inventory/fefo-suggestion?${params.toString()}`)
    const body = await response.json().catch(() => null)
    if (!response.ok) throw new Error(body?.error || 'دریافت پیشنهاد FEFO ناموفق بود.')
    return body as FefoSuggestion
  }

  useEffect(() => {
    const quantity = Number(reservationQuantity)
    if (!reservationProductId || !Number.isFinite(quantity) || quantity <= 0) {
      setReservationFefo(null); setReservationFefoError(''); setReservationFefoLoading(false)
      return
    }
    let cancelled = false
    setReservationFefoLoading(true)
    const timer = window.setTimeout(() => {
      fetchFefoSuggestion(reservationProductId, reservationWarehouseId, reservationQuantity, reservationUnit)
        .then(suggestion => { if (!cancelled) { setReservationFefo(suggestion); setReservationFefoError('') } })
        .catch((err: Error) => { if (!cancelled) { setReservationFefo(null); setReservationFefoError(err.message) } })
        .finally(() => { if (!cancelled) setReservationFefoLoading(false) })
    }, 400)
    return () => { cancelled = true; window.clearTimeout(timer) }
  }, [reservationProductId, reservationWarehouseId, reservationQuantity, reservationUnit])

  useEffect(() => {
    const quantity = Number(movementQuantity)
    const warehouse = warehouses.find(w => w.id === Number(movementWarehouseId))
    if (movementType !== 'out' || !movementProductId || !Number.isFinite(quantity) || quantity <= 0
      || (movementWarehouseId && warehouse?.type !== 'Main')) {
      setMovementFefo(null); setMovementFefoError(''); setMovementFefoLoading(false)
      return
    }
    let cancelled = false
    setMovementFefoLoading(true)
    const timer = window.setTimeout(() => {
      fetchFefoSuggestion(movementProductId, movementWarehouseId, movementQuantity, '')
        .then(suggestion => { if (!cancelled) { setMovementFefo(suggestion); setMovementFefoError('') } })
        .catch((err: Error) => { if (!cancelled) { setMovementFefo(null); setMovementFefoError(err.message) } })
        .finally(() => { if (!cancelled) setMovementFefoLoading(false) })
    }, 400)
    return () => { cancelled = true; window.clearTimeout(timer) }
  }, [movementProductId, movementWarehouseId, movementType, movementQuantity, warehouses])

  const fefoPreview = (suggestion: FefoSuggestion | null, loading: boolean, error: string) => {
    if (loading) return <div className="fefo-preview">در حال محاسبه پیشنهاد FEFO…</div>
    if (error) return <div className="fefo-preview fefo-preview-error">{error}</div>
    if (!suggestion) return null
    return (
      <div className="fefo-preview">
        <strong>پیشنهاد تخصیص FEFO از {suggestion.warehouseName}</strong>
        <span>قابل فروش: {money(suggestion.availableQuantity)} {suggestion.baseUnit} — تخصیص پیشنهادی: {money(suggestion.allocatedQuantity)} {suggestion.baseUnit}</span>
        {suggestion.lines.length === 0
          ? <span>موجودی قابل فروشی برای تخصیص نیست.</span>
          : suggestion.lines.map(line => (
            <span key={line.stockBatchId}>
              بچ {line.isLegacyBatch ? 'قدیمی' : line.batchCode}
              {line.expiryDate ? ` (انقضا ${new Date(line.expiryDate).toLocaleDateString('fa-IR')}${line.daysToExpiry !== null && line.daysToExpiry !== undefined ? `، ${money(line.daysToExpiry)} روز مانده` : ''})` : ' (بدون تاریخ انقضا)'}
              : {money(line.suggestedQuantity)} {suggestion.baseUnit}
              {line.reservedQuantity > 0 ? ` — رزروشده این بچ: ${money(line.reservedQuantity)}` : ''}
            </span>
          ))}
        {!suggestion.isFullyCovered && (
          <span className="fefo-shortfall">کمبود: {money(suggestion.shortfallQuantity)} {suggestion.baseUnit} از مقدار درخواستی قابل تأمین نیست و ثبت با این مقدار رد می‌شود.</span>
        )}
      </div>
    )
  }

  // رفتن از هشدار به نمای مربوط: فیلتر و برجسته‌سازی ردیف و اسکرول به بخش.
  function openAlertTarget(alert: InventoryAlert) {
    let sectionId = 'batch-inventory'
    if (alert.type === 'NearExpiry' || alert.type === 'ExpiredPending') {
      if (alert.warehouseId) setWarehouseFilter(String(alert.warehouseId))
      setOnlyExpiryBalances(true)
      setHighlight({ balanceKey: `${alert.warehouseId}:${alert.productId}:${alert.stockBatchId}` })
      sectionId = 'batch-inventory'
    } else if (alert.type === 'LowAvailableStock') {
      setInventorySearch(alert.productCode || '')
      setOnlyLowStock(true)
      setHighlight({ productId: alert.productId ?? undefined })
      sectionId = 'inventory-status'
    } else if (alert.type === 'ReservationExpiring') {
      setHighlight({ reservationId: alert.reservationId ?? undefined })
      sectionId = 'reservations'
    } else if (alert.type === 'StaleTransfer') {
      setHighlight({ transferId: alert.transferId ?? undefined })
      sectionId = 'transfers'
    }
    window.setTimeout(() => {
      document.getElementById(sectionId)?.scrollIntoView({ behavior: 'smooth', block: 'start' })
    }, 60)
  }

  const alertTypeLabels: Record<string, string> = {
    NearExpiry: 'نزدیک انقضا',
    ExpiredPending: 'منقضی تعیین‌تکلیف‌نشده',
    LowAvailableStock: 'کمبود موجودی قابل فروش',
    ReservationExpiring: 'رزرو در آستانه انقضا',
    StaleTransfer: 'انتقال در راه طولانی',
  }
  const visibleAlerts = (alertReport?.alerts ?? [])
    .filter(alert => !alertTypeFilter || alert.type === alertTypeFilter)
  const nearExpiryAlertDays = alertReport?.thresholds.nearExpiryDays ?? 30

  // انتقال بین انبارها (فاز ۴): پیش‌نویس، ارسال به انبار در راه، رسید جزئی، لغو.
  useEffect(() => {
    transferCreateKey.current = null
  }, [transferProductId, transferFromWarehouseId, transferToWarehouseId, transferQuantity, transferUnit, transferBatchId, transferReason])

  const transferProduct = products.find(p => p.id === Number(transferProductId))
  const transferDestination = warehouses.find(w => w.id === Number(transferToWarehouseId))
  const transferSourceBalances = balances.filter(b =>
    b.productId === Number(transferProductId) && b.quantity > 0
    && (transferFromWarehouseId
      ? b.warehouseId === Number(transferFromWarehouseId)
      : b.warehouseType === 'Main'))

  async function createTransfer(shipImmediately: boolean) {
    const quantity = Number(transferQuantity)
    if (!transferProductId || !transferToWarehouseId || !Number.isFinite(quantity) || quantity <= 0) {
      setError('کالا، انبار مقصد و مقدار مثبت انتقال را وارد کنید.')
      return
    }
    if (transferDestination?.type === 'Quarantine' && !transferReason.trim()) {
      setError('وقتی مقصد انتقال قرنطینه است، ذکر دلیل قرنطینه الزامی است.')
      return
    }
    setTransferSaving(true)
    setError('')
    if (!transferCreateKey.current)
      transferCreateKey.current = newIdempotencyKey('transfer')
    try {
      const response = await apiFetch('/api/v1/inventory/transfers', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': transferCreateKey.current },
        body: JSON.stringify({
          fromWarehouseId: transferFromWarehouseId ? Number(transferFromWarehouseId) : null,
          toWarehouseId: Number(transferToWarehouseId),
          reason: transferReason.trim() || null,
          items: [{
            productId: Number(transferProductId), quantity,
            unit: transferUnit || null,
            stockBatchId: transferBatchId ? Number(transferBatchId) : null,
          }],
          idempotencyKey: transferCreateKey.current,
        }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ثبت انتقال ناموفق بود.')
      transferCreateKey.current = null
      setTransferQuantity('')
      setTransferReason('')
      setTransferBatchId('')
      if (shipImmediately && body?.id) {
        const mapKey = `${body.id}-ship`
        if (!transferActionKeys.current[mapKey])
          transferActionKeys.current[mapKey] = newIdempotencyKey('ship')
        const shipResponse = await apiFetch(`/api/v1/inventory/transfers/${body.id}/ship`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json', 'Idempotency-Key': transferActionKeys.current[mapKey] },
          body: JSON.stringify({ idempotencyKey: transferActionKeys.current[mapKey] }),
        })
        const shipBody = await shipResponse.json().catch(() => null)
        if (!shipResponse.ok) throw new Error(shipBody?.error || 'انتقال ثبت شد ولی ارسال آن ناموفق بود؛ از فهرست انتقال‌ها ارسال کنید.')
        delete transferActionKeys.current[mapKey]
      }
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ثبت انتقال')
      await loadInventory().catch(() => undefined)
    } finally { setTransferSaving(false) }
  }

  async function transferAction(transfer: Transfer, action: 'ship' | 'cancel') {
    let reason: string | null = null
    if (action === 'ship') {
      if (!window.confirm(`انتقال شماره ${transfer.id} به انبار در راه ارسال شود؟ موجودی مبدأ کم و در انبار در راه دیده می‌شود.`)) return
    } else {
      const answer = window.prompt(`لغو انتقال شماره ${transfer.id}؛ دلیل لغو (اختیاری):`, '')
      if (answer === null) return
      reason = answer.trim() || null
    }
    setTransferActionId(transfer.id)
    setError('')
    const mapKey = `${transfer.id}-${action}`
    if (!transferActionKeys.current[mapKey])
      transferActionKeys.current[mapKey] = newIdempotencyKey(action)
    try {
      const response = await apiFetch(`/api/v1/inventory/transfers/${transfer.id}/${action}`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': transferActionKeys.current[mapKey] },
        body: JSON.stringify({ idempotencyKey: transferActionKeys.current[mapKey], reason }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'عملیات انتقال ناموفق بود.')
      delete transferActionKeys.current[mapKey]
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای عملیات انتقال')
    } finally { setTransferActionId(null) }
  }

  async function receiveTransfer(transfer: Transfer) {
    const lines = transfer.lines
      .filter(l => l.remainingQuantity > 0)
      .map(l => {
        const draft = receiveDrafts[l.id]
        return {
          lineId: l.id,
          quantity: draft ? Number(draft.quantity || 0) : l.remainingQuantity,
          shortageQuantity: draft ? Number(draft.shortage || 0) : 0,
        }
      })
      .filter(l => l.quantity > 0 || l.shortageQuantity > 0)
    if (lines.length === 0 || lines.some(l => !Number.isFinite(l.quantity) || !Number.isFinite(l.shortageQuantity))) {
      setError('مقدار دریافتی یا کسری دست‌کم یک خط انتقال را وارد کنید.')
      return
    }
    const hasShortage = lines.some(l => l.shortageQuantity > 0)
    const reason = (shortageReasons[transfer.id] || '').trim()
    if (hasShortage && !reason) {
      setError('ثبت کسری انتقال نیازمند ذکر دلیل است.')
      return
    }
    if (!window.confirm(`رسید انتقال شماره ${transfer.id} ثبت شود؟${hasShortage ? ' کسری با سند تعدیل جدا ثبت می‌شود.' : ''}`)) return
    setTransferActionId(transfer.id)
    setError('')
    const mapKey = `${transfer.id}-receive`
    if (!transferActionKeys.current[mapKey])
      transferActionKeys.current[mapKey] = newIdempotencyKey('receive')
    try {
      const response = await apiFetch(`/api/v1/inventory/transfers/${transfer.id}/receive`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': transferActionKeys.current[mapKey] },
        body: JSON.stringify({
          lines, reason: reason || null,
          idempotencyKey: transferActionKeys.current[mapKey],
        }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ثبت رسید انتقال ناموفق بود.')
      delete transferActionKeys.current[mapKey]
      setReceiveDrafts(previous => {
        const next = { ...previous }
        transfer.lines.forEach(l => delete next[l.id])
        return next
      })
      setShortageReasons(previous => { const next = { ...previous }; delete next[transfer.id]; return next })
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای رسید انتقال')
    } finally { setTransferActionId(null) }
  }

  async function saveWarehouse(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!warehouseCode.trim() || !warehouseName.trim()) {
      setError('کد و نام انبار را وارد کنید.')
      return
    }
    setWarehouseSaving(true)
    setError('')
    try {
      const response = await apiFetch('/api/v1/warehouses', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ code: warehouseCode.trim(), name: warehouseName.trim(), type: warehouseType, isActive: true }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ساخت انبار ناموفق بود.')
      setWarehouseCode('')
      setWarehouseName('')
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ساخت انبار')
    } finally { setWarehouseSaving(false) }
  }

  // قرنطینه و سند حذف (فاز ۴)
  useEffect(() => {
    returnIdempotencyKey.current = null
  }, [returnProductId, returnQuantity, returnUnit, returnBatchId, returnBatchCode, returnExpiryDate, returnReason, returnReference])

  const returnProduct = products.find(p => p.id === Number(returnProductId))
  const quarantineBalances = balances.filter(b => b.warehouseType === 'Quarantine' && b.quantity > 0)
  const balanceKeyOf = (b: Balance) => `${b.warehouseId}:${b.productId}:${b.stockBatchId}`
  const releaseBalance = quarantineBalances.find(b => balanceKeyOf(b) === releaseBalanceKey)
  const writeOffBalances = balances.filter(b => b.quantity > 0 && b.warehouseType !== 'Transit'
    && (!writeOffWarehouseId || b.warehouseId === Number(writeOffWarehouseId)))
  const writeOffBalance = writeOffBalances.find(b => balanceKeyOf(b) === writeOffBalanceKey)

  async function saveQuarantineReturn(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const quantity = Number(returnQuantity)
    if (!returnProductId || !Number.isFinite(quantity) || quantity <= 0) {
      setError('کالا و مقدار مثبت مرجوعی را وارد کنید.')
      return
    }
    if (!returnReason.trim()) {
      setError('ورود به قرنطینه نیازمند ذکر دلیل است.')
      return
    }
    if (returnProduct?.trackBatch && !returnBatchId && !returnBatchCode.trim()) {
      setError('بچ اصلی یا کد بچ مرجوعی را مشخص کنید.')
      return
    }
    if (returnProduct?.trackExpiry && !returnBatchId && !returnExpiryDate) {
      setError('تاریخ انقضای اعلامی مرجوعی الزامی است.')
      return
    }
    setReturnSaving(true)
    setError('')
    if (!returnIdempotencyKey.current)
      returnIdempotencyKey.current = newIdempotencyKey('quarantine-return')
    try {
      const referenceId = returnReference.trim() ? Number(returnReference) : null
      const response = await apiFetch('/api/v1/inventory/quarantine/returns', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': returnIdempotencyKey.current },
        body: JSON.stringify({
          productId: Number(returnProductId), quantity,
          unit: returnUnit || null,
          stockBatchId: returnBatchId ? Number(returnBatchId) : null,
          batchCode: returnBatchId ? null : returnBatchCode.trim() || null,
          expiryDate: returnBatchId ? null : returnExpiryDate || null,
          reason: returnReason.trim(),
          referenceType: referenceId !== null && Number.isFinite(referenceId) ? 'Order' : 'CustomerReturn',
          referenceId: referenceId !== null && Number.isFinite(referenceId) ? referenceId : null,
          idempotencyKey: returnIdempotencyKey.current,
        }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ثبت ورود به قرنطینه ناموفق بود.')
      returnIdempotencyKey.current = null
      setReturnQuantity('')
      setReturnReason('')
      setReturnReference('')
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ورود به قرنطینه')
    } finally { setReturnSaving(false) }
  }

  useEffect(() => {
    releaseIdempotencyKey.current = null
  }, [releaseBalanceKey, releaseQuantity, releaseReason])

  async function saveRelease(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const quantity = Number(releaseQuantity)
    if (!releaseBalance || !Number.isFinite(quantity) || quantity <= 0) {
      setError('قلم قرنطینه و مقدار مثبت برگشت را انتخاب کنید.')
      return
    }
    if (!releaseReason.trim()) {
      setError('برگشت از قرنطینه نیازمند ذکر نتیجه بررسی و دلیل است.')
      return
    }
    if (!window.confirm(`برگشت ${money(quantity)} ${releaseBalance.unit} از قرنطینه به انبار اصلی ثبت شود؟`)) return
    setReleaseSaving(true)
    setError('')
    if (!releaseIdempotencyKey.current)
      releaseIdempotencyKey.current = newIdempotencyKey('quarantine-release')
    try {
      const response = await apiFetch('/api/v1/inventory/quarantine/release', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': releaseIdempotencyKey.current },
        body: JSON.stringify({
          productId: releaseBalance.productId,
          warehouseId: releaseBalance.warehouseId,
          stockBatchId: releaseBalance.stockBatchId,
          quantity, reason: releaseReason.trim(),
          idempotencyKey: releaseIdempotencyKey.current,
        }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'برگشت از قرنطینه ناموفق بود.')
      releaseIdempotencyKey.current = null
      setReleaseQuantity('')
      setReleaseReason('')
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای برگشت از قرنطینه')
    } finally { setReleaseSaving(false) }
  }

  useEffect(() => {
    writeOffIdempotencyKey.current = null
  }, [writeOffWarehouseId, writeOffBalanceKey, writeOffKind, writeOffQuantity, writeOffReason])

  async function saveWriteOff(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const quantity = Number(writeOffQuantity)
    if (!writeOffBalance || !Number.isFinite(quantity) || quantity <= 0) {
      setError('قلم موجودی و مقدار مثبت سند حذف را انتخاب کنید.')
      return
    }
    if (!writeOffReason.trim()) {
      setError('سند حذف نیازمند ذکر دلیل است.')
      return
    }
    if (!window.confirm(`سند حذف ${writeOffKind === 'Expiry' ? 'انقضا' : 'آسیب'} برای ${money(quantity)} ${writeOffBalance.unit} ثبت شود؟ این موجودی از انبار خارج می‌شود.`)) return
    setWriteOffSaving(true)
    setError('')
    if (!writeOffIdempotencyKey.current)
      writeOffIdempotencyKey.current = newIdempotencyKey('write-off')
    try {
      const response = await apiFetch('/api/v1/inventory/write-offs', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': writeOffIdempotencyKey.current },
        body: JSON.stringify({
          productId: writeOffBalance.productId,
          warehouseId: writeOffBalance.warehouseId,
          stockBatchId: writeOffBalance.stockBatchId,
          quantity, kind: writeOffKind, reason: writeOffReason.trim(),
          idempotencyKey: writeOffIdempotencyKey.current,
        }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ثبت سند حذف ناموفق بود.')
      writeOffIdempotencyKey.current = null
      setWriteOffQuantity('')
      setWriteOffReason('')
      await loadInventory()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای سند حذف')
    } finally { setWriteOffSaving(false) }
  }

  const movementTypeLabel = (movementType?: string) => ({
    PurchaseReceipt: 'رسید خرید', PurchaseReturn: 'برگشت به تأمین‌کننده', SalesIssue: 'خروج فروش',
    TransferOut: 'خروج انتقال', TransferIn: 'ورود انتقال',
    ReturnToQuarantine: 'ورود به قرنطینه', ReturnToStock: 'برگشت به انبار اصلی',
    AdjustmentIn: 'تعدیل ورود', AdjustmentOut: 'تعدیل خروج/کسری',
    ExpiryWriteOff: 'حذف انقضا', DamageWriteOff: 'حذف آسیب',
    OpeningBalance: 'موجودی اول دوره',
  } as Record<string, string>)[movementType || ''] || movementType || '—'

  // بازیابی نشست از کوکی refresh هنگام بارگذاری صفحه؛ توکن دسترسی فقط در
  // حافظه است و با هر بارگذاری از همین مسیر تازه می‌شود.
  useEffect(() => {
    let cancelled = false
    refreshSession().then(ok => {
      if (cancelled) return
      setAuthUser(ok ? getCurrentUser() : null)
      setAuthChecked(true)
    })
    return () => { cancelled = true }
  }, [])

  // رویدادهای نشست: پایان نشست -> صفحه ورود؛ تغییر رمز اجباری -> صفحه
  // تغییر رمز؛ 403 عملیات -> پیام فارسی (toast).
  useEffect(() => onAuthEvent(event => {
    if (event.type === 'session-expired') {
      setAuthUser(null)
      setToast('نشست شما تمام شده است؛ دوباره وارد شوید.')
    } else if (event.type === 'password-change-required') {
      setAuthUser(event.user)
    } else if (event.type === 'forbidden') {
      setToast(event.message)
    }
  }), [])

  useEffect(() => {
    if (!toast) return
    const timer = window.setTimeout(() => setToast(''), 6000)
    return () => window.clearTimeout(timer)
  }, [toast])

  // پس از ورود، صفحه‌ی پیش‌فرض بر اساس دسترسی کاربر انتخاب و داده‌اش
  // بارگذاری می‌شود؛ راننده مستقیم به سفارش‌ها می‌رود، نه کالاها.
  const authUserId = authUser?.id
  const mustChange = authUser?.mustChangePassword ?? false
  useEffect(() => {
    if (!authUserId || mustChange) return
    const user = getCurrentUser()
    if (!user) return
    const has = (code: string) => user.permissions.includes(code)
    setLoading(true); setError('')
    if (has('distribution.my-trips.view') && !has('distribution.trips.view')) {
      // راننده مستقیم به «سفرهای من» می‌رود (فاز B توزیع).
      setActivePage('my-trips')
      setLoading(false)
    } else if (has('finance.dashboard.view')) {
      // مدیر/مشاهده‌گر مالی مستقیم به داشبورد مدیریتی می‌رود (فاز C).
      setActivePage('dashboard')
      setLoading(false)
    } else if (has('purchase-orders.view') && !has('orders.view')) {
      // نقش‌های خرید مستقیم به صفحه‌ی خرید می‌روند.
      setActivePage('purchasing')
      setLoading(false)
    } else if (has('products.view')) {
      setActivePage('products')
      loadProducts().catch((err: Error) => setError(err.message))
        .finally(() => setLoading(false))
    } else if (has('orders.view')) {
      setActivePage('orders')
      loadOrders().catch((err: Error) => setError(err.message))
        .finally(() => setLoading(false))
    } else if (has('inventory.view')) {
      setActivePage('inventory')
      loadInventory().catch((err: Error) => setError(err.message))
        .finally(() => setLoading(false))
    } else if (has('customers.view')) {
      setActivePage('customers')
      loadCustomers().catch((err: Error) => setError(err.message))
        .finally(() => setLoading(false))
    } else if (has('invoices.view')) {
      setActivePage('finance')
      loadFinance().catch((err: Error) => setError(err.message))
        .finally(() => setLoading(false))
    } else {
      setActivePage('admin')
      setLoading(false)
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [authUserId, mustChange])

  async function handleLogout() {
    await apiLogout()
    setAuthUser(null)
    setToast('از سامانه خارج شدید.')
  }

  const filteredProducts = useMemo(() => {
    const term = search.trim().toLocaleLowerCase()
    if (!term) return products
    return products.filter((product) =>
      [product.name, product.code, product.category]
        .join(' ')
        .toLocaleLowerCase()
        .includes(term),
    )
  }, [products, search])

  const visibleInventory = inventory.filter(row => {
    const term = inventorySearch.trim().toLocaleLowerCase()
    const matchesSearch = !term || `${row.code} ${row.name} ${row.category}`.toLocaleLowerCase().includes(term)
    return matchesSearch && (!onlyLowStock || row.isLowStock)
  }).sort((a, b) => inventorySort === 'quantity' ? a.quantity - b.quantity : a.name.localeCompare(b.name, 'fa'))
  const visibleMovements = movements.filter(m => movementFilter === 'all' || m.type === movementFilter)

  const activeCount = products.filter((product) => product.isActive).length
  const categoriesCount = new Set(
    products.map((product) => product.category).filter(Boolean),
  ).size

  function openCreate() {
    setEditingId(null)
    setForm(emptyForm)
    setError('')
    setModalOpen(true)
  }

  function openEdit(product: Product) {
    setEditingId(product.id)
    setForm({
      code: product.code,
      name: product.name,
      category: product.category || '',
      unit: product.unit || 'عدد',
      price: product.price,
      isActive: product.isActive,
      trackBatch: product.trackBatch ?? true,
      trackExpiry: product.trackExpiry ?? true,
      shelfLifeDays: product.shelfLifeDays ? String(product.shelfLifeDays) : '',
      weightKgPerUnit: product.weightKgPerUnit ? String(product.weightKgPerUnit) : '',
      volumeM3PerUnit: product.volumeM3PerUnit ? String(product.volumeM3PerUnit) : '',
      requiresRefrigeration: product.requiresRefrigeration ?? false,
      conversionUnit: product.unitConversions?.[0]?.unitName ?? '',
      conversionFactor: product.unitConversions?.[0] ? String(product.unitConversions[0].factorToBase) : '',
    })
    setError('')
    setModalOpen(true)
  }

  async function saveProduct(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setSaving(true)
    setError('')

    try {
      const response = await apiFetch(
        editingId ? `/api/v1/products/${editingId}` : '/api/v1/products',
        {
          method: editingId ? 'PUT' : 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            code: form.code, name: form.name, category: form.category, unit: form.unit,
            price: Number(form.price), isActive: form.isActive,
            trackBatch: form.trackBatch, trackExpiry: form.trackBatch && form.trackExpiry,
            shelfLifeDays: form.shelfLifeDays ? Number(form.shelfLifeDays) : null,
            weightKgPerUnit: form.weightKgPerUnit ? Number(form.weightKgPerUnit) : null,
            volumeM3PerUnit: form.volumeM3PerUnit ? Number(form.volumeM3PerUnit) : null,
            requiresRefrigeration: form.requiresRefrigeration,
            unitConversions: form.conversionUnit.trim() && Number(form.conversionFactor) > 0
              ? [{ unitName: form.conversionUnit.trim(), factorToBase: Number(form.conversionFactor), isDefaultForPurchase: true, isDefaultForSale: false }]
              : [],
          }),
        },
      )

      if (!response.ok) {
        const body = await response.json().catch(() => null)
        throw new Error(body?.error || 'ذخیره کالا انجام نشد. اطلاعات را بررسی کنید.')
      }

      await loadProducts()
      setModalOpen(false)
      setForm(emptyForm)
      setEditingId(null)
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای نامشخص')
    } finally {
      setSaving(false)
    }
  }

  async function deleteProduct(product: Product) {
    if (!window.confirm(`کالای «${product.name}» حذف شود؟`)) return

    try {
      const response = await apiFetch(`/api/v1/products/${product.id}`, {
        method: 'DELETE',
      })
      if (!response.ok) {
        const body = await response.json().catch(() => null)
        throw new Error(body?.error || 'حذف کالا انجام نشد.')
      }
      await loadProducts()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای حذف کالا')
    }
  }


  // ---- مشتری و لیست قیمت (فاز A) ----
  async function loadCustomers() {
    const params = new URLSearchParams({ pageSize: '500' })
    if (customerSearch.trim()) params.set('search', customerSearch.trim())
    if (customerActiveFilter) params.set('isActive', customerActiveFilter)
    const [customerResponse, priceListResponse] = await Promise.all([
      apiFetch(`/api/v1/customers?${params.toString()}`),
      apiFetch('/api/v1/price-lists'),
    ])
    const customerBody = await customerResponse.json().catch(() => null)
    if (!customerResponse.ok) throw new Error(customerBody?.error || 'دریافت فهرست مشتریان ناموفق بود.')
    const priceListBody = await priceListResponse.json().catch(() => null)
    if (!priceListResponse.ok) throw new Error(priceListBody?.error || 'دریافت لیست‌های قیمت ناموفق بود.')
    setCustomers(customerBody.items as Customer[])
    const lists = priceListBody.items as PriceList[]
    setPriceLists(lists)
    setApiConnected(true)
    const selected = selectedPriceListId && lists.some(l => l.id === Number(selectedPriceListId))
      ? selectedPriceListId
      : lists.length > 0 ? String(lists[0].id) : ''
    setSelectedPriceListId(selected)
    if (selected) await loadPriceItems(Number(selected))
    else setPriceItems([])
  }

  async function loadPriceItems(priceListId: number) {
    const response = await apiFetch(`/api/v1/price-lists/${priceListId}/items`)
    const body = await response.json().catch(() => null)
    if (!response.ok) throw new Error(body?.error || 'دریافت ردیف‌های قیمت ناموفق بود.')
    setPriceItems(body as PriceListItem[])
  }

  function openCreateCustomer() {
    setEditingCustomerId(null)
    setCustomerForm(emptyCustomerForm)
    customerCreateKey.current = null
    setError('')
    setCustomerModalOpen(true)
  }

  function openEditCustomer(customer: Customer) {
    setEditingCustomerId(customer.id)
    setCustomerForm({
      code: customer.code, name: customer.name, type: customer.type,
      contactName: customer.contactName || '', phone: customer.phone || '',
      city: customer.city || '', address: customer.address || '',
      taxId: customer.taxId || '', creditLimit: String(customer.creditLimit),
      paymentTermsDays: String(customer.paymentTermsDays),
      priceListId: customer.priceListId ? String(customer.priceListId) : '',
      isActive: customer.isActive,
    })
    setError('')
    setCustomerModalOpen(true)
  }

  async function saveCustomer(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const creditLimit = Number(customerForm.creditLimit)
    const paymentTermsDays = Number(customerForm.paymentTermsDays)
    if (!Number.isFinite(creditLimit) || creditLimit < 0) {
      setError('سقف اعتبار باید صفر یا بیشتر باشد؛ صفر یعنی فروش نقدی.')
      return
    }
    if (!Number.isInteger(paymentTermsDays) || paymentTermsDays < 0 || paymentTermsDays > 365) {
      setError('مهلت پرداخت باید عدد صحیح بین ۰ تا ۳۶۵ روز باشد.')
      return
    }
    setCustomerSaving(true)
    setError('')
    if (!editingCustomerId && !customerCreateKey.current)
      customerCreateKey.current = newIdempotencyKey('customer')
    try {
      const response = await apiFetch(
        editingCustomerId ? `/api/v1/customers/${editingCustomerId}` : '/api/v1/customers',
        {
          method: editingCustomerId ? 'PUT' : 'POST',
          headers: {
            'Content-Type': 'application/json',
            ...(editingCustomerId ? {} : { 'Idempotency-Key': customerCreateKey.current! }),
          },
          body: JSON.stringify({
            code: customerForm.code, name: customerForm.name, type: customerForm.type,
            contactName: customerForm.contactName || null, phone: customerForm.phone || null,
            city: customerForm.city || null, address: customerForm.address || null,
            taxId: customerForm.taxId || null, creditLimit, paymentTermsDays,
            priceListId: customerForm.priceListId ? Number(customerForm.priceListId) : null,
            isActive: customerForm.isActive,
            idempotencyKey: editingCustomerId ? null : customerCreateKey.current,
          }),
        },
      )
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ذخیره مشتری انجام نشد. اطلاعات را بررسی کنید.')
      customerCreateKey.current = null
      setCustomerModalOpen(false)
      setEditingCustomerId(null)
      await loadCustomers()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ذخیره مشتری')
    } finally { setCustomerSaving(false) }
  }

  async function toggleCustomerActive(customer: Customer) {
    const action = customer.isActive ? 'deactivate' : 'activate'
    const label = customer.isActive ? 'غیرفعال' : 'فعال'
    if (!window.confirm(`مشتری «${customer.name}» ${label} شود؟${customer.isActive ? ' مشتری غیرفعال سفارش تازه نمی‌گیرد.' : ''}`)) return
    setError('')
    try {
      const response = await apiFetch(`/api/v1/customers/${customer.id}/${action}`, { method: 'POST' })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || `${label}‌کردن مشتری انجام نشد.`)
      await loadCustomers()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای تغییر وضعیت مشتری')
    }
  }

  async function deleteCustomer(customer: Customer) {
    if (!window.confirm(`مشتری «${customer.name}» حذف شود؟ مشتری دارای سابقه سفارش/فاکتور حذف نمی‌شود و باید غیرفعال شود.`)) return
    setError('')
    try {
      const response = await apiFetch(`/api/v1/customers/${customer.id}`, { method: 'DELETE' })
      if (!response.ok) {
        const body = await response.json().catch(() => null)
        throw new Error(body?.error || 'حذف مشتری انجام نشد.')
      }
      await loadCustomers()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای حذف مشتری')
    }
  }

  function openCreatePriceList() {
    setEditingPriceListId(null)
    setPriceListForm(emptyPriceListForm)
    priceListCreateKey.current = null
    setError('')
    setPriceListModalOpen(true)
  }

  function openEditPriceList(list: PriceList) {
    setEditingPriceListId(list.id)
    setPriceListForm({
      code: list.code, name: list.name, description: list.description || '',
      isActive: list.isActive, isDefault: list.isDefault,
    })
    setError('')
    setPriceListModalOpen(true)
  }

  async function savePriceList(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setPriceListSaving(true)
    setError('')
    if (!editingPriceListId && !priceListCreateKey.current)
      priceListCreateKey.current = newIdempotencyKey('price-list')
    try {
      const response = await apiFetch(
        editingPriceListId ? `/api/v1/price-lists/${editingPriceListId}` : '/api/v1/price-lists',
        {
          method: editingPriceListId ? 'PUT' : 'POST',
          headers: {
            'Content-Type': 'application/json',
            ...(editingPriceListId ? {} : { 'Idempotency-Key': priceListCreateKey.current! }),
          },
          body: JSON.stringify({
            code: priceListForm.code, name: priceListForm.name,
            description: priceListForm.description || null,
            isActive: priceListForm.isActive, isDefault: priceListForm.isDefault,
            idempotencyKey: editingPriceListId ? null : priceListCreateKey.current,
          }),
        },
      )
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ذخیره لیست قیمت انجام نشد.')
      priceListCreateKey.current = null
      setPriceListModalOpen(false)
      setEditingPriceListId(null)
      await loadCustomers()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ذخیره لیست قیمت')
    } finally { setPriceListSaving(false) }
  }

  async function deletePriceList(list: PriceList) {
    if (!window.confirm(`لیست قیمت «${list.name}» و ردیف‌هایش حذف شود؟ لیست منتسب به مشتری حذف نمی‌شود و باید غیرفعال شود.`)) return
    setError('')
    try {
      const response = await apiFetch(`/api/v1/price-lists/${list.id}`, { method: 'DELETE' })
      if (!response.ok) {
        const body = await response.json().catch(() => null)
        throw new Error(body?.error || 'حذف لیست قیمت انجام نشد.')
      }
      if (selectedPriceListId === String(list.id)) setSelectedPriceListId('')
      await loadCustomers()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای حذف لیست قیمت')
    }
  }

  async function savePriceItem(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const unitPrice = Number(priceItemUnitPrice)
    if (!selectedPriceListId || !priceItemProductId || !Number.isFinite(unitPrice) || unitPrice < 0) {
      setError('لیست قیمت، کالا و قیمت واحد صفر یا بیشتر را وارد کنید.')
      return
    }
    setPriceItemSaving(true)
    setError('')
    try {
      const response = await apiFetch(`/api/v1/price-lists/${selectedPriceListId}/items`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          productId: Number(priceItemProductId), unitPrice,
          effectiveFrom: priceItemFrom || null, effectiveTo: priceItemTo || null,
        }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ثبت ردیف قیمت انجام نشد.')
      setPriceItemUnitPrice('')
      setPriceItemFrom('')
      setPriceItemTo('')
      await loadCustomers()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ثبت ردیف قیمت')
    } finally { setPriceItemSaving(false) }
  }

  async function deletePriceItem(item: PriceListItem) {
    if (!window.confirm(`ردیف قیمت «${item.productName || item.productCode}» از این لیست حذف شود؟ قیمت سفارش‌های قبلی عکس‌برداری شده و عوض نمی‌شود.`)) return
    setError('')
    try {
      const response = await apiFetch(`/api/v1/price-lists/${item.priceListId}/items/${item.id}`, { method: 'DELETE' })
      if (!response.ok) {
        const body = await response.json().catch(() => null)
        throw new Error(body?.error || 'حذف ردیف قیمت انجام نشد.')
      }
      await loadCustomers()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای حذف ردیف قیمت')
    }
  }

  const selectedPriceList = priceLists.find(l => l.id === Number(selectedPriceListId))
  const activeCustomersCount = customers.filter(c => c.isActive).length
  const totalCreditLimit = customers.reduce((sum, c) => sum + c.creditLimit, 0)


  // ---- سفارش فروش (فاز B) ----
  async function loadOrders() {
    const params = new URLSearchParams({ pageSize: '500' })
    if (orderSearch.trim()) params.set('search', orderSearch.trim())
    if (orderStatusFilter) params.set('status', orderStatusFilter)
    if (orderNeedsFilter) params.set('needsReReservation', 'true')
    const [orderResponse, customerResponse, productResponse, warehouseResponse, balanceResponse] = await Promise.all([
      apiFetch(`/api/v1/orders?${params.toString()}`),
      apiFetch('/api/v1/customers?pageSize=500'),
      apiFetch('/api/v1/products'),
      apiFetch('/api/v1/warehouses'),
      apiFetch('/api/v1/inventory/balances'),
    ])
    const orderBody = await orderResponse.json().catch(() => null)
    if (!orderResponse.ok) throw new Error(orderBody?.error || 'دریافت فهرست سفارش‌ها ناموفق بود.')
    const list = orderBody.items as SalesOrder[]
    setOrders(list)
    if (typeof orderBody.taxRatePercent === 'number') setSalesTaxRate(orderBody.taxRatePercent)
    if (typeof orderBody.maxDiscountPercent === 'number') setSalesMaxDiscount(orderBody.maxDiscountPercent)
    if (customerResponse.ok) setCustomers((await customerResponse.json()).items as Customer[])
    if (productResponse.ok) setProducts(await productResponse.json())
    if (warehouseResponse.ok) setWarehouses(await warehouseResponse.json())
    if (balanceResponse.ok) setBalances(await balanceResponse.json())
    setSelectedOrder(previous => previous
      ? list.find(o => o.id === previous.id) || previous : previous)
    setApiConnected(true)
  }

  const mainWarehouses = warehouses.filter(w => w.type === 'Main' && w.isActive)
  const orderCustomer = customers.find(c => c.id === Number(orderCustomerId))

  function availableFor(productId: number, warehouseId: number) {
    return balances
      .filter(b => b.productId === productId && b.warehouseId === warehouseId)
      .reduce((sum, b) => sum + Math.max(0, b.availableQuantity), 0)
  }

  // قیمت خودکار ردیف از تعیین سه‌لایه‌ی سرور (لیست مشتری/پیش‌فرض/قیمت پایه).
  async function refreshLinePrice(index: number, customerId: string, productId: string) {
    if (!customerId || !productId) return
    try {
      const response = await apiFetch(`/api/v1/customers/${customerId}/prices/${productId}`)
      const body = await response.json().catch(() => null)
      if (!response.ok || !body) return
      setOrderLinesForm(previous => previous.map((line, i) => i === index
        ? { ...line, priceHint: `${body.unitPrice}|${body.sourceLabel}` } : line))
    } catch { /* پیش‌نمایش قیمت اختیاری است؛ سرور هنگام ذخیره عکس‌برداری می‌کند */ }
  }

  function updateOrderLine(index: number, patch: Partial<OrderLineForm>) {
    setOrderLinesForm(previous => previous.map((line, i) => i === index ? { ...line, ...patch } : line))
    if (patch.productId !== undefined) {
      const product = products.find(p => p.id === Number(patch.productId))
      setOrderLinesForm(previous => previous.map((line, i) => i === index
        ? { ...line, unit: product?.unit || '', priceHint: '' } : line))
      void refreshLinePrice(index, orderCustomerId, patch.productId)
    }
  }

  function openCreateOrder() {
    setEditingOrderId(null)
    setOrderCustomerId(customers.find(c => c.isActive) ? String(customers.find(c => c.isActive)!.id) : '')
    setOrderWarehouseId(mainWarehouses.length > 0 ? String(mainWarehouses[0].id) : '')
    setOrderLinesForm([{ ...emptyOrderLineForm }])
    setOrderDiscountPercent('0'); setOrderDiscountAmount('0'); setOrderNotes('')
    orderCreateKey.current = null
    setError('')
    setOrderModalOpen(true)
  }

  function openEditOrder(order: SalesOrder) {
    setEditingOrderId(order.id)
    setOrderCustomerId(String(order.customerId))
    setOrderWarehouseId(String(order.warehouseId))
    setOrderLinesForm(order.lines.map(l => ({
      productId: String(l.productId), quantity: String(l.quantity), unit: l.unit,
      unitPrice: l.isPriceOverridden ? String(l.unitPrice) : '',
      priceHint: `${l.unitPrice}|${l.priceSourceLabel}`,
      discountPercent: String(l.discountPercent),
    })))
    setOrderDiscountPercent(String(order.orderDiscountPercent))
    setOrderDiscountAmount(String(order.orderDiscountAmount))
    setOrderNotes(order.notes || '')
    setError('')
    setOrderModalOpen(true)
  }

  // پیش‌نمایش زنده‌ی جمع‌ها با همان قاعده‌ی سرور؛ عدد نهایی را سرور محاسبه می‌کند.
  const orderPreview = (() => {
    let subtotal = 0, lineDiscount = 0
    for (const line of orderLinesForm) {
      const product = products.find(p => p.id === Number(line.productId))
      if (!product) continue
      const quantity = Number(line.quantity) || 0
      const factor = !line.unit || line.unit === product.unit ? 1
        : product.unitConversions?.find(c => c.unitName === line.unit)?.factorToBase || 1
      const hintPrice = line.priceHint ? Number(line.priceHint.split('|')[0]) : product.price
      const unitPrice = line.unitPrice === '' ? hintPrice : Number(line.unitPrice) || 0
      const lineSubtotal = quantity * factor * unitPrice
      subtotal += lineSubtotal
      lineDiscount += lineSubtotal * (Number(line.discountPercent) || 0) / 100
    }
    const afterLine = subtotal - lineDiscount
    const orderDiscount = Number(orderDiscountAmount) > 0
      ? Math.min(Number(orderDiscountAmount), afterLine)
      : afterLine * (Number(orderDiscountPercent) || 0) / 100
    const tax = (afterLine - orderDiscount) * salesTaxRate / 100
    return { subtotal, lineDiscount, orderDiscount, tax, total: afterLine - orderDiscount + tax }
  })()

  async function saveOrder(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!orderCustomerId) { setError('مشتری سفارش را انتخاب کنید.'); return }
    const lines = orderLinesForm.filter(l => l.productId)
    if (lines.length === 0 || lines.some(l => !(Number(l.quantity) > 0))) {
      setError('دست‌کم یک ردیف با کالا و مقدار مثبت وارد کنید.'); return
    }
    setOrderSaving(true); setError('')
    if (!editingOrderId && !orderCreateKey.current)
      orderCreateKey.current = newIdempotencyKey('order')
    try {
      const response = await apiFetch(
        editingOrderId ? `/api/v1/orders/${editingOrderId}` : '/api/v1/orders',
        {
          method: editingOrderId ? 'PUT' : 'POST',
          headers: {
            'Content-Type': 'application/json',
            ...(editingOrderId ? {} : { 'Idempotency-Key': orderCreateKey.current! }),
          },
          body: JSON.stringify({
            customerId: Number(orderCustomerId),
            warehouseId: orderWarehouseId ? Number(orderWarehouseId) : null,
            lines: lines.map(l => ({
              productId: Number(l.productId), quantity: Number(l.quantity),
              unit: l.unit || null,
              unitPrice: l.unitPrice === '' ? null : Number(l.unitPrice),
              discountPercent: Number(l.discountPercent) || 0,
            })),
            orderDiscountPercent: Number(orderDiscountPercent) || 0,
            orderDiscountAmount: Number(orderDiscountAmount) || 0,
            notes: orderNotes || null,
          }),
        })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ذخیره‌ی سفارش انجام نشد.')
      setOrderModalOpen(false)
      setSelectedOrder(body as SalesOrder)
      await loadOrders()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ذخیره‌ی سفارش')
    } finally { setOrderSaving(false) }
  }

  function orderActionKey(orderId: number, action: string) {
    const mapKey = `${orderId}-${action}`
    if (!orderActionKeys.current[mapKey])
      orderActionKeys.current[mapKey] = newIdempotencyKey(action)
    return orderActionKeys.current[mapKey]
  }

  async function confirmOrder(order: SalesOrder) {
    if (!window.confirm(`سفارش ${order.orderNumber} با جمع ${money(order.grandTotal)} تومان تأیید و موجودی آن رزرو شود؟`)) return
    setOrderActionId(order.id); setError('')
    const key = orderActionKey(order.id, 'confirm')
    const send = (extra: Record<string, unknown>) => apiFetch(`/api/v1/orders/${order.id}/confirm`, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json', 'Idempotency-Key': key },
      body: JSON.stringify(extra),
    })
    try {
      let response = await send({})
      let body = await response.json().catch(() => null)
      // سرور تأیید مدیر می‌خواهد: دلیل هر مورد گرفته و دوباره ارسال می‌شود.
      if (!response.ok && (body?.requiresCreditApproval || body?.requiresDiscountApproval)) {
        const extra: Record<string, unknown> = {}
        if (body.requiresCreditApproval) {
          const reason = window.prompt(`${body.error}\nدلیل تأیید مدیر برای عبور از سقف اعتبار:`)
          if (!reason) { setError(body.error); return }
          extra.creditApproved = true; extra.creditApprovalReason = reason
        }
        if (body.requiresDiscountApproval) {
          const reason = window.prompt(`تخفیف از سقف ${money(body.maxDiscountPercent ?? salesMaxDiscount)}٪ بیشتر است.\nدلیل تأیید مدیر برای تخفیف:`)
          if (!reason) { setError(body.error); return }
          extra.discountApproved = true; extra.discountApprovalReason = reason
        }
        // تأییدکننده از توکن کاربر واردشده گرفته می‌شود (فاز B)؛ نام
        // دستی پذیرفته نمی‌شود و تأییدکننده نمی‌تواند همان درخواست‌کننده باشد.
        response = await send(extra)
        body = await response.json().catch(() => null)
      }
      if (!response.ok) {
        if (body?.order) setSelectedOrder(body.order as SalesOrder)
        throw new Error(body?.error || 'تأیید سفارش انجام نشد.')
      }
      delete orderActionKeys.current[`${order.id}-confirm`]
      setSelectedOrder(body as SalesOrder)
      await loadOrders()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای تأیید سفارش')
      loadOrders().catch(() => undefined)
    } finally { setOrderActionId(null) }
  }

  async function cancelOrder(order: SalesOrder) {
    const reason = window.prompt(
      `دلیل لغو سفارش ${order.orderNumber} را وارد کنید${order.status === 'Reserved' ? '؛ رزرو موجودی آن آزاد می‌شود' : ''}:`)
    if (!reason) return
    setOrderActionId(order.id); setError('')
    try {
      const response = await apiFetch(`/api/v1/orders/${order.id}/cancel`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': orderActionKey(order.id, 'cancel') },
        body: JSON.stringify({ reason }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'لغو سفارش انجام نشد.')
      delete orderActionKeys.current[`${order.id}-cancel`]
      setSelectedOrder(body as SalesOrder)
      await loadOrders()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای لغو سفارش')
    } finally { setOrderActionId(null) }
  }

  async function reReserveOrder(order: SalesOrder) {
    if (!window.confirm(`برای سفارش ${order.orderNumber} رزرو موجودی تازه ثبت شود؟`)) return
    setOrderActionId(order.id); setError('')
    try {
      const response = await apiFetch(`/api/v1/orders/${order.id}/re-reserve`, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': orderActionKey(order.id, 're-reserve') },
        body: JSON.stringify({}),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) {
        if (body?.order) setSelectedOrder(body.order as SalesOrder)
        throw new Error(body?.error || 'رزرو مجدد انجام نشد.')
      }
      delete orderActionKeys.current[`${order.id}-re-reserve`]
      setSelectedOrder(body as SalesOrder)
      await loadOrders()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای رزرو مجدد')
      loadOrders().catch(() => undefined)
    } finally { setOrderActionId(null) }
  }


  // ---- فاز C: بارگیری، تحویل، مرجوعی، فاکتور و وصول ----

  async function loadOrderDocuments(orderId: number) {
    try {
      const [docsResponse, timelineResponse] = await Promise.all([
        apiFetch(`/api/v1/orders/${orderId}/documents`),
        apiFetch(`/api/v1/orders/${orderId}/timeline`),
      ])
      if (docsResponse.ok) setOrderDocuments(await docsResponse.json())
      if (timelineResponse.ok)
        setOrderTimeline((await timelineResponse.json()).events as TimelineEvent[])
    } catch { /* اسناد و خط زمانی مکمل جزئیات‌اند؛ خطای اصلی جدا نمایش داده می‌شود */ }
  }

  function selectOrder(order: SalesOrder) {
    setSelectedOrder(order)
    setOrderDocuments(null); setOrderTimeline([])
    void loadOrderDocuments(order.id)
  }

  // مقدار هر ردیف برای بارگیری/تحویل/مرجوعی از کاربر گرفته می‌شود؛
  // پیش‌فرض همه‌ی باقی‌مانده‌ی همان عملیات است و صفر یعنی این ردیف نه.
  function promptLineQuantities(
    order: SalesOrder, title: string,
    remainingOf: (line: OrderLine) => number,
  ): { orderLineId: number; quantity: number }[] | null {
    const lines: { orderLineId: number; quantity: number }[] = []
    for (const line of order.lines) {
      const remaining = remainingOf(line)
      if (remaining <= 0) continue
      const answer = window.prompt(
        `${title} — «${line.productName}» (باقی‌مانده ${money(remaining)} ${line.baseUnit || ''}):`,
        String(remaining))
      if (answer === null) return null
      const quantity = Number(answer)
      if (!(quantity >= 0)) { setError('مقدار واردشده معتبر نیست.'); return null }
      if (quantity > 0) lines.push({ orderLineId: line.id, quantity })
    }
    if (lines.length === 0) { setError('مقداری برای این عملیات انتخاب نشد.'); return null }
    return lines
  }

  async function orderFulfillmentAction(
    order: SalesOrder, action: 'load' | 'deliver' | 'complete' | 'returns',
    body: Record<string, unknown>, successMessage: string,
  ) {
    setOrderActionId(order.id); setError('')
    try {
      const response = await apiFetch(`/api/v1/orders/${order.id}/${action}`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          'Idempotency-Key': newIdempotencyKey(action),
        },
        body: JSON.stringify(body),
      })
      const result = await response.json().catch(() => null)
      if (!response.ok) {
        if (result?.order) setSelectedOrder(result.order as SalesOrder)
        throw new Error(result?.error || 'عملیات انجام نشد.')
      }
      const updated = (result.order || result) as SalesOrder
      setSelectedOrder(updated)
      await loadOrders()
      await loadOrderDocuments(order.id)
      window.alert(successMessage)
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای عملیات سفارش')
      loadOrders().catch(() => undefined)
    } finally { setOrderActionId(null) }
  }

  async function loadOrderGoods(order: SalesOrder) {
    const lines = promptLineQuantities(order, 'بارگیری',
      l => l.remainingToLoadQuantity ?? (l.baseQuantity - (l.loadedQuantity || 0)))
    if (!lines) return
    if (!window.confirm(`بارگیری سفارش ${order.orderNumber} ثبت شود؟ کالا از رزرو مصرف و به انبار در راهِ خودرو منتقل می‌شود.`)) return
    await orderFulfillmentAction(order, 'load', { lines },
      'بارگیری ثبت شد؛ کالا روی خودرو (انبار در راه) است.')
  }

  async function deliverOrderGoods(order: SalesOrder) {
    const lines = promptLineQuantities(order, 'تحویل',
      l => l.loadedUndeliveredQuantity ?? ((l.loadedQuantity || 0) - l.deliveredQuantity))
    if (!lines) return
    const receiverName = window.prompt('نام گیرنده‌ی کالا (اختیاری):') || null
    if (!window.confirm(`تحویل سفارش ${order.orderNumber} ثبت و فاکتور همین تحویل صادر شود؟`)) return
    await orderFulfillmentAction(order, 'deliver', { lines, receiverName },
      'تحویل ثبت و فاکتور صادر شد؛ جزئیات در اسناد سفارش و صفحه‌ی فاکتورها و وصول است.')
  }

  async function returnOrderGoods(order: SalesOrder) {
    const lines = promptLineQuantities(order, 'مرجوعی',
      l => l.returnableQuantity ?? (l.deliveredQuantity - l.returnedQuantity))
    if (!lines) return
    const reason = window.prompt('دلیل مرجوعی (الزامی):')
    if (!reason) return
    if (!window.confirm('مرجوعی در قرنطینه دریافت شود؟ بستانکاری پس از تأیید بررسی صادر می‌شود.')) return
    await orderFulfillmentAction(order, 'returns', { lines, reason },
      'مرجوعی در قرنطینه دریافت شد؛ برای بستانکاری، بررسی آن را در صفحه‌ی فاکتورها و وصول تأیید کنید.')
  }

  async function completeOrder(order: SalesOrder) {
    const hasRemaining = order.lines.some(
      l => l.deliveredQuantity + (l.remainingCancelledQuantity || 0) < l.baseQuantity)
    let reason: string | null = null
    if (hasRemaining) {
      reason = window.prompt(
        'سفارش باقی‌مانده‌ی تحویل‌نشده دارد؛ دلیل لغو باقی‌مانده را وارد کنید (کالای روی خودرو به انبار برمی‌گردد و رزرو آزاد می‌شود):')
      if (!reason) return
    } else if (!window.confirm(`سفارش ${order.orderNumber} تکمیل شود؟`)) return
    await orderFulfillmentAction(order, 'complete', { reason },
      'سفارش تکمیل شد.')
  }

  async function loadFinance() {
    const params = new URLSearchParams({ pageSize: '500' })
    if (invoiceSearch.trim()) params.set('search', invoiceSearch.trim())
    if (invoiceStatusFilter) params.set('status', invoiceStatusFilter)
    if (invoiceOverdueOnly) params.set('overdueOnly', 'true')
    const [invoiceResponse, paymentResponse, returnResponse, customerResponse] =
      await Promise.all([
        apiFetch(`/api/v1/invoices?${params.toString()}`),
        apiFetch('/api/v1/payments?includeReversed=true'),
        apiFetch('/api/v1/returns'),
        apiFetch('/api/v1/customers?pageSize=500'),
      ])
    const invoiceBody = await invoiceResponse.json().catch(() => null)
    if (!invoiceResponse.ok)
      throw new Error(invoiceBody?.error || 'دریافت فهرست فاکتورها ناموفق بود.')
    const list = invoiceBody.items as SalesInvoice[]
    setInvoices(list)
    setSelectedInvoice(previous => previous
      ? list.find(i => i.id === previous.id) || previous : previous)
    if (paymentResponse.ok)
      setPayments((await paymentResponse.json()).items as CustomerPayment[])
    if (returnResponse.ok)
      setSalesReturns((await returnResponse.json()).items as SalesReturn[])
    if (customerResponse.ok)
      setCustomers((await customerResponse.json()).items as Customer[])
    if (can('finance.accounts.view')) {
      try {
        const { loadTreasuryAccounts } = await import('./FinancePage')
        setTreasuryAccounts(await loadTreasuryAccounts())
      }
      catch { setTreasuryAccounts([]) }
    }
    setApiConnected(true)
  }

  async function approveReturn(salesReturn: SalesReturn) {
    const lines: { returnLineId: number; acceptedQuantity: number }[] = []
    for (const line of salesReturn.lines) {
      const answer = window.prompt(
        `بررسی مرجوعی ${salesReturn.returnNumber} — مقدار پذیرفته‌شده‌ی «${line.productName}» از ${money(line.quantity)} ${line.baseUnit || ''}:`,
        String(line.quantity))
      if (answer === null) return
      const acceptedQuantity = Number(answer)
      if (!(acceptedQuantity >= 0)) { setError('مقدار پذیرفته‌شده معتبر نیست.'); return }
      lines.push({ returnLineId: line.id, acceptedQuantity })
    }
    const inspectedBy = window.prompt('نام بررسی‌کننده (اختیاری):') || null
    if (!window.confirm('بستانکاری به مقدار پذیرفته‌شده صادر و روی فاکتورهای باز مشتری اعمال شود؟ کالا در قرنطینه می‌ماند.')) return
    setFinanceActionId(salesReturn.id); setError('')
    try {
      const response = await apiFetch(`/api/v1/returns/${salesReturn.id}/approve`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          'Idempotency-Key': newIdempotencyKey('approve-return'),
        },
        body: JSON.stringify({ lines, inspectedBy }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'تأیید بررسی مرجوعی انجام نشد.')
      await loadFinance()
      window.alert(body.salesReturn?.creditNoteNumber
        ? `بستانکاری ${body.salesReturn.creditNoteNumber} به مبلغ ${money(body.salesReturn.creditAmount)} تومان صادر شد.`
        : 'مرجوعی در بررسی رد شد و بستانکاری صادر نشد.')
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای بررسی مرجوعی')
    } finally { setFinanceActionId(null) }
  }

  async function reversePayment(payment: CustomerPayment) {
    const reason = window.prompt(
      `دلیل برگشت دریافت ${payment.paymentNumber} (${money(payment.amount)} تومان) را وارد کنید؛ سند حذف نمی‌شود و با سند برگشتی اصلاح می‌شود:`)
    if (!reason) return
    setFinanceActionId(payment.id); setError('')
    try {
      const response = await apiFetch(`/api/v1/payments/${payment.id}/reverse`, {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          'Idempotency-Key': newIdempotencyKey('reverse-payment'),
        },
        body: JSON.stringify({ reason }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'برگشت دریافت انجام نشد.')
      await loadFinance()
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای برگشت دریافت')
    } finally { setFinanceActionId(null) }
  }

  const paymentCustomerInvoices = invoices.filter(
    i => i.customerId === Number(paymentCustomerId) && i.amountRemaining > 0)
  const paymentAllocatedTotal = Object.entries(paymentAllocations)
    .reduce((sum, [, value]) => sum + (Number(value) || 0), 0)

  async function savePayment(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (!paymentCustomerId) { setError('مشتری دریافت را انتخاب کنید.'); return }
    const amount = Number(paymentAmount)
    if (!(amount > 0)) { setError('مبلغ دریافت باید مثبت باشد.'); return }
    const allocations = Object.entries(paymentAllocations)
      .map(([invoiceId, value]) => ({
        invoiceId: Number(invoiceId), amount: Number(value) || 0,
      }))
      .filter(a => a.amount > 0)
    if (allocations.reduce((s, a) => s + a.amount, 0) > amount) {
      setError('جمع تخصیص‌ها نمی‌تواند از مبلغ دریافت بیشتر باشد.'); return
    }
    const chequeDueDate = paymentMethod === 'Cheque'
      ? parseJalaliInput(chequeDueJalali) : null
    if (paymentMethod === 'Cheque'
      && (!chequeNumber.trim() || !chequeBank.trim() || !chequeDueDate)) {
      setError('برای روش چک، شماره چک، بانک و سررسید جلالی (مثل ۱۴۰۵/۰۲/۱۵) الزامی است.')
      return
    }
    const unallocated = amount - allocations.reduce((s, a) => s + a.amount, 0)
    if (!window.confirm(
      `دریافت ${money(amount)} تومان ثبت شود؟${unallocated > 0 ? ` ${money(unallocated)} تومان آن پیش‌دریافت مشتری می‌ماند و روی فاکتورهای بعدی اعمال می‌شود.` : ''}`))
      return
    setPaymentSaving(true); setError('')
    if (!paymentCreateKey.current)
      paymentCreateKey.current = newIdempotencyKey('payment')
    try {
      const response = await apiFetch('/api/v1/payments', {
        method: 'POST',
        headers: {
          'Content-Type': 'application/json',
          'Idempotency-Key': paymentCreateKey.current,
        },
        body: JSON.stringify({
          customerId: Number(paymentCustomerId), amount,
          method: paymentMethod,
          paymentDate: paymentDate
            ? new Date(paymentDate).toISOString() : null,
          reference: paymentReference || null, allocations,
          // دریافت چک تا وصول حساب خزانه ندارد.
          treasuryAccountId: paymentMethod === 'Cheque'
            ? null
            : paymentTreasuryAccountId
              ? Number(paymentTreasuryAccountId) : null,
          cheque: paymentMethod === 'Cheque' ? {
            chequeNumber: chequeNumber.trim(),
            bankName: chequeBank.trim(), dueDate: chequeDueDate,
          } : null,
        }),
      })
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'ثبت دریافت انجام نشد.')
      paymentCreateKey.current = null
      setPaymentAmount(''); setPaymentReference(''); setPaymentAllocations({})
      setChequeNumber(''); setChequeBank(''); setChequeDueJalali('')
      await loadFinance()
      window.alert(`دریافت ${body.paymentNumber} ثبت شد.`)
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای ثبت دریافت')
    } finally { setPaymentSaving(false) }
  }

  async function loadStatement(customerId: string) {
    setStatementCustomerId(customerId)
    setStatement(null)
    if (!customerId) return
    try {
      const response = await apiFetch(`/api/v1/customers/${customerId}/statement`)
      const body = await response.json().catch(() => null)
      if (!response.ok) throw new Error(body?.error || 'دریافت صورتحساب مشتری ناموفق بود.')
      setStatement(body as CustomerStatement)
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطای صورتحساب مشتری')
    }
  }

  useEffect(() => {
    if (authUser && authUser.permissions.includes('portal.me.view') && !authUser.permissions.includes('products.view')) setActivePage('portal')
  }, [authUser])

  if (!authChecked) {
    return (
      <div className="auth-shell" dir="rtl">
        <div className="auth-card"><h1>حاسب</h1><p>در حال بررسی نشست…</p></div>
      </div>
    )
  }
  if (!authUser) {
    return (
      <>
        {toast && <div className="toast" role="alert">{toast}</div>}
        <LoginScreen onLoggedIn={user => { setToast(''); setAuthUser(user) }} />
      </>
    )
  }
  if (authUser.mustChangePassword) {
    return (
      <ChangePasswordScreen
        user={authUser}
        onChanged={user => {
          setAuthUser(user)
          setToast('رمز عبور شما عوض شد؛ خوش آمدید.')
        }}
        onLogout={handleLogout}
      />
    )
  }

  return (
    <div className="app-shell" dir="rtl">
      {toast && <div className="toast" role="alert">{toast}</div>}
      <aside className="sidebar">
        <div className="brand">
          <div className="brand-mark">ح</div>
          <div>
            <strong>حاسب</strong>
            <span>مدیریت هوشمند پخش</span>
          </div>
        </div>

        <div className="nav-caption">منوی اصلی</div>
        <nav className="navigation">
          {can('finance.dashboard.view') && <button className={`nav-item ${activePage === 'dashboard' ? 'selected' : ''}`} onClick={() => setActivePage('dashboard')}><span>▦</span> داشبورد مدیریتی</button>}
          {can('portal.me.view') && <button className={`nav-item ${activePage === 'portal' ? 'selected' : ''}`} onClick={() => setActivePage('portal')}><span>◉</span> حساب من (مشتری)</button>}
          <div className="nav-group">معاملات</div>
          {can('pos.view') && <button className={`nav-item ${activePage === 'retail' ? 'selected' : ''}`} onClick={() => setActivePage('retail')}><span>▣</span> صندوق و انبارگردانی تصویری</button>}
          {can('orders.view') && <button className={`nav-item ${activePage === 'orders' ? 'selected' : ''}`} onClick={() => { setActivePage('orders'); setLoading(true); loadOrders().catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) }}><span>↗</span> فروش و سفارش‌ها</button>}
          <div className="nav-group">لیست‌ها</div>
          {can('products.view') && <button className={`nav-item ${activePage === 'products' ? 'selected' : ''}`} onClick={() => setActivePage('products')}><span>▤</span> کالاها و خدمات</button>}
          {can('inventory.view') && <button className={`nav-item ${activePage === 'inventory' ? 'selected' : ''}`} onClick={() => { setActivePage('inventory'); setLoading(true); loadInventory().catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) }}><span>▣</span> انبار و موجودی</button>}
          <div className="nav-group">مالی و وصول</div>
          {can('invoices.view') && <button className={`nav-item ${activePage === 'finance' ? 'selected' : ''}`} onClick={() => { setActivePage('finance'); setLoading(true); loadFinance().catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) }}><span>▦</span> فاکتورها و وصول</button>}
          {can('customers.view') && <button className={`nav-item ${activePage === 'customers' ? 'selected' : ''}`} onClick={() => { setActivePage('customers'); setLoading(true); Promise.all([can('products.view') ? loadProducts() : Promise.resolve(), loadCustomers()]).catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) }}><span>♧</span> مشتریان و قیمت‌ها</button>}
          {canAny(['suppliers.view', 'purchase-orders.view', 'purchase-receipts.view', 'purchase-invoices.view', 'supplier-payments.view', 'purchase-returns.view']) && <button className={`nav-item ${activePage === 'purchasing' ? 'selected' : ''}`} onClick={() => setActivePage('purchasing')}><span>⇩</span> خرید و تأمین‌کنندگان</button>}
          {can('finance.accounts.view') && <button className={`nav-item ${activePage === 'treasury' ? 'selected' : ''}`} onClick={() => setActivePage('treasury')}><span>▦</span> خزانه‌داری، چک و اسناد مالی</button>}
          {can('finance.reports.view') && <button className={`nav-item ${activePage === 'reports' ? 'selected' : ''}`} onClick={() => setActivePage('reports')}><span>▤</span> گزارش‌های مالی و عملیاتی</button>}
          {canAny(['accounting.view','payroll.view','tax.view','gps.view','visual.view']) && <button className={`nav-item ${activePage === 'next-features' ? 'selected' : ''}`} onClick={() => setActivePage('next-features')}><span>▦</span> حسابداری، حقوق، مودیان و GPS</button>}
          <div className="nav-group">توزیع</div>
          {canAny(['fleet.vehicles.view', 'fleet.drivers.view', 'fleet.routes.view']) && <button className={`nav-item ${activePage === 'fleet' ? 'selected' : ''}`} onClick={() => setActivePage('fleet')}><span>▣</span> ناوگان و مسیرهای توزیع</button>}
          {can('distribution.trips.view') && <button className={`nav-item ${activePage === 'trips' ? 'selected' : ''}`} onClick={() => setActivePage('trips')}><span>⇪</span> سفرهای توزیع</button>}
          {can('distribution.my-trips.view') && <button className={`nav-item ${activePage === 'my-trips' ? 'selected' : ''}`} onClick={() => setActivePage('my-trips')}><span>➤</span> سفرهای من</button>}
          <div className="nav-group">سیستم</div>
          {canAny(['import.view', 'import.manage', 'stocktakes.view', 'stocktaking.view', 'products.view', 'inventory.view']) && <button className={`nav-item ${activePage === 'review-tools' ? 'selected' : ''}`} onClick={() => setActivePage('review-tools')}><span>⇪</span> ورود اطلاعات، انبارگردانی و چاپ برچسب</button>}
          {canAny(['users.manage', 'roles.manage', 'audit.view']) && <button className={`nav-item ${activePage === 'admin' ? 'selected' : ''}`} onClick={() => setActivePage('admin')}><span>⚙</span> کاربران، نقش‌ها و ممیزی</button>}
        </nav>

        <div className="sidebar-bottom">
          <div className="user-avatar">{authUser.displayName.slice(0, 1)}</div>
          <div className="user-info">
            <strong>{authUser.displayName}</strong>
            <span>{authUser.roles.map(r => r.name).join('، ') || authUser.username}</span>
          </div>
          <button className="logout-button" onClick={handleLogout}>خروج</button>
        </div>
      </aside>

      <main className="main-content">
        <Suspense fallback={<div className="empty-state">در حال بارگذاری صفحه…</div>}>
        <header className="topbar">
          <div className="breadcrumb">{breadcrumbs[activePage][0]} <span>/</span> {breadcrumbs[activePage][1]}</div>
          <div className="topbar-left">
            <span className="today-label">سامانه پخش مواد غذایی</span>
            <div className="notification">♧</div>
          </div>
        </header>

        {activePage === 'next-features' ? <NextFeaturesPage /> : activePage === 'review-tools' ? <ReviewToolsPage /> : activePage === 'retail' ? <RetailPage /> : activePage === 'portal' ? <PortalPage /> : activePage === 'fleet' ? <FleetPage /> : activePage === 'trips' ? <TripsPage /> : activePage === 'my-trips' ? <DriverTripsPage /> : activePage === 'admin' ? <AdminPage /> : activePage === 'purchasing' ? <PurchasingPage /> : activePage === 'treasury' ? <FinancePage /> : activePage === 'dashboard' ? <DashboardPage onNavigate={(target: DashboardTarget) => { setActivePage(target); if (target === 'inventory') { setLoading(true); loadInventory().catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) } else if (target === 'orders') { setLoading(true); loadOrders().catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) } else if (target === 'finance') { setLoading(true); loadFinance().catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) } }} /> : activePage === 'reports' ? <ReportsPage /> : activePage === 'products' ? <section className="page-content">
          <div className="page-heading">
            <div>
              <div className="eyebrow">لیست‌ها</div>
              <h1>کالاها و خدمات</h1>
              <p>اطلاعات کالاها، قیمت‌ها و وضعیت فعال بودن محصولات را مدیریت کنید.</p>
            </div>
            {can('products.create') && <button className="primary-button" onClick={openCreate}>
              <span>＋</span> افزودن کالای جدید
            </button>}
          </div>

          <section className="stats-grid">
            <article className="stat-card">
              <div className="stat-icon violet">▤</div>
              <div><span>تعداد کل کالاها</span><strong>{money(products.length)}</strong></div>
            </article>
            <article className="stat-card">
              <div className="stat-icon green">✓</div>
              <div><span>کالاهای فعال</span><strong>{money(activeCount)}</strong></div>
            </article>
            <article className="stat-card">
              <div className="stat-icon orange">▦</div>
              <div><span>گروه‌های کالایی</span><strong>{money(categoriesCount)}</strong></div>
            </article>
          </section>

          <section className="table-card">
            <div className="table-heading">
              <div>
                <h2>فهرست کالاها</h2>
                <span>{money(filteredProducts.length)} کالا در فهرست</span>
              </div>
              <div className="table-actions">
                <div className="search-box">
                  <span>⌕</span>
                  <input
                    value={search}
                    onChange={(event) => setSearch(event.target.value)}
                    placeholder="جست‌وجوی نام، کد یا گروه کالا..."
                  />
                </div>
                <button className="refresh-button" onClick={() => {
                  setLoading(true)
                  loadProducts().catch((err: Error) => setError(err.message)).finally(() => setLoading(false))
                }}>↻</button>
              </div>
            </div>

            {error && !modalOpen && <div className="alert">{error}</div>}

            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>کد کالا</th>
                    <th>نام کالا</th>
                    <th>گروه کالا</th>
                    <th>واحد</th>
                    <th>قیمت فروش</th>
                    <th>وضعیت</th>
                    <th>عملیات</th>
                  </tr>
                </thead>
                <tbody>
                  {loading ? (
                    <tr><td colSpan={7} className="empty-state">در حال دریافت اطلاعات...</td></tr>
                  ) : filteredProducts.length === 0 ? (
                    <tr>
                      <td colSpan={7} className="empty-state">
                        <div className="empty-icon">▤</div>
                        <strong>{search ? 'نتیجه‌ای پیدا نشد' : 'هنوز کالایی ثبت نشده است'}</strong>
                        <span>{search ? 'عبارت جست‌وجو را تغییر دهید.' : 'برای شروع، اولین کالا را ثبت کنید.'}</span>
                        {!search && can('products.create') && <button className="text-button" onClick={openCreate}>افزودن اولین کالا</button>}
                      </td>
                    </tr>
                  ) : filteredProducts.map((product) => (
                    <tr key={product.id}>
                      <td><span className="product-code">{product.code}</span></td>
                      <td className="product-name">{product.name}</td>
                      <td>{product.category || '—'}</td>
                      <td>{product.unit || '—'}</td>
                      <td className="price-cell">{money(product.price)} <small>تومان</small></td>
                      <td>
                        <span className={`status ${product.isActive ? 'status-active' : 'status-inactive'}`}>
                          <i /> {product.isActive ? 'فعال' : 'غیرفعال'}
                        </span>
                      </td>
                      <td>
                        <div className="row-actions">
                          {can('products.update') && <button title="ویرایش" onClick={() => openEdit(product)}>✎</button>}
                          {can('products.delete') && <button title="حذف" className="delete-action" onClick={() => deleteProduct(product)}>⌫</button>}
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="table-footer">
              <span>نمایش {money(filteredProducts.length)} از {money(products.length)} کالا</span>
              <span className={apiConnected ? "connected" : "connection-error"}><i /> {apiConnected === null ? "در حال بررسی اتصال" : apiConnected ? "اتصال به سامانه برقرار است" : "اتصال به سامانه برقرار نیست"}</span>
            </div>
          </section>
        </section> : activePage === 'orders' ? <section className="page-content">
          <div className="page-heading">
            <div>
              <div className="eyebrow">معاملات</div>
              <h1>فروش و سفارش‌ها</h1>
              <p>پیش‌نویس با عکس‌برداری قیمت، تأیید با کنترل سقف اعتبار و تخفیف (سقف بدون تأیید مدیر {money(salesMaxDiscount)}٪) و رزرو FEFO موجودی. نرخ مالیات {money(salesTaxRate)}٪ در سفارش عکس‌برداری می‌شود.</p>
            </div>
            {can('orders.create') && <button className="primary-button" onClick={openCreateOrder}>
              <span>＋</span> سفارش جدید
            </button>}
          </div>

          <section className="stats-grid">
            <article className="stat-card">
              <div className="stat-icon violet">↗</div>
              <div><span>سفارش‌های فهرست</span><strong>{money(orders.length)}</strong></div>
            </article>
            <article className="stat-card">
              <div className="stat-icon green">✓</div>
              <div><span>رزروشده / آماده‌ی بارگیری</span><strong>{money(orders.filter(o => o.status === 'Reserved').length)}</strong></div>
            </article>
            <article className="stat-card">
              <div className="stat-icon orange">!</div>
              <div><span>نیازمند رزرو مجدد</span><strong>{money(orders.filter(o => o.status === 'Confirmed' && o.needsReReservation).length)}</strong></div>
            </article>
          </section>

          {error && !orderModalOpen && <div className="alert">{error}</div>}

          <section className="table-card">
            <div className="table-heading">
              <div>
                <h2>فهرست سفارش‌ها</h2>
                <span>{money(orders.length)} سفارش؛ پیش‌نویس موجودی رزرو نمی‌کند و در اعتبار مشتری اثر ندارد.</span>
              </div>
              <div className="table-actions">
                <div className="search-box">
                  <span>⌕</span>
                  <input value={orderSearch} onChange={(e) => setOrderSearch(e.target.value)} placeholder="جست‌وجوی شماره سفارش، کد یا نام مشتری..." />
                </div>
                <select aria-label="فیلتر وضعیت سفارش" value={orderStatusFilter} onChange={(e) => setOrderStatusFilter(e.target.value)}>
                  <option value="">همه وضعیت‌ها</option>
                  {Object.entries(orderStatusLabels).map(([value, label]) => (
                    <option key={value} value={value}>{label}</option>
                  ))}
                </select>
                <label className="active-toggle">
                  <input type="checkbox" checked={orderNeedsFilter} onChange={(e) => setOrderNeedsFilter(e.target.checked)} />
                  فقط نیازمند رزرو مجدد
                </label>
                <button className="refresh-button" title="جست‌وجو و به‌روزرسانی" onClick={() => { setLoading(true); loadOrders().catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) }}>↻</button>
              </div>
            </div>
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>شماره سفارش</th><th>مشتری</th><th>انبار</th><th>ردیف</th>
                    <th>جمع کل</th><th>وضعیت</th><th>رزرو</th><th>عملیات</th>
                  </tr>
                </thead>
                <tbody>
                  {loading ? (
                    <tr><td colSpan={8} className="empty-state">در حال دریافت اطلاعات...</td></tr>
                  ) : orders.length === 0 ? (
                    <tr>
                      <td colSpan={8} className="empty-state">
                        <div className="empty-icon">↗</div>
                        <strong>{orderSearch || orderStatusFilter || orderNeedsFilter ? 'نتیجه‌ای پیدا نشد' : 'هنوز سفارشی ثبت نشده است'}</strong>
                        <span>{orderSearch || orderStatusFilter || orderNeedsFilter ? 'عبارت جست‌وجو یا فیلتر را تغییر دهید و ↻ را بزنید.' : 'برای شروع چرخه‌ی فروش، اولین سفارش را ثبت کنید.'}</span>
                        {!orderSearch && !orderStatusFilter && !orderNeedsFilter && can('orders.create') && <button className="text-button" onClick={openCreateOrder}>ثبت اولین سفارش</button>}
                      </td>
                    </tr>
                  ) : orders.map((order) => (
                    <tr key={order.id} className={selectedOrder?.id === order.id ? 'row-highlight' : ''}>
                      <td><span className="product-code">{order.orderNumber}</span></td>
                      <td className="product-name">{order.customerName || '—'}{order.customerCode ? <><br /><small>{order.customerCode}</small></> : null}</td>
                      <td>{order.warehouseName || '—'}</td>
                      <td>{money(order.lines.length)}</td>
                      <td className="price-cell">{money(order.grandTotal)} <small>تومان</small></td>
                      <td>
                        <span className={`status ${order.status === 'Cancelled' ? 'status-inactive' : 'status-active'}`}>
                          <i /> {order.statusLabel}
                        </span>
                        {order.status === 'Confirmed' && order.needsReReservation
                          ? <> <span className="severity-badge severity-warning">نیازمند رزرو مجدد</span></> : null}
                      </td>
                      <td>{order.reservationId ? <>#{money(order.reservationId)}<br /><small>{order.reservationStatusLabel || ''}</small></> : '—'}</td>
                      <td>
                        <div className="row-actions">
                          <button title="جزئیات" onClick={() => selectOrder(order)}>◫</button>
                          {order.status === 'Draft' && can('orders.update') && <button title="ویرایش پیش‌نویس" onClick={() => openEditOrder(order)}>✎</button>}
                          {order.status === 'Draft' && can('orders.confirm') && <button title="تأیید و رزرو" disabled={orderActionId === order.id} onClick={() => confirmOrder(order)}>✓</button>}
                          {order.status === 'Confirmed' && can('orders.re-reserve') && <button title="رزرو مجدد" disabled={orderActionId === order.id} onClick={() => reReserveOrder(order)}>↻</button>}
                          {['Draft', 'Confirmed', 'Reserved'].includes(order.status) && can('orders.cancel') && <button title="لغو سفارش" className="delete-action" disabled={orderActionId === order.id} onClick={() => cancelOrder(order)}>⌫</button>}
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="table-footer">
              <span>نمایش {money(orders.length)} سفارش</span>
              <span className={apiConnected ? "connected" : "connection-error"}><i /> {apiConnected === null ? "در حال بررسی اتصال" : apiConnected ? "اتصال به سامانه برقرار است" : "اتصال به سامانه برقرار نیست"}</span>
            </div>
          </section>

          {selectedOrder && (
            <section className="table-card">
              <div className="table-heading">
                <div>
                  <h2>جزئیات سفارش {selectedOrder.orderNumber}</h2>
                  <span>
                    {selectedOrder.customerName} — {selectedOrder.warehouseName} — وضعیت: {selectedOrder.statusLabel}
                    {selectedOrder.reservationId ? ` — رزرو #${selectedOrder.reservationId} (${selectedOrder.reservationStatusLabel || ''})` : ''}
                    {selectedOrder.reservationExpiresAt && selectedOrder.status === 'Reserved'
                      ? ` — مهلت رزرو تا ${new Date(selectedOrder.reservationExpiresAt).toLocaleString('fa-IR')}` : ''}
                  </span>
                </div>
                <div className="table-actions">
                  {selectedOrder.status === 'Draft' && can('orders.update') && <button className="secondary-button" onClick={() => openEditOrder(selectedOrder)}>ویرایش پیش‌نویس</button>}
                  {selectedOrder.status === 'Draft' && can('orders.confirm') && <button className="primary-button" disabled={orderActionId === selectedOrder.id} onClick={() => confirmOrder(selectedOrder)}>تأیید و رزرو موجودی</button>}
                  {selectedOrder.status === 'Confirmed' && can('orders.re-reserve') && <button className="primary-button" disabled={orderActionId === selectedOrder.id} onClick={() => reReserveOrder(selectedOrder)}>رزرو مجدد</button>}
                  {['Draft', 'Confirmed', 'Reserved'].includes(selectedOrder.status) && can('orders.cancel') && <button className="secondary-button" disabled={orderActionId === selectedOrder.id} onClick={() => cancelOrder(selectedOrder)}>لغو سفارش</button>}
                  {['Reserved', 'Loaded', 'PartiallyDelivered'].includes(selectedOrder.status)
                    && selectedOrder.lines.some(l => (l.remainingToLoadQuantity ?? 0) > 0)
                    && can('orders.load')
                    && <button className="primary-button" disabled={orderActionId === selectedOrder.id} onClick={() => loadOrderGoods(selectedOrder)}>بارگیری</button>}
                  {['Loaded', 'PartiallyDelivered'].includes(selectedOrder.status)
                    && selectedOrder.lines.some(l => (l.loadedUndeliveredQuantity ?? 0) > 0)
                    && can('orders.deliver')
                    && <button className="primary-button" disabled={orderActionId === selectedOrder.id} onClick={() => deliverOrderGoods(selectedOrder)}>تحویل و صدور فاکتور</button>}
                  {['PartiallyDelivered', 'Delivered', 'Completed'].includes(selectedOrder.status)
                    && selectedOrder.lines.some(l => (l.returnableQuantity ?? 0) > 0)
                    && can('orders.returns.create')
                    && <button className="secondary-button" disabled={orderActionId === selectedOrder.id} onClick={() => returnOrderGoods(selectedOrder)}>ثبت مرجوعی</button>}
                  {['Loaded', 'PartiallyDelivered', 'Delivered'].includes(selectedOrder.status)
                    && can('orders.complete')
                    && <button className="secondary-button" disabled={orderActionId === selectedOrder.id} onClick={() => completeOrder(selectedOrder)}>تکمیل سفارش</button>}
                  {(selectedOrder.status === 'Loaded' || selectedOrder.status === 'PartiallyDelivered')
                    && selectedOrder.needsReReservation
                    && can('orders.re-reserve')
                    && <button className="secondary-button" disabled={orderActionId === selectedOrder.id} onClick={() => reReserveOrder(selectedOrder)}>رزرو مجدد باقی‌مانده</button>}
                </div>
              </div>
              {selectedOrder.status === 'Confirmed' && selectedOrder.needsReReservation && (
                <div className="alert">این سفارش تأیید شده ولی رزرو موجودی ندارد (کمبود موجودی یا انقضای رزرو)؛ پس از تأمین موجودی «رزرو مجدد» را بزنید. تا آن زمان کالا برای این سفارش کنار گذاشته نشده است.</div>
              )}
              {(selectedOrder.creditApproved || selectedOrder.discountApproved) && (
                <div className="alert">
                  {selectedOrder.creditApproved ? `تأیید مدیر برای اعتبار: ${selectedOrder.creditApprovalReason || ''} ` : ''}
                  {selectedOrder.discountApproved ? `تأیید مدیر برای تخفیف: ${selectedOrder.discountApprovalReason || ''} ` : ''}
                  {selectedOrder.approvedBy ? `— تأییدکننده: ${selectedOrder.approvedBy}` : ''}
                </div>
              )}
              {selectedOrder.status === 'Cancelled' && selectedOrder.cancelReason && (
                <div className="alert">دلیل لغو: {selectedOrder.cancelReason}</div>
              )}
              <div className="table-wrap">
                <table>
                  <thead>
                    <tr>
                      <th>کالا</th><th>مقدار</th><th>قیمت واحد پایه</th><th>منبع قیمت</th>
                      <th>تخفیف ردیف</th><th>مالیات</th><th>جمع ردیف</th>
                      <th>بارگیری / تحویل / مرجوعی</th>
                    </tr>
                  </thead>
                  <tbody>
                    {selectedOrder.lines.map((line) => (
                      <tr key={line.id}>
                        <td className="product-name">{line.productName || '—'}{line.productCode ? <><br /><small>{line.productCode}</small></> : null}</td>
                        <td>{money(line.quantity)} {line.unit}{line.unit !== line.baseUnit ? <><br /><small>= {money(line.baseQuantity)} {line.baseUnit}</small></> : null}</td>
                        <td className="price-cell">{money(line.unitPrice)} <small>تومان</small></td>
                        <td>{line.priceSourceLabel}</td>
                        <td>{money(line.discountPercent)}٪ ({money(line.lineDiscountAmount)} تومان)</td>
                        <td>{money(line.taxRatePercent)}٪ ({money(line.lineTaxAmount)} تومان)</td>
                        <td className="price-cell">{money(line.lineTotal)} <small>تومان</small></td>
                        <td>{money(line.loadedQuantity || 0)} / {money(line.deliveredQuantity)} / {money(line.returnedQuantity)} {line.baseUnit}
                          {(line.remainingCancelledQuantity || 0) > 0 ? <><br /><small>باقی‌مانده‌ی لغوشده: {money(line.remainingCancelledQuantity || 0)}</small></> : null}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <div className="table-footer">
                <span>
                  جمع خام {money(selectedOrder.subtotal)} — تخفیف ردیف‌ها {money(selectedOrder.lineDiscountTotal)} —
                  تخفیف کل سفارش {money(selectedOrder.orderDiscountTotal)} — مالیات {money(selectedOrder.taxTotal)} تومان
                </span>
                <strong>جمع نهایی: {money(selectedOrder.grandTotal)} تومان</strong>
              </div>
              {orderDocuments && orderDocuments.order.id === selectedOrder.id && (
                <>
                  <div className="table-heading">
                    <div>
                      <h2>اسناد سفارش</h2>
                      <span>بارگیری، تحویل، فاکتور و مرجوعی‌های این سفارش؛ سند نهایی حذف نمی‌شود.</span>
                    </div>
                  </div>
                  <div className="table-wrap">
                    <table>
                      <thead>
                        <tr><th>سند</th><th>شماره</th><th>تاریخ</th><th>جزئیات</th><th>مبلغ / وضعیت</th></tr>
                      </thead>
                      <tbody>
                        {orderDocuments.loadings.map(l => (
                          <tr key={`load-${l.id}`}>
                            <td>بارگیری</td>
                            <td><span className="product-code">{l.loadingNumber}</span></td>
                            <td>{new Date(l.createdAt).toLocaleString('fa-IR')}</td>
                            <td>{l.lines.map(x => `${x.productName} ${money(x.quantity)} ${x.baseUnit || ''} (بچ ${x.batchCode || '—'}، روی خودرو ${money(x.onVehicleQuantity)})`).join('؛ ')}</td>
                            <td>{l.fromWarehouseName} ← {l.transitWarehouseName}</td>
                          </tr>
                        ))}
                        {orderDocuments.deliveries.map(d => (
                          <tr key={`deliver-${d.id}`}>
                            <td>تحویل</td>
                            <td><span className="product-code">{d.deliveryNumber}</span></td>
                            <td>{new Date(d.deliveredAt).toLocaleString('fa-IR')}</td>
                            <td>{d.lines.map(x => `${x.productName} ${money(x.quantity)} ${x.baseUnit || ''} (بچ ${x.batchCode || '—'})`).join('؛ ')}{d.receiverName ? ` — گیرنده: ${d.receiverName}` : ''}</td>
                            <td>{d.invoiceNumber ? `فاکتور ${d.invoiceNumber}` : '—'}</td>
                          </tr>
                        ))}
                        {orderDocuments.invoices.map(i => (
                          <tr key={`invoice-${i.id}`}>
                            <td>فاکتور</td>
                            <td><span className="product-code">{i.invoiceNumber}</span></td>
                            <td>{new Date(i.issuedAt).toLocaleDateString('fa-IR')} — موعد {new Date(i.dueDate).toLocaleDateString('fa-IR')}</td>
                            <td>جمع {money(i.grandTotal)} — پرداخت‌شده {money(i.amountPaid)} — مانده {money(i.amountRemaining)} تومان</td>
                            <td><span className={`status ${i.status === 'Paid' ? 'status-active' : 'status-inactive'}`}><i /> {i.statusLabel}</span></td>
                          </tr>
                        ))}
                        {orderDocuments.returns.map(r => (
                          <tr key={`return-${r.id}`}>
                            <td>مرجوعی</td>
                            <td><span className="product-code">{r.returnNumber}</span></td>
                            <td>{new Date(r.createdAt).toLocaleString('fa-IR')}</td>
                            <td>{r.reason} — {r.lines.map(x => `${x.productName} ${money(x.quantity)} ${x.baseUnit || ''} (بچ ${x.batchCode || '—'})`).join('؛ ')}</td>
                            <td>{r.statusLabel}{r.creditNoteNumber ? ` — ${r.creditNoteNumber}: ${money(r.creditAmount)} تومان` : ''}</td>
                          </tr>
                        ))}
                        {orderDocuments.loadings.length + orderDocuments.deliveries.length
                          + orderDocuments.invoices.length + orderDocuments.returns.length === 0 && (
                          <tr><td colSpan={5} className="empty-state">هنوز سندی برای این سفارش ثبت نشده است؛ پس از بارگیری و تحویل، اسناد اینجا دیده می‌شوند.</td></tr>
                        )}
                      </tbody>
                    </table>
                  </div>
                </>
              )}
              {orderTimeline.length > 0 && (
                <>
                  <div className="table-heading">
                    <div>
                      <h2>خط زمانی سفارش</h2>
                      <span>از ثبت سفارش تا وصول؛ هر رویداد با سند خودش.</span>
                    </div>
                  </div>
                  <div className="table-wrap">
                    <table>
                      <thead>
                        <tr><th>زمان</th><th>رویداد</th><th>سند</th><th>توضیح</th></tr>
                      </thead>
                      <tbody>
                        {orderTimeline.map((event, index) => (
                          <tr key={`${event.type}-${index}`}>
                            <td>{new Date(event.at).toLocaleString('fa-IR')}</td>
                            <td className="product-name">{event.title}</td>
                            <td>{event.documentNumber ? <span className="product-code">{event.documentNumber}</span> : '—'}</td>
                            <td>{event.description || '—'}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </>
              )}
            </section>
          )}
        </section> : activePage === 'finance' ? <section className="page-content">
          <div className="page-heading">
            <div>
              <div className="eyebrow">مالی و وصول</div>
              <h1>فاکتورها و وصول</h1>
              <p>فاکتور فقط از تحویل صادر می‌شود و حذف نمی‌شود؛ دریافت می‌تواند جزئی و میان چند فاکتور تخصیص یابد و اضافه‌پرداخت پیش‌دریافت مشتری می‌ماند. مرجوعی پس از تأیید بررسی بستانکاری می‌شود.</p>
            </div>
            <button className="refresh-button" title="به‌روزرسانی" onClick={() => { setLoading(true); loadFinance().catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) }}>↻</button>
          </div>

          <section className="stats-grid">
            <article className="stat-card">
              <div className="stat-icon violet">▦</div>
              <div><span>مانده‌ی فاکتورهای فهرست (تومان)</span><strong>{money(invoices.reduce((s, i) => s + i.amountRemaining, 0))}</strong></div>
            </article>
            <article className="stat-card">
              <div className="stat-icon orange">!</div>
              <div><span>سررسیدگذشته (تومان)</span><strong>{money(invoices.filter(i => i.status === 'Overdue').reduce((s, i) => s + i.amountRemaining, 0))}</strong></div>
            </article>
            <article className="stat-card">
              <div className="stat-icon green">✓</div>
              <div><span>مرجوعی در انتظار بررسی</span><strong>{money(salesReturns.filter(r => r.status === 'Received').length)}</strong></div>
            </article>
          </section>

          {error && <div className="alert">{error}</div>}

          <section className="table-card">
            <div className="table-heading">
              <div>
                <h2>فهرست فاکتورها</h2>
                <span>{money(invoices.length)} فاکتور؛ وضعیت پرداخت از تخصیص دریافت و بستانکاری محاسبه می‌شود.</span>
              </div>
              <div className="table-actions">
                <div className="search-box">
                  <span>⌕</span>
                  <input value={invoiceSearch} onChange={(e) => setInvoiceSearch(e.target.value)} placeholder="جست‌وجوی شماره فاکتور، سفارش یا مشتری..." />
                </div>
                <select aria-label="فیلتر وضعیت فاکتور" value={invoiceStatusFilter} onChange={(e) => setInvoiceStatusFilter(e.target.value)}>
                  <option value="">همه وضعیت‌ها</option>
                  {Object.entries(invoiceStatusLabels).map(([value, label]) => (
                    <option key={value} value={value}>{label}</option>
                  ))}
                </select>
                <label className="active-toggle">
                  <input type="checkbox" checked={invoiceOverdueOnly} onChange={(e) => setInvoiceOverdueOnly(e.target.checked)} />
                  فقط سررسیدگذشته‌ها
                </label>
                <button className="refresh-button" title="جست‌وجو و به‌روزرسانی" onClick={() => { setLoading(true); loadFinance().catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) }}>↻</button>
              </div>
            </div>
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>شماره فاکتور</th><th>مشتری</th><th>سفارش / تحویل</th>
                    <th>صدور / موعد</th><th>جمع کل</th><th>پرداخت‌شده</th>
                    <th>مانده</th><th>وضعیت</th><th>عملیات</th>
                  </tr>
                </thead>
                <tbody>
                  {loading ? (
                    <tr><td colSpan={9} className="empty-state">در حال دریافت اطلاعات...</td></tr>
                  ) : invoices.length === 0 ? (
                    <tr><td colSpan={9} className="empty-state">
                      <div className="empty-icon">▦</div>
                      <strong>فاکتوری پیدا نشد</strong>
                      <span>فاکتور با تحویل سفارش صادر می‌شود؛ اول از صفحه‌ی سفارش‌ها بارگیری و تحویل را انجام دهید.</span>
                    </td></tr>
                  ) : invoices.map((invoice) => (
                    <tr key={invoice.id} className={selectedInvoice?.id === invoice.id ? 'row-highlight' : ''}>
                      <td><span className="product-code">{invoice.invoiceNumber}</span></td>
                      <td className="product-name">{invoice.customerName || '—'}{invoice.customerCode ? <><br /><small>{invoice.customerCode}</small></> : null}</td>
                      <td>{invoice.orderNumber || '—'}<br /><small>{invoice.deliveryNumber || ''}</small></td>
                      <td>{new Date(invoice.issuedAt).toLocaleDateString('fa-IR')}<br /><small>موعد {new Date(invoice.dueDate).toLocaleDateString('fa-IR')} ({money(invoice.paymentTermsDays)} روز)</small></td>
                      <td className="price-cell">{money(invoice.grandTotal)} <small>تومان</small></td>
                      <td className="price-cell">{money(invoice.amountPaid)} <small>تومان</small></td>
                      <td className="price-cell">{money(invoice.amountRemaining)} <small>تومان</small></td>
                      <td>
                        <span className={`status ${invoice.status === 'Paid' ? 'status-active' : 'status-inactive'}`}>
                          <i /> {invoice.statusLabel}
                        </span>
                      </td>
                      <td>
                        <div className="row-actions">
                          <button title="جزئیات فاکتور" onClick={() => setSelectedInvoice(invoice)}>◫</button>
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>

          {selectedInvoice && (
            <section className="table-card print-area">
              <div className="table-heading">
                <div>
                  <h2>جزئیات فاکتور {selectedInvoice.invoiceNumber}</h2>
                  <span>
                    {selectedInvoice.customerName} — سفارش {selectedInvoice.orderNumber} — تحویل {selectedInvoice.deliveryNumber} —
                    صدور {new Date(selectedInvoice.issuedAt).toLocaleDateString('fa-IR')}، موعد {new Date(selectedInvoice.dueDate).toLocaleDateString('fa-IR')} — {selectedInvoice.statusLabel}
                  </span>
                </div>
                <button className="secondary-button no-print" onClick={() => window.print()}>چاپ فاکتور</button>
              </div>
              <div className="table-wrap">
                <table>
                  <thead>
                    <tr>
                      <th>کالا</th><th>مقدار تحویل</th><th>قیمت واحد</th>
                      <th>تخفیف</th><th>مالیات</th><th>جمع ردیف</th>
                    </tr>
                  </thead>
                  <tbody>
                    {selectedInvoice.lines.map((line) => (
                      <tr key={line.id}>
                        <td className="product-name">{line.productName || '—'}{line.productCode ? <><br /><small>{line.productCode}</small></> : null}</td>
                        <td>{money(line.quantity)} {line.baseUnit}</td>
                        <td className="price-cell">{money(line.unitPrice)} <small>تومان</small></td>
                        <td>{money(line.lineDiscountAmount + line.orderDiscountAllocated)} تومان</td>
                        <td>{money(line.taxRatePercent)}٪ ({money(line.lineTaxAmount)} تومان)</td>
                        <td className="price-cell">{money(line.lineTotal)} <small>تومان</small></td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <div className="table-footer">
                <span>
                  جمع خام {money(selectedInvoice.subtotal)} — تخفیف {money(selectedInvoice.discountTotal)} —
                  مالیات {money(selectedInvoice.taxTotal)} — پرداخت‌شده {money(selectedInvoice.amountPaid)} تومان
                </span>
                <strong>جمع فاکتور: {money(selectedInvoice.grandTotal)} تومان — مانده: {money(selectedInvoice.amountRemaining)} تومان</strong>
              </div>
            </section>
          )}

          <section className="table-card">
            <div className="table-heading">
              <div>
                <h2>ثبت دریافت وجه از مشتری</h2>
                <span>مبلغ را میان فاکتورهای باز مشتری تخصیص دهید؛ باقی‌مانده‌ی تخصیص‌نیافته پیش‌دریافت می‌ماند و روی فاکتورهای بعدی اعمال می‌شود.</span>
              </div>
            </div>
            <form onSubmit={savePayment}>
              <div className="table-actions">
                <select aria-label="مشتری دریافت" value={paymentCustomerId}
                  onChange={(e) => { setPaymentCustomerId(e.target.value); setPaymentAllocations({}) }}>
                  <option value="">مشتری را انتخاب کنید</option>
                  {customers.map(c => (
                    <option key={c.id} value={c.id}>{c.code} — {c.name} (مانده {money(c.balance)} تومان)</option>
                  ))}
                </select>
                <input aria-label="مبلغ دریافت" type="number" min="0" step="any"
                  value={paymentAmount} onChange={(e) => setPaymentAmount(e.target.value)}
                  placeholder="مبلغ دریافت (تومان)" />
                <select aria-label="روش دریافت" value={paymentMethod}
                  onChange={(e) => setPaymentMethod(e.target.value)}>
                  {Object.entries(paymentMethodLabels).map(([value, label]) => (
                    <option key={value} value={value}>{label}</option>
                  ))}
                </select>
                {treasuryAccounts.length > 0 && paymentMethod !== 'Cheque' && (
                  <select aria-label="حساب خزانه‌ی دریافت"
                    value={paymentTreasuryAccountId}
                    onChange={(e) => setPaymentTreasuryAccountId(e.target.value)}>
                    <option value="">حساب پیش‌فرض خزانه</option>
                    {treasuryAccounts.map(a => (
                      <option key={a.id} value={a.id}>
                        {a.name} ({a.typeLabel}، مانده {money(a.balance)} تومان)
                      </option>
                    ))}
                  </select>
                )}
                {paymentMethod === 'Cheque' && (
                  <>
                    <input aria-label="شماره چک" value={chequeNumber}
                      onChange={(e) => setChequeNumber(e.target.value)}
                      placeholder="شماره چک" />
                    <input aria-label="بانک چک" value={chequeBank}
                      onChange={(e) => setChequeBank(e.target.value)}
                      placeholder="بانک چک" />
                    <input aria-label="سررسید چک (جلالی)"
                      value={chequeDueJalali} inputMode="numeric"
                      onChange={(e) => setChequeDueJalali(e.target.value)}
                      placeholder="سررسید جلالی ۱۴۰۵/۰۲/۱۵" />
                  </>
                )}
                <input aria-label="تاریخ دریافت" type="date" value={paymentDate}
                  onChange={(e) => setPaymentDate(e.target.value)} />
                <input aria-label="مرجع دریافت" value={paymentReference}
                  onChange={(e) => setPaymentReference(e.target.value)}
                  placeholder="مرجع (شماره چک/پیگیری)" />
                {can('payments.create') && <button className="primary-button" type="submit" disabled={paymentSaving}>
                  ثبت دریافت
                </button>}
              </div>
              {paymentCustomerId && (
                <div className="table-wrap">
                  <table>
                    <thead>
                      <tr><th>فاکتور باز</th><th>موعد</th><th>مانده</th><th>مبلغ تخصیص</th></tr>
                    </thead>
                    <tbody>
                      {paymentCustomerInvoices.length === 0 ? (
                        <tr><td colSpan={4} className="empty-state">این مشتری فاکتور بازی در فهرست ندارد؛ کل مبلغ پیش‌دریافت ثبت می‌شود.</td></tr>
                      ) : paymentCustomerInvoices.map((invoice) => (
                        <tr key={invoice.id}>
                          <td><span className="product-code">{invoice.invoiceNumber}</span> <small>{invoice.statusLabel}</small></td>
                          <td>{new Date(invoice.dueDate).toLocaleDateString('fa-IR')}</td>
                          <td className="price-cell">{money(invoice.amountRemaining)} <small>تومان</small></td>
                          <td>
                            <input aria-label={`تخصیص به ${invoice.invoiceNumber}`}
                              type="number" min="0" step="any"
                              value={paymentAllocations[invoice.id] || ''}
                              onChange={(e) => setPaymentAllocations(previous => ({
                                ...previous, [invoice.id]: e.target.value,
                              }))}
                              placeholder="۰" />
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                  <div className="table-footer">
                    <span>جمع تخصیص: {money(paymentAllocatedTotal)} تومان</span>
                    <span>پیش‌دریافت (تخصیص‌نیافته): {money(Math.max(0, (Number(paymentAmount) || 0) - paymentAllocatedTotal))} تومان</span>
                  </div>
                </div>
              )}
            </form>
          </section>

          <section className="table-card">
            <div className="table-heading">
              <div>
                <h2>دریافت‌های مشتریان</h2>
                <span>{money(payments.length)} سند دریافت؛ اصلاح دریافت اشتباه با برگشت سند است، نه حذف.</span>
              </div>
            </div>
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>شماره دریافت</th><th>مشتری</th><th>تاریخ / روش</th>
                    <th>مبلغ</th><th>تخصیص</th><th>پیش‌دریافت</th><th>وضعیت</th><th>عملیات</th>
                  </tr>
                </thead>
                <tbody>
                  {payments.length === 0 ? (
                    <tr><td colSpan={8} className="empty-state">هنوز دریافتی ثبت نشده است.</td></tr>
                  ) : payments.map((payment) => (
                    <tr key={payment.id}>
                      <td><span className="product-code">{payment.paymentNumber}</span></td>
                      <td className="product-name">{payment.customerName || '—'}</td>
                      <td>{new Date(payment.paymentDate).toLocaleDateString('fa-IR')} — {payment.methodLabel}
                        {payment.treasuryAccountName ? <><br /><small>حساب: {payment.treasuryAccountName}</small></> : null}
                        {payment.reference ? <><br /><small>مرجع: {payment.reference}</small></> : null}</td>
                      <td className="price-cell">{money(payment.amount)} <small>تومان</small></td>
                      <td>{payment.allocations.length === 0 ? '—'
                        : payment.allocations.map(a => `${a.invoiceNumber}: ${money(a.amount)}`).join('؛ ')}</td>
                      <td className="price-cell">{money(payment.unallocatedAmount)} <small>تومان</small></td>
                      <td>{payment.isReversed
                        ? <span className="severity-badge severity-warning">برگشت‌خورده{payment.reversalReason ? `: ${payment.reversalReason}` : ''}</span>
                        : <span className="status status-active"><i /> معتبر</span>}</td>
                      <td>
                        <div className="row-actions">
                          {!payment.isReversed && can('payments.reverse') && (
                            <button title="برگشت دریافت" className="delete-action"
                              disabled={financeActionId === payment.id}
                              onClick={() => reversePayment(payment)}>⌫</button>
                          )}
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>

          <section className="table-card">
            <div className="table-heading">
              <div>
                <h2>مرجوعی‌های مشتریان</h2>
                <span>کالای مرجوعی در قرنطینه است و قابل فروش نیست؛ بستانکاری پس از تأیید بررسی و به مقدار پذیرفته‌شده صادر می‌شود.</span>
              </div>
            </div>
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>شماره مرجوعی</th><th>مشتری / سفارش</th><th>دلیل</th>
                    <th>ردیف‌ها</th><th>وضعیت</th><th>بستانکاری</th><th>عملیات</th>
                  </tr>
                </thead>
                <tbody>
                  {salesReturns.length === 0 ? (
                    <tr><td colSpan={7} className="empty-state">هنوز مرجوعی‌ای ثبت نشده است؛ از جزئیات سفارش تحویل‌شده «ثبت مرجوعی» را بزنید.</td></tr>
                  ) : salesReturns.map((salesReturn) => (
                    <tr key={salesReturn.id}>
                      <td><span className="product-code">{salesReturn.returnNumber}</span></td>
                      <td className="product-name">{salesReturn.customerName || '—'}<br /><small>{salesReturn.orderNumber || ''}</small></td>
                      <td>{salesReturn.reason}</td>
                      <td>{salesReturn.lines.map(l => `${l.productName} ${money(l.quantity)} ${l.baseUnit || ''} (بچ ${l.batchCode || '—'}${l.acceptedQuantity != null ? `، پذیرفته ${money(l.acceptedQuantity)}` : ''})`).join('؛ ')}</td>
                      <td>{salesReturn.statusLabel}</td>
                      <td className="price-cell">{salesReturn.creditNoteNumber
                        ? <>{salesReturn.creditNoteNumber}<br />{money(salesReturn.creditAmount)} <small>تومان</small></>
                        : '—'}</td>
                      <td>
                        <div className="row-actions">
                          {salesReturn.status === 'Received' && can('returns.approve') && (
                            <button title="تأیید بررسی و صدور بستانکاری"
                              disabled={financeActionId === salesReturn.id}
                              onClick={() => approveReturn(salesReturn)}>✓</button>
                          )}
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>

          <section className="table-card">
            <div className="table-heading">
              <div>
                <h2>صورتحساب مشتری</h2>
                <span>مانده‌ی محاسبه‌ای از فاکتورها، بستانکاری مرجوعی و دریافت‌ها؛ اعتبار قابل استفاده از سقف اعتبار کم می‌شود.</span>
              </div>
              <div className="table-actions">
                <select aria-label="مشتری صورتحساب" value={statementCustomerId}
                  onChange={(e) => loadStatement(e.target.value)}>
                  <option value="">مشتری را انتخاب کنید</option>
                  {customers.map(c => (
                    <option key={c.id} value={c.id}>{c.code} — {c.name}</option>
                  ))}
                </select>
              </div>
            </div>
            {statement && (
              <>
                <section className="stats-grid">
                  <article className="stat-card">
                    <div className="stat-icon violet">▦</div>
                    <div><span>مانده‌ی مشتری (تومان)</span><strong>{money(statement.balance.balance)}</strong></div>
                  </article>
                  <article className="stat-card">
                    <div className="stat-icon green">✓</div>
                    <div><span>اعتبار قابل استفاده از {money(statement.balance.creditLimit)} (تومان)</span><strong>{money(statement.balance.availableCredit)}</strong></div>
                  </article>
                  <article className="stat-card">
                    <div className="stat-icon orange">!</div>
                    <div><span>سررسیدگذشته / پیش‌دریافت (تومان)</span><strong>{money(statement.balance.overdueInvoiceTotal)} / {money(statement.balance.unappliedCredit)}</strong></div>
                  </article>
                </section>
                <div className="table-footer">
                  <span>
                    جمع فاکتورها {money(statement.balance.openInvoiceTotal)} — بستانکاری مرجوعی {money(statement.balance.returnCreditTotal)} —
                    دریافت‌ها {money(statement.balance.paymentTotal)} — سفارش فاکتورنشده {money(statement.balance.confirmedOrderExposure)} تومان
                  </span>
                </div>
                <div className="table-wrap">
                  <table>
                    <thead>
                      <tr><th>تاریخ</th><th>سند</th><th>شرح</th><th>بدهکار</th><th>بستانکار</th><th>مانده‌ی جاری</th></tr>
                    </thead>
                    <tbody>
                      {statement.entries.length === 0 ? (
                        <tr><td colSpan={6} className="empty-state">برای این مشتری هنوز سند مالی ثبت نشده است.</td></tr>
                      ) : statement.entries.map((entry, index) => (
                        <tr key={`${entry.documentNumber}-${index}`}>
                          <td>{new Date(entry.date).toLocaleDateString('fa-IR')}</td>
                          <td>{entry.typeLabel} <span className="product-code">{entry.documentNumber}</span></td>
                          <td>{entry.description || '—'}</td>
                          <td className="price-cell">{entry.debit > 0 ? money(entry.debit) : '—'}</td>
                          <td className="price-cell">{entry.credit > 0 ? money(entry.credit) : '—'}</td>
                          <td className="price-cell">{money(entry.runningBalance)} <small>تومان</small></td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </>
            )}
          </section>
        </section> : activePage === 'customers' ? <section className="page-content">
          <div className="page-heading">
            <div>
              <div className="eyebrow">مالی و وصول</div>
              <h1>مشتریان و قیمت‌ها</h1>
              <p>مشتری، سقف اعتبار، مهلت پرداخت و قیمت توافقی هر مشتری را مدیریت کنید. قیمت فروش از لیست مشتری، بعد لیست پیش‌فرض و در پایان قیمت پایه‌ی کالا می‌آید.</p>
            </div>
            {can('customers.create') && <button className="primary-button" onClick={openCreateCustomer}>
              <span>＋</span> افزودن مشتری جدید
            </button>}
          </div>

          <section className="stats-grid">
            <article className="stat-card">
              <div className="stat-icon violet">♧</div>
              <div><span>تعداد مشتریان</span><strong>{money(customers.length)}</strong></div>
            </article>
            <article className="stat-card">
              <div className="stat-icon green">✓</div>
              <div><span>مشتریان فعال</span><strong>{money(activeCustomersCount)}</strong></div>
            </article>
            <article className="stat-card">
              <div className="stat-icon orange">◫</div>
              <div><span>مجموع سقف اعتبار (تومان)</span><strong>{money(totalCreditLimit)}</strong></div>
            </article>
          </section>

          {error && !customerModalOpen && !priceListModalOpen && <div className="alert">{error}</div>}

          <section className="table-card">
            <div className="table-heading">
              <div>
                <h2>فهرست مشتریان</h2>
                <span>{money(customers.length)} مشتری در فهرست؛ مانده از فاکتور و دریافت محاسبه می‌شود و تا صدور اولین فاکتور صفر است.</span>
              </div>
              <div className="table-actions">
                <div className="search-box">
                  <span>⌕</span>
                  <input value={customerSearch} onChange={(e) => setCustomerSearch(e.target.value)} placeholder="جست‌وجوی کد، نام، تلفن یا شهر..." />
                </div>
                <select aria-label="فیلتر وضعیت مشتری" value={customerActiveFilter} onChange={(e) => setCustomerActiveFilter(e.target.value)}>
                  <option value="">همه وضعیت‌ها</option>
                  <option value="true">فقط فعال</option>
                  <option value="false">فقط غیرفعال</option>
                </select>
                <button className="refresh-button" title="جست‌وجو و به‌روزرسانی" onClick={() => { setLoading(true); loadCustomers().catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) }}>↻</button>
              </div>
            </div>
            <div className="table-wrap">
              <table>
                <thead>
                  <tr>
                    <th>کد مشتری</th><th>نام مشتری</th><th>نوع</th><th>تماس / شهر</th>
                    <th>سقف اعتبار</th><th>مهلت پرداخت</th><th>لیست قیمت</th>
                    <th>مانده / اعتبار قابل استفاده</th><th>وضعیت</th><th>عملیات</th>
                  </tr>
                </thead>
                <tbody>
                  {loading ? (
                    <tr><td colSpan={10} className="empty-state">در حال دریافت اطلاعات...</td></tr>
                  ) : customers.length === 0 ? (
                    <tr>
                      <td colSpan={10} className="empty-state">
                        <div className="empty-icon">♧</div>
                        <strong>{customerSearch || customerActiveFilter ? 'نتیجه‌ای پیدا نشد' : 'هنوز مشتری‌ای ثبت نشده است'}</strong>
                        <span>{customerSearch || customerActiveFilter ? 'عبارت جست‌وجو یا فیلتر را تغییر دهید و ↻ را بزنید.' : 'برای شروع چرخه‌ی سفارش، اولین مشتری را ثبت کنید.'}</span>
                        {!customerSearch && !customerActiveFilter && can('customers.create') && <button className="text-button" onClick={openCreateCustomer}>افزودن اولین مشتری</button>}
                      </td>
                    </tr>
                  ) : customers.map((customer) => (
                    <tr key={customer.id}>
                      <td><span className="product-code">{customer.code}</span></td>
                      <td className="product-name">{customer.name}{customer.contactName ? <><br /><small>{customer.contactName}</small></> : null}</td>
                      <td>{customer.typeLabel || customerTypeLabels[customer.type] || customer.type}</td>
                      <td>{customer.phone || '—'}{customer.city ? <><br /><small>{customer.city}</small></> : null}</td>
                      <td className="price-cell">{customer.creditLimit > 0 ? <>{money(customer.creditLimit)} <small>تومان</small></> : 'نقدی'}</td>
                      <td>{money(customer.paymentTermsDays)} روز</td>
                      <td>{customer.priceListName || 'پیش‌فرض / قیمت پایه'}</td>
                      <td className="price-cell">{money(customer.balance)} / {money(customer.availableCredit)} <small>تومان</small></td>
                      <td>
                        <span className={`status ${customer.isActive ? 'status-active' : 'status-inactive'}`}>
                          <i /> {customer.isActive ? 'فعال' : 'غیرفعال'}
                        </span>
                      </td>
                      <td>
                        <div className="row-actions">
                          {can('customers.update') && <button title="ویرایش" onClick={() => openEditCustomer(customer)}>✎</button>}
                          {can('customers.activate') && <button title={customer.isActive ? 'غیرفعال‌کردن' : 'فعال‌کردن'} onClick={() => toggleCustomerActive(customer)}>{customer.isActive ? '⊘' : '✓'}</button>}
                          {can('customers.delete') && <button title="حذف" className="delete-action" onClick={() => deleteCustomer(customer)}>⌫</button>}
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="table-footer">
              <span>نمایش {money(customers.length)} مشتری</span>
              <span className={apiConnected ? "connected" : "connection-error"}><i /> {apiConnected === null ? "در حال بررسی اتصال" : apiConnected ? "اتصال به سامانه برقرار است" : "اتصال به سامانه برقرار نیست"}</span>
            </div>
          </section>

          <section className="table-card">
            <div className="table-heading">
              <div>
                <h2>لیست‌های قیمت</h2>
                <span>حداکثر یک لیست پیش‌فرض فعال وجود دارد؛ لیست منتسب به مشتری حذف نمی‌شود، فقط غیرفعال می‌شود.</span>
              </div>
              <div className="table-actions">
                {can('price-lists.manage') && <button className="primary-button" onClick={openCreatePriceList}><span>＋</span> لیست قیمت جدید</button>}
              </div>
            </div>
            <div className="table-wrap">
              <table>
                <thead>
                  <tr><th>کد</th><th>نام لیست</th><th>توضیح</th><th>ردیف قیمت</th><th>مشتری منتسب</th><th>وضعیت</th><th>عملیات</th></tr>
                </thead>
                <tbody>
                  {priceLists.length === 0 ? (
                    <tr><td colSpan={7} className="empty-state">هنوز لیست قیمتی ثبت نشده است؛ قیمت فروش فعلاً از قیمت پایه‌ی کالا می‌آید.</td></tr>
                  ) : priceLists.map((list) => (
                    <tr key={list.id} className={selectedPriceListId === String(list.id) ? 'row-highlight' : ''}>
                      <td><span className="product-code">{list.code}</span></td>
                      <td className="product-name">{list.name}{list.isDefault ? <> <span className="severity-badge severity-info">پیش‌فرض</span></> : null}</td>
                      <td>{list.description || '—'}</td>
                      <td>{money(list.itemCount)}</td>
                      <td>{money(list.customerCount)}</td>
                      <td>
                        <span className={`status ${list.isActive ? 'status-active' : 'status-inactive'}`}>
                          <i /> {list.isActive ? 'فعال' : 'غیرفعال'}
                        </span>
                      </td>
                      <td>
                        <div className="row-actions">
                          <button title="ردیف‌های قیمت" onClick={() => { setSelectedPriceListId(String(list.id)); loadPriceItems(list.id).catch((err: Error) => setError(err.message)) }}>▤</button>
                          {can('price-lists.manage') && <button title="ویرایش" onClick={() => openEditPriceList(list)}>✎</button>}
                          {can('price-lists.manage') && <button title="حذف" className="delete-action" onClick={() => deletePriceList(list)}>⌫</button>}
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>

          <section className="table-card">
            <div className="table-heading">
              <div>
                <h2>ردیف‌های قیمت{selectedPriceList ? ` — ${selectedPriceList.name}` : ''}</h2>
                <span>قیمت هر واحد پایه‌ی کالا؛ بازه‌ی اثر اختیاری است و بازه‌های هم‌پوشان یک کالا در یک لیست پذیرفته نمی‌شود.</span>
              </div>
              <div className="table-actions">
                <select aria-label="انتخاب لیست قیمت" value={selectedPriceListId} onChange={(e) => { setSelectedPriceListId(e.target.value); if (e.target.value) loadPriceItems(Number(e.target.value)).catch((err: Error) => setError(err.message)); else setPriceItems([]) }}>
                  <option value="">انتخاب لیست قیمت</option>
                  {priceLists.map((list) => <option key={list.id} value={list.id}>{list.name}{list.isDefault ? ' (پیش‌فرض)' : ''}{list.isActive ? '' : ' (غیرفعال)'}</option>)}
                </select>
              </div>
            </div>
            <form className="inventory-form" onSubmit={savePriceItem}>
              <label>کالا
                <select required value={priceItemProductId} onChange={(e) => setPriceItemProductId(e.target.value)}>
                  <option value="">انتخاب کالا</option>
                  {products.filter((product) => product.isActive).map((product) => (
                    <option key={product.id} value={product.id}>{product.code} — {product.name} (قیمت پایه {money(product.price)} تومان)</option>
                  ))}
                </select>
              </label>
              <label>قیمت واحد (تومان)
                <input required type="number" min="0" step="0.01" value={priceItemUnitPrice} onChange={(e) => setPriceItemUnitPrice(e.target.value)} placeholder="مثلاً ۸۵۰۰۰" />
              </label>
              <label>شروع اثر (اختیاری)
                <input type="date" value={priceItemFrom} onChange={(e) => setPriceItemFrom(e.target.value)} />
              </label>
              <label>پایان اثر (اختیاری)
                <input type="date" value={priceItemTo} onChange={(e) => setPriceItemTo(e.target.value)} />
              </label>
              <button type="submit" className="primary-button" disabled={priceItemSaving || !selectedPriceListId}>
                {priceItemSaving ? 'در حال ثبت...' : 'ثبت ردیف قیمت'}
              </button>
            </form>
            <div className="table-wrap">
              <table>
                <thead>
                  <tr><th>کد کالا</th><th>کالا</th><th>قیمت پایه</th><th>قیمت این لیست</th><th>بازه‌ی اثر</th><th>عملیات</th></tr>
                </thead>
                <tbody>
                  {!selectedPriceListId ? (
                    <tr><td colSpan={6} className="empty-state">برای دیدن و ثبت ردیف قیمت، یک لیست قیمت انتخاب کنید.</td></tr>
                  ) : priceItems.length === 0 ? (
                    <tr><td colSpan={6} className="empty-state">در این لیست هنوز ردیف قیمتی نیست؛ کالاهای بدون ردیف با قیمت پایه فروخته می‌شوند.</td></tr>
                  ) : priceItems.map((item) => (
                    <tr key={item.id}>
                      <td><span className="product-code">{item.productCode}</span></td>
                      <td className="product-name">{item.productName}{item.unit ? <><br /><small>واحد پایه: {item.unit}</small></> : null}</td>
                      <td className="price-cell">{money(item.basePrice ?? 0)} <small>تومان</small></td>
                      <td className="price-cell">{money(item.unitPrice)} <small>تومان</small></td>
                      <td>{item.effectiveFrom || item.effectiveTo
                        ? `${item.effectiveFrom ? new Date(item.effectiveFrom).toLocaleDateString('fa-IR') : 'از ابتدا'} تا ${item.effectiveTo ? new Date(item.effectiveTo).toLocaleDateString('fa-IR') : 'بی‌پایان'}`
                        : 'همیشه'}</td>
                      <td>
                        <div className="row-actions">
                          {can('price-lists.manage') && <button title="حذف ردیف" className="delete-action" onClick={() => deletePriceItem(item)}>⌫</button>}
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </section>
        </section> : <section className="page-content">
        <div className="page-heading"><div><div className="eyebrow">لیست‌ها</div><h1>انبار و موجودی</h1><p>موجودی لحظه‌ای، هشدار کمبود و ثبت ورود یا خروج کالا.</p></div></div>
        {error && <div className="alert">{error}</div>}
        <section className="stats-grid">
          <article className="stat-card"><div className="stat-icon violet">▣</div><div><span>اقلام انبار</span><strong>{money(inventory.length)}</strong></div></article>
          <article className="stat-card"><div className="stat-icon orange">!</div><div><span>کمبود موجودی</span><strong>{money(inventory.filter(x => x.isLowStock).length)}</strong></div></article>
          <article className="stat-card"><div className="stat-icon green">↻</div><div><span>گردش‌های اخیر</span><strong>{money(movements.length)}</strong></div></article>
        </section>
        <section className="table-card" id="inventory-alerts"><div className="table-heading"><div><h2>هشدارهای انبار</h2><span>{alertReport ? `نزدیک انقضا تا ${money(alertReport.thresholds.nearExpiryDays)} روز، رزرو در آستانه انقضا تا ${money(alertReport.thresholds.reservationExpiringWithinHours)} ساعت و انتقال در راه بیش از ${money(alertReport.thresholds.transferStaleDays)} روز بررسی می‌شود.` : 'نزدیک انقضا، منقضی تعیین‌تکلیف‌نشده، کمبود موجودی قابل فروش، رزرو در آستانه انقضا و انتقال در راه طولانی.'}</span></div><div className="table-actions"><select aria-label="فیلتر نوع هشدار" value={alertTypeFilter} onChange={e=>setAlertTypeFilter(e.target.value)}><option value="">همه هشدارها</option>{Object.entries(alertTypeLabels).map(([type, label])=><option key={type} value={type}>{label}{alertReport ? ` (${money(alertReport.countsByType[type] ?? 0)})` : ''}</option>)}</select><button className="refresh-button" title="به‌روزرسانی هشدارها" onClick={()=>loadAlerts()}>↻</button></div></div>
          {alertReport && <div className="alert-summary">
            <span className="severity-badge severity-critical">بحرانی: {money(alertReport.countsBySeverity.critical ?? 0)}</span>
            <span className="severity-badge severity-warning">هشدار: {money(alertReport.countsBySeverity.warning ?? 0)}</span>
            <span className="severity-badge severity-info">اطلاع: {money(alertReport.countsBySeverity.info ?? 0)}</span>
            {Object.entries(alertTypeLabels).map(([type, label])=><span key={type} className="alert-count-chip">{label}: {money(alertReport.countsByType[type] ?? 0)}</span>)}
          </div>}
          {alertsLoading && !alertReport ? <div className="empty-state">در حال دریافت هشدارها…</div>
            : alertsError ? <div className="alert">{alertsError} <button className="text-button" onClick={()=>loadAlerts()}>تلاش دوباره</button></div>
            : !alertReport || alertReport.alerts.length === 0 ? <div className="empty-state"><strong>هشداری وجود ندارد</strong><span>موجودی، انقضا، رزروها و انتقال‌ها در وضعیت عادی‌اند.</span></div>
            : visibleAlerts.length === 0 ? <div className="empty-state">هشداری از این نوع وجود ندارد.</div>
            : <div className="table-wrap"><table><thead><tr><th>شدت</th><th>نوع هشدار</th><th>شرح</th><th>مقدار / موعد</th><th>عملیات</th></tr></thead><tbody>{visibleAlerts.map((alert, index)=><tr key={`${alert.type}-${alert.warehouseId ?? ''}-${alert.productId ?? ''}-${alert.stockBatchId ?? ''}-${alert.reservationId ?? ''}-${alert.transferId ?? ''}-${index}`}><td><span className={`severity-badge severity-${alert.severity}`}>{alert.severityLabel}</span></td><td>{alert.typeLabel}</td><td><strong>{alert.title}</strong><br/><span>{alert.message}</span>{alert.items && alert.items.length > 0 ? <>{alert.items.map(item=><div key={`${item.productId}-${item.stockBatchId ?? ''}`}><small>{item.productCode} — {item.productName}{item.batchCode ? ` / بچ ${item.batchCode}` : ''}: {money(item.quantity)} {item.unit || ''}</small></div>)}</> : null}</td><td>{alert.type === 'LowAvailableStock' ? <>قابل فروش {money(alert.availableQuantity ?? 0)} از حداقل {money(alert.minimumQuantity ?? 0)} {alert.unit || ''}<br/><small>فیزیکی {money(alert.physicalQuantity ?? 0)}، رزروشده {money(alert.reservedQuantity ?? 0)}{(alert.expiredQuantity ?? 0) > 0 ? `، منقضی ${money(alert.expiredQuantity ?? 0)}` : ''}</small></> : alert.type === 'ReservationExpiring' ? <>{money(alert.remainingQuantity ?? 0)} {alert.unit || ''}<br/><small>{alert.reservationExpiresAt ? new Date(alert.reservationExpiresAt).toLocaleString('fa-IR') : ''}</small></> : alert.type === 'StaleTransfer' ? <>{money(alert.remainingQuantity ?? 0)} {alert.unit || ''} باقی‌مانده<br/><small>{alert.fromWarehouseName || '—'} ← {alert.toWarehouseName || '—'}{alert.ageDays !== null && alert.ageDays !== undefined ? `، ${money(Math.round(alert.ageDays))} روز در راه` : ''}</small></> : <>{money(alert.quantity ?? 0)} {alert.unit || ''}<br/><small>{alert.expiryDate ? `انقضا ${new Date(alert.expiryDate).toLocaleDateString('fa-IR')}` : ''}{alert.daysToExpiry !== null && alert.daysToExpiry !== undefined ? (alert.daysToExpiry >= 0 ? `، ${money(alert.daysToExpiry)} روز مانده` : `، ${money(-alert.daysToExpiry)} روز گذشته`) : ''}</small></>}</td><td><button className="text-button" onClick={()=>openAlertTarget(alert)}>مشاهده</button></td></tr>)}</tbody></table></div>}
        </section>
        {can('finance.alerts.view') && <FinanceAlertsPanel onNavigate={(target: DashboardTarget) => setActivePage(target)} />}
        <section className="table-card"><div className="table-heading"><div><h2>رسید بچ‌محور</h2><span>ورود کالا با کد بچ و تاریخ انقضا؛ خروج‌ها به روش FEFO از نزدیک‌ترین انقضا برداشته می‌شوند.</span></div></div>
          <form className="inventory-form" onSubmit={saveReceipt}>
            <label>کالا<select required value={receiptProductId} onChange={e => { setReceiptProductId(e.target.value); setReceiptUnit('') }}><option value="">انتخاب کالا</option>{products.filter(p=>p.isActive).map(p=><option key={p.id} value={p.id}>{p.code} — {p.name}</option>)}</select></label>
            <label>انبار<select value={receiptWarehouseId} onChange={e=>setReceiptWarehouseId(e.target.value)}><option value="">انبار اصلی (پیش‌فرض)</option>{warehouses.filter(w=>w.isActive && w.type !== 'Transit').map(w=><option key={w.id} value={w.id}>{w.name}</option>)}</select></label>
            <label>مقدار<input required type="number" min="0.001" step="0.001" value={receiptQuantity} onChange={e=>setReceiptQuantity(e.target.value)} /></label>
            <label>واحد<select value={receiptUnit} onChange={e=>setReceiptUnit(e.target.value)}><option value="">{receiptProduct ? receiptProduct.unit : 'واحد پایه'}</option>{(receiptProduct?.unitConversions ?? []).map(c=><option key={c.unitName} value={c.unitName}>{c.unitName} (هر واحد {money(c.factorToBase)} {receiptProduct?.unit})</option>)}</select></label>
            {receiptProduct?.trackBatch && <label>کد بچ *<input required maxLength={100} value={receiptBatchCode} onChange={e=>setReceiptBatchCode(e.target.value)} placeholder="مثلاً LOT-1405-01" /></label>}
            {receiptProduct?.trackBatch && <label>تاریخ تولید<input type="date" value={receiptProductionDate} onChange={e=>setReceiptProductionDate(e.target.value)} /></label>}
            {receiptProduct?.trackExpiry && <label>تاریخ انقضا *<input required type="date" value={receiptExpiryDate} onChange={e=>setReceiptExpiryDate(e.target.value)} /></label>}
            <label>هزینه واحد (تومان)<input type="number" min="0" step="0.01" value={receiptUnitCost} onChange={e=>setReceiptUnitCost(e.target.value)} placeholder="اختیاری" /></label>
            <label>شرح<input maxLength={500} value={receiptDescription} onChange={e=>setReceiptDescription(e.target.value)} placeholder="اختیاری؛ برای کالای منقضی به قرنطینه الزامی" /></label>
            {can('inventory.receive') && <button className="primary-button" disabled={receiptSaving || products.filter(p=>p.isActive).length===0}>{receiptSaving ? 'در حال ثبت…' : 'ثبت رسید'}</button>}
          </form>
        </section>
        <section className="table-card"><div className="table-heading"><div><h2>ثبت ورود / خروج</h2><span>ثبت گردش، موجودی را به‌روزرسانی می‌کند.</span></div></div>
          <form className="inventory-form" onSubmit={saveMovement}>{products.every(p=>!p.isActive) && <div className="alert">برای ثبت گردش، ابتدا یک کالای فعال ایجاد کنید.</div>}
            <label>کالا<select required value={movementProductId} onChange={e => setMovementProductId(e.target.value)}><option value="">انتخاب کالا</option>{products.filter(p=>p.isActive).map(p=><option key={p.id} value={p.id}>{p.code} — {p.name}</option>)}</select></label>
            <label>انبار<select value={movementWarehouseId} onChange={e=>setMovementWarehouseId(e.target.value)}><option value="">انبار اصلی (پیش‌فرض)</option>{warehouses.filter(w=>w.isActive && w.type !== 'Transit' && (movementType === 'in' || w.type === 'Main')).map(w=><option key={w.id} value={w.id}>{w.name}</option>)}</select></label>
            <label>نوع گردش<select value={movementType} onChange={e=>setMovementType(e.target.value as 'in'|'out')}><option value="in">ورود به انبار</option><option value="out">خروج از انبار</option></select></label>
            <label>مقدار<input required type="number" min="0.001" step="0.001" value={movementQuantity} onChange={e=>setMovementQuantity(e.target.value)} /></label>
            <label>شرح<input maxLength={500} value={movementDescription} onChange={e=>setMovementDescription(e.target.value)} placeholder="اختیاری" /></label>
            {movementType === 'out' && fefoPreview(movementFefo, movementFefoLoading, movementFefoError)}
            <button className="secondary-button" type="button" onClick={()=>{setMovementProductId('');setMovementType('in');setMovementQuantity('');setMovementDescription('');setError('')}}>پاک‌کردن فرم</button>{can('inventory.adjust') && <button className="primary-button" disabled={movementSaving || products.filter(p=>p.isActive).length===0}>{movementSaving ? 'در حال ثبت…' : 'ثبت گردش'}</button>}
          </form>
        </section>
        <section className="table-card" id="inventory-status"><div className="table-heading"><div><h2>وضعیت موجودی</h2><span>{money(visibleInventory.length)} قلم نمایش داده می‌شود</span></div><div className="table-actions"><input aria-label="جست‌وجوی موجودی" placeholder="جست‌وجوی کد یا نام کالا" value={inventorySearch} onChange={e=>setInventorySearch(e.target.value)}/><label className="low-stock-filter"><input type="checkbox" checked={onlyLowStock} onChange={e=>setOnlyLowStock(e.target.checked)}/> فقط کمبودها</label><select aria-label="مرتب‌سازی موجودی" value={inventorySort} onChange={e=>setInventorySort(e.target.value as 'name'|'quantity')}><option value="name">مرتب‌سازی نام</option><option value="quantity">کمترین موجودی</option></select><button className="refresh-button" onClick={()=>{setLoading(true);loadInventory().catch((err:Error)=>setError(err.message)).finally(()=>setLoading(false))}}>↻</button></div></div>
          <div className="table-wrap"><table><thead><tr><th>کد</th><th>کالا</th><th>گروه</th><th>موجودی فیزیکی</th><th>رزروشده</th><th>قابل فروش</th><th>حداقل</th><th>واحد</th><th>وضعیت</th><th>تنظیم حداقل</th></tr></thead><tbody>{loading ? <tr><td colSpan={10} className="empty-state">در حال دریافت…</td></tr> : visibleInventory.length === 0 ? <tr><td colSpan={10} className="empty-state">موردی با این فیلتر پیدا نشد.</td></tr> : visibleInventory.map(row=><tr key={row.productId} className={highlight.productId === row.productId ? 'row-highlight' : ''}><td>{row.code}</td><td className="product-name">{row.name}</td><td>{row.category||'—'}</td><td>{money(row.quantity)}</td><td>{money(row.reservedQuantity)}</td><td>{money(row.availableQuantity)}</td><td>{money(row.minimumQuantity)}</td><td>{row.unit}</td><td><span className={`status ${row.isLowStock?'status-inactive':'status-active'}`}><i/>{row.isLowStock?'کمبود':'مناسب'}</span></td><td><div className="minimum-editor"><input aria-label={`حداقل موجودی ${row.name}`} type="number" min="0" step="0.001" value={minimumDrafts[row.productId] ?? String(row.minimumQuantity)} onChange={e=>setMinimumDrafts(previous=>({...previous,[row.productId]:e.target.value}))}/>{can('inventory.minimum.update') && <button className="text-button" onClick={()=>saveMinimum(row.productId,row.minimumQuantity)}>ذخیره</button>}</div></td></tr>)}</tbody></table></div>
        </section>
        <section className="table-card" id="batch-inventory"><div className="table-heading"><div><h2>موجودی به تفکیک بچ</h2><span>مانده هر بچ در هر انبار به ترتیب FEFO (نزدیک‌ترین انقضا اول)؛ بچ نزدیک انقضا با هشدار و بچ منقضی غیرقابل فروش است.</span></div><div className="table-actions"><label className="low-stock-filter"><input type="checkbox" checked={onlyExpiryBalances} onChange={e=>setOnlyExpiryBalances(e.target.checked)}/> فقط نزدیک انقضا / منقضی</label><select aria-label="فیلتر انبار" value={warehouseFilter} onChange={e=>setWarehouseFilter(e.target.value)}><option value="">همه انبارها</option>{warehouses.map(w=><option key={w.id} value={w.id}>{w.name}</option>)}</select></div></div>
          {(() => { const daysOf = (b: Balance) => b.expiryDate ? Math.ceil((new Date(b.expiryDate).getTime() - new Date(new Date().toDateString()).getTime()) / 86400000) : null; const visible = balances.filter(b=>!warehouseFilter || b.warehouseId===Number(warehouseFilter)).filter(b=>{ if (!onlyExpiryBalances) return true; const days = daysOf(b); return b.quantity > 0 && days !== null && days <= nearExpiryAlertDays }).sort((a, b) => { const da = daysOf(a); const db = daysOf(b); if (da === null && db === null) return a.productName.localeCompare(b.productName, 'fa'); if (da === null) return 1; if (db === null) return -1; return da - db }); return <div className="table-wrap"><table><thead><tr><th>انبار</th><th>کالا</th><th>کد بچ</th><th>تاریخ تولید</th><th>تاریخ انقضا</th><th>موجودی فیزیکی</th><th>رزروشده</th><th>قابل فروش</th><th>وضعیت</th></tr></thead><tbody>{visible.length===0 ? <tr><td colSpan={9} className="empty-state">{onlyExpiryBalances ? 'بچ نزدیک انقضا یا منقضی با موجودی وجود ندارد.' : 'مانده‌ای برای نمایش وجود ندارد.'}</td></tr> : visible.map(b=>{ const days = daysOf(b); const expired = days !== null && days < 0; const near = days !== null && days >= 0 && days <= nearExpiryAlertDays; return <tr key={b.id} className={highlight.balanceKey === `${b.warehouseId}:${b.productId}:${b.stockBatchId}` ? 'row-highlight' : ''}><td>{b.warehouseName}</td><td className="product-name">{b.productCode} — {b.productName}</td><td>{b.isLegacyBatch ? 'قدیمی' : b.batchCode}{b.isReturnBatch ? ' (مرجوعی)' : ''}</td><td>{b.productionDate ? new Date(b.productionDate).toLocaleDateString('fa-IR') : '—'}</td><td>{b.expiryDate ? new Date(b.expiryDate).toLocaleDateString('fa-IR') : '—'}{days !== null ? <><br/><small>{expired ? `${money(-days)} روز از انقضا گذشته` : `${money(days)} روز مانده`}</small></> : null}</td><td>{money(b.quantity)} {b.unit}</td><td>{money(b.reservedQuantity)}</td><td>{money(expired ? 0 : b.availableQuantity)} {b.unit}</td><td>{b.warehouseType === 'Quarantine' && <span className="status status-inactive"><i/>قرنطینه — غیرقابل فروش</span>}{b.warehouseType === 'Transit' && <span className="status status-inactive"><i/>در راه — غیرقابل فروش</span>}{expired ? <span className="severity-badge severity-critical">منقضی</span> : near && b.quantity > 0 ? <span className="severity-badge severity-warning">نزدیک انقضا ({money(days ?? 0)} روز)</span> : b.warehouseType === 'Main' ? <span className="status status-active"><i/>سالم</span> : null}</td></tr> })}</tbody></table></div> })()}
        </section>
        <section className="table-card" id="reservations"><div className="table-heading"><div><h2>رزرو موجودی</h2><span>کنارگذاشتن کالا برای سفارش با تخصیص FEFO؛ مهلت پیش‌فرض رزرو ۴۸ ساعت است و پس از آن موجودی خودکار آزاد می‌شود.</span></div></div>
          <form className="inventory-form" onSubmit={saveReservation}>
            <label>کالا<select required value={reservationProductId} onChange={e => { setReservationProductId(e.target.value); setReservationUnit('') }}><option value="">انتخاب کالا</option>{products.filter(p=>p.isActive).map(p=><option key={p.id} value={p.id}>{p.code} — {p.name}</option>)}</select></label>
            <label>انبار<select value={reservationWarehouseId} onChange={e=>setReservationWarehouseId(e.target.value)}><option value="">انبار اصلی (پیش‌فرض)</option>{warehouses.filter(w=>w.isActive && w.type === 'Main').map(w=><option key={w.id} value={w.id}>{w.name}</option>)}</select></label>
            <label>مقدار<input required type="number" min="0.001" step="0.001" value={reservationQuantity} onChange={e=>setReservationQuantity(e.target.value)} /></label>
            <label>واحد<select value={reservationUnit} onChange={e=>setReservationUnit(e.target.value)}><option value="">{reservationProduct ? reservationProduct.unit : 'واحد پایه'}</option>{(reservationProduct?.unitConversions ?? []).map(c=><option key={c.unitName} value={c.unitName}>{c.unitName} (هر واحد {money(c.factorToBase)} {reservationProduct?.unit})</option>)}</select></label>
            <label>شماره سفارش (اختیاری)<input type="number" min="1" step="1" value={reservationReference} onChange={e=>setReservationReference(e.target.value)} placeholder="جای‌نگهدارنده تا ساخت ماژول سفارش" /></label>
            {fefoPreview(reservationFefo, reservationFefoLoading, reservationFefoError)}
            {can('reservations.create') && <button className="primary-button" disabled={reservationSaving || products.filter(p=>p.isActive).length===0}>{reservationSaving ? 'در حال ثبت…' : 'ثبت رزرو'}</button>}
          </form>
          <div className="table-wrap"><table><thead><tr><th>شماره</th><th>انبار</th><th>سند مرجع</th><th>وضعیت</th><th>مهلت</th><th>تخصیص بچ‌ها</th><th>عملیات</th></tr></thead><tbody>{reservations.length===0 ? <tr><td colSpan={7} className="empty-state">رزروی ثبت نشده است.</td></tr> : reservations.map(r=><tr key={r.id} className={highlight.reservationId === r.id ? 'row-highlight' : ''}><td>{money(r.id)}</td><td>{r.warehouseName || '—'}</td><td>{r.referenceId ? `${r.referenceType || 'سند'} ${money(r.referenceId)}` : '—'}</td><td><span className={`status ${r.status==='Active' || r.status==='PartiallyConsumed' ? 'status-active' : 'status-inactive'}`}><i/>{r.statusLabel}</span></td><td>{reservationExpiryLabel(r)}<br/><small>{new Date(r.expiresAt).toLocaleString('fa-IR')}</small></td><td>{r.allocations.map(a=><div key={a.id}>{a.productCode} — {a.productName} / بچ {a.batchCode || '—'}{a.expiryDate ? ` (انقضا ${new Date(a.expiryDate).toLocaleDateString('fa-IR')})` : ''}: باقی‌مانده {money(a.remainingQuantity)} از {money(a.quantity)} {a.unit || ''}</div>)}</td><td>{(r.status==='Active' || r.status==='PartiallyConsumed') ? <div className="minimum-editor">{can('reservations.consume') && <button className="text-button" disabled={reservationActionId===r.id} onClick={()=>reservationAction(r,'consume')}>مصرف و خروج</button>}{can('reservations.release') && <button className="text-button" disabled={reservationActionId===r.id} onClick={()=>reservationAction(r,'release')}>آزادسازی</button>}</div> : '—'}</td></tr>)}</tbody></table></div>
        </section>
        
        <section className="table-card" id="transfers"><div className="table-heading"><div><h2>انتقال بین انبارها</h2><span>انتقال دومرحله‌ای است: ارسال، موجودی را به انبار در راه می‌برد و رسید در مقصد آن را وارد انبار مقصد می‌کند. رسید جزئی ممکن است و باقی‌مانده در راه می‌ماند؛ لغو فقط پیش از رسید ممکن است و موجودی را به مبدأ برمی‌گرداند. موجودی رزروشده قابل انتقال نیست.</span></div></div>
          <form className="inventory-form" onSubmit={saveWarehouse}>
            <label>کد انبار جدید<input maxLength={30} value={warehouseCode} onChange={e=>setWarehouseCode(e.target.value)} placeholder="مثلاً BRANCH2" /></label>
            <label>نام انبار جدید<input maxLength={200} value={warehouseName} onChange={e=>setWarehouseName(e.target.value)} placeholder="مثلاً انبار شعبه دوم" /></label>
            <label>نوع انبار<select value={warehouseType} onChange={e=>setWarehouseType(e.target.value)}><option value="Main">اصلی</option><option value="Quarantine">قرنطینه</option></select></label>
            {can('warehouses.manage') && <button className="secondary-button" disabled={warehouseSaving}>{warehouseSaving ? 'در حال ساخت…' : 'ساخت انبار'}</button>}
          </form>
          <form className="inventory-form" onSubmit={e => { e.preventDefault(); createTransfer(false) }}>
            <label>کالا<select required value={transferProductId} onChange={e => { setTransferProductId(e.target.value); setTransferUnit(''); setTransferBatchId('') }}><option value="">انتخاب کالا</option>{products.filter(p=>p.isActive).map(p=><option key={p.id} value={p.id}>{p.code} — {p.name}</option>)}</select></label>
            <label>انبار مبدأ<select value={transferFromWarehouseId} onChange={e=>{setTransferFromWarehouseId(e.target.value); setTransferBatchId('')}}><option value="">انبار اصلی (پیش‌فرض)</option>{warehouses.filter(w=>w.isActive && w.type === 'Main').map(w=><option key={w.id} value={w.id}>{w.name}</option>)}</select></label>
            <label>انبار مقصد<select required value={transferToWarehouseId} onChange={e=>setTransferToWarehouseId(e.target.value)}><option value="">انتخاب مقصد</option>{warehouses.filter(w=>w.isActive && w.type !== 'Transit').map(w=><option key={w.id} value={w.id}>{w.name}{w.type === 'Quarantine' ? ' (قرنطینه)' : ''}</option>)}</select></label>
            <label>مقدار<input required type="number" min="0.001" step="0.001" value={transferQuantity} onChange={e=>setTransferQuantity(e.target.value)} /></label>
            <label>واحد<select value={transferUnit} onChange={e=>setTransferUnit(e.target.value)}><option value="">{transferProduct ? transferProduct.unit : 'واحد پایه'}</option>{(transferProduct?.unitConversions ?? []).map(c=><option key={c.unitName} value={c.unitName}>{c.unitName} (هر واحد {money(c.factorToBase)} {transferProduct?.unit})</option>)}</select></label>
            <label>بچ (اختیاری؛ خالی = FEFO)<select value={transferBatchId} onChange={e=>setTransferBatchId(e.target.value)}><option value="">تخصیص خودکار FEFO</option>{transferSourceBalances.map(b=><option key={b.id} value={b.stockBatchId}>{b.batchCode}{b.expiryDate ? ` — انقضا ${new Date(b.expiryDate).toLocaleDateString('fa-IR')}` : ''} — موجودی {money(b.quantity)} {b.unit}</option>)}</select></label>
            <label>دلیل{transferDestination?.type === 'Quarantine' ? ' قرنطینه *' : ' (اختیاری)'}<input maxLength={500} value={transferReason} onChange={e=>setTransferReason(e.target.value)} placeholder={transferDestination?.type === 'Quarantine' ? 'دلیل ورود به قرنطینه الزامی است' : 'اختیاری'} /></label>
            {can('transfers.create') && <button className="secondary-button" type="submit" disabled={transferSaving || products.filter(p=>p.isActive).length===0}>{transferSaving ? 'در حال ثبت…' : 'ثبت پیش‌نویس انتقال'}</button>}
            {can('transfers.create') && can('transfers.ship') && <button className="primary-button" type="button" disabled={transferSaving || products.filter(p=>p.isActive).length===0} onClick={() => createTransfer(true)}>{transferSaving ? 'در حال ثبت…' : 'ثبت و ارسال به انبار در راه'}</button>}
          </form>
          <div className="table-wrap"><table><thead><tr><th>شماره</th><th>مسیر</th><th>وضعیت</th><th>خط‌ها و رسید</th><th>عملیات</th></tr></thead><tbody>{transfers.length===0 ? <tr><td colSpan={5} className="empty-state">انتقالی ثبت نشده است.</td></tr> : transfers.map(t=><tr key={t.id} className={highlight.transferId === t.id ? 'row-highlight' : ''}><td>{money(t.id)}<br/><small>{new Date(t.createdAt).toLocaleString('fa-IR')}</small></td><td>{t.fromWarehouseName || '—'} ← {t.transitWarehouseName ? `${t.transitWarehouseName} ← ` : ''}{t.toWarehouseName || '—'}{t.reason ? <><br/><small>دلیل: {t.reason}</small></> : null}</td><td><span className={`status ${t.status==='Received' ? 'status-active' : 'status-inactive'}`}><i/>{t.statusLabel}</span></td><td>{t.lines.map(l=><div key={l.id}>{l.productCode} — {l.productName} / بچ {l.batchCode || '—'}{l.expiryDate ? ` (انقضا ${new Date(l.expiryDate).toLocaleDateString('fa-IR')})` : ''}: ارسال {money(l.quantity)}، دریافتی {money(l.receivedQuantity)}{l.shortageQuantity > 0 ? `، کسری ${money(l.shortageQuantity)}` : ''}، باقی‌مانده {money(l.remainingQuantity)} {l.unit || ''}{(t.status==='InTransit' || t.status==='PartiallyReceived') && l.remainingQuantity > 0 ? <span className="minimum-editor"> <input aria-label={`مقدار دریافتی خط ${l.id}`} type="number" min="0" step="0.001" placeholder="دریافتی" value={receiveDrafts[l.id]?.quantity ?? String(l.remainingQuantity)} onChange={e=>setReceiveDrafts(previous=>({...previous,[l.id]:{quantity:e.target.value,shortage:previous[l.id]?.shortage ?? ''}}))} /> <input aria-label={`کسری خط ${l.id}`} type="number" min="0" step="0.001" placeholder="کسری" value={receiveDrafts[l.id]?.shortage ?? ''} onChange={e=>setReceiveDrafts(previous=>({...previous,[l.id]:{quantity:previous[l.id]?.quantity ?? String(l.remainingQuantity),shortage:e.target.value}}))} /></span> : null}</div>)}{(t.status==='InTransit' || t.status==='PartiallyReceived') ? <div className="minimum-editor"><input aria-label={`دلیل کسری انتقال ${t.id}`} maxLength={500} placeholder="دلیل کسری (اگر کسری دارید الزامی است)" value={shortageReasons[t.id] ?? ''} onChange={e=>setShortageReasons(previous=>({...previous,[t.id]:e.target.value}))} /></div> : null}</td><td><div className="minimum-editor">{t.status==='Draft' && can('transfers.ship') && <button className="text-button" disabled={transferActionId===t.id} onClick={()=>transferAction(t,'ship')}>ارسال</button>}{(t.status==='InTransit' || t.status==='PartiallyReceived') && can('transfers.receive') && <button className="text-button" disabled={transferActionId===t.id} onClick={()=>receiveTransfer(t)}>ثبت رسید</button>}{(t.status==='Draft' || (t.status==='InTransit' && t.lines.every(l=>l.receivedQuantity===0 && l.shortageQuantity===0))) && can('transfers.cancel') && <button className="text-button" disabled={transferActionId===t.id} onClick={()=>transferAction(t,'cancel')}>لغو</button>}{t.status==='Received' || t.status==='Cancelled' ? '—' : null}</div></td></tr>)}</tbody></table></div>
        </section>
        <section className="table-card"><div className="table-heading"><div><h2>قرنطینه و مرجوعی</h2><span>مرجوعی مشتری و کالای آسیب‌دیده اول وارد قرنطینه می‌شود و آنجا قابل فروش و رزرو نیست. پس از بررسی، کالای سالم و منقضی‌نشده با دلیل به انبار اصلی برمی‌گردد.</span></div></div>
          <form className="inventory-form" onSubmit={saveQuarantineReturn}>
            <label>کالا<select required value={returnProductId} onChange={e => { setReturnProductId(e.target.value); setReturnUnit(''); setReturnBatchId('') }}><option value="">انتخاب کالا</option>{products.filter(p=>p.isActive).map(p=><option key={p.id} value={p.id}>{p.code} — {p.name}</option>)}</select></label>
            <label>مقدار<input required type="number" min="0.001" step="0.001" value={returnQuantity} onChange={e=>setReturnQuantity(e.target.value)} /></label>
            <label>واحد<select value={returnUnit} onChange={e=>setReturnUnit(e.target.value)}><option value="">{returnProduct ? returnProduct.unit : 'واحد پایه'}</option>{(returnProduct?.unitConversions ?? []).map(c=><option key={c.unitName} value={c.unitName}>{c.unitName} (هر واحد {money(c.factorToBase)} {returnProduct?.unit})</option>)}</select></label>
            {returnProduct?.trackBatch && <label>بچ اصلی (اگر مشخص است)<select value={returnBatchId} onChange={e=>setReturnBatchId(e.target.value)}><option value="">بچ اصلی مشخص نیست</option>{balances.filter(b=>b.productId===Number(returnProductId)).map(b=><option key={`${b.warehouseId}-${b.stockBatchId}`} value={b.stockBatchId}>{b.batchCode}{b.expiryDate ? ` — انقضا ${new Date(b.expiryDate).toLocaleDateString('fa-IR')}` : ''} ({b.warehouseName})</option>)}</select></label>}
            {returnProduct?.trackBatch && !returnBatchId && <label>کد بچ مرجوعی *<input required maxLength={100} value={returnBatchCode} onChange={e=>setReturnBatchCode(e.target.value)} placeholder="مثلاً RET-1405-01" /></label>}
            {returnProduct?.trackExpiry && !returnBatchId && <label>تاریخ انقضای اعلامی *<input required type="date" value={returnExpiryDate} onChange={e=>setReturnExpiryDate(e.target.value)} /></label>}
            <label>دلیل قرنطینه *<input required maxLength={500} value={returnReason} onChange={e=>setReturnReason(e.target.value)} placeholder="مرجوعی، آسیب، مشکوک…" /></label>
            <label>شماره سفارش اصلی (اختیاری)<input type="number" min="1" step="1" value={returnReference} onChange={e=>setReturnReference(e.target.value)} placeholder="جای‌نگهدارنده تا ساخت ماژول فروش" /></label>
            {can('quarantine.return') && <button className="primary-button" disabled={returnSaving || products.filter(p=>p.isActive).length===0}>{returnSaving ? 'در حال ثبت…' : 'ثبت ورود به قرنطینه'}</button>}
          </form>
          <div className="table-wrap"><table><thead><tr><th>انبار</th><th>کالا</th><th>بچ</th><th>تاریخ انقضا</th><th>موجودی قرنطینه</th><th>قابل فروش</th></tr></thead><tbody>{quarantineBalances.length===0 ? <tr><td colSpan={6} className="empty-state">موجودی‌ای در قرنطینه نیست.</td></tr> : quarantineBalances.map(b=><tr key={b.id}><td>{b.warehouseName}</td><td className="product-name">{b.productCode} — {b.productName}</td><td>{b.batchCode}{b.isReturnBatch ? ' (مرجوعی)' : ''}</td><td>{b.expiryDate ? new Date(b.expiryDate).toLocaleDateString('fa-IR') : '—'}</td><td>{money(b.quantity)} {b.unit}</td><td>{money(b.availableQuantity)} {b.unit}</td></tr>)}</tbody></table></div>
          <form className="inventory-form" onSubmit={saveRelease}>
            <label>قلم قرنطینه<select required value={releaseBalanceKey} onChange={e=>setReleaseBalanceKey(e.target.value)}><option value="">انتخاب قلم قرنطینه</option>{quarantineBalances.map(b=><option key={b.id} value={balanceKeyOf(b)}>{b.productCode} — {b.productName} / بچ {b.batchCode} — موجودی {money(b.quantity)} {b.unit}</option>)}</select></label>
            <label>مقدار برگشت<input required type="number" min="0.001" step="0.001" value={releaseQuantity} onChange={e=>setReleaseQuantity(e.target.value)} /></label>
            <label>نتیجه بررسی و دلیل *<input required maxLength={500} value={releaseReason} onChange={e=>setReleaseReason(e.target.value)} placeholder="مثلاً بررسی شد؛ سالم و قابل فروش است" /></label>
            {can('quarantine.release') && <button className="primary-button" disabled={releaseSaving || quarantineBalances.length===0}>{releaseSaving ? 'در حال ثبت…' : 'برگشت به انبار اصلی'}</button>}
          </form>
        </section>
        <section className="table-card"><div className="table-heading"><div><h2>سند حذف آسیب / انقضا</h2><span>خروج کالای منقضی یا آسیب‌دیده از موجودی فیزیکی فقط با این سند و ذکر دلیل انجام می‌شود؛ از قرنطینه یا انبار اصلی. مقدار رزروشده قابل حذف نیست.</span></div></div>
          <form className="inventory-form" onSubmit={saveWriteOff}>
            <label>انبار<select value={writeOffWarehouseId} onChange={e=>{setWriteOffWarehouseId(e.target.value); setWriteOffBalanceKey('')}}><option value="">همه انبارهای اصلی و قرنطینه</option>{warehouses.filter(w=>w.isActive && w.type !== 'Transit').map(w=><option key={w.id} value={w.id}>{w.name}</option>)}</select></label>
            <label>قلم موجودی<select required value={writeOffBalanceKey} onChange={e=>setWriteOffBalanceKey(e.target.value)}><option value="">انتخاب کالا و بچ</option>{writeOffBalances.map(b=><option key={b.id} value={balanceKeyOf(b)}>{b.warehouseName} / {b.productCode} — {b.productName} / بچ {b.batchCode}{b.expiryDate ? ` — انقضا ${new Date(b.expiryDate).toLocaleDateString('fa-IR')}` : ''} — موجودی {money(b.quantity)} {b.unit}</option>)}</select></label>
            <label>نوع سند حذف<select value={writeOffKind} onChange={e=>setWriteOffKind(e.target.value)}><option value="Damage">حذف آسیب</option><option value="Expiry">حذف انقضا</option></select></label>
            <label>مقدار<input required type="number" min="0.001" step="0.001" value={writeOffQuantity} onChange={e=>setWriteOffQuantity(e.target.value)} /></label>
            <label>دلیل *<input required maxLength={500} value={writeOffReason} onChange={e=>setWriteOffReason(e.target.value)} placeholder="دلیل حذف از موجودی" /></label>
            {can('inventory.writeoff') && <button className="primary-button" disabled={writeOffSaving || writeOffBalances.length===0}>{writeOffSaving ? 'در حال ثبت…' : 'ثبت سند حذف'}</button>}
          </form>
        </section>
        <section className="table-card"><div className="table-heading"><div><h2>آخرین گردش‌های انبار</h2><span>{money(visibleMovements.length)} رویداد</span></div><select aria-label="فیلتر نوع گردش" value={movementFilter} onChange={e=>setMovementFilter(e.target.value as 'all'|'in'|'out')}><option value="all">همه گردش‌ها</option><option value="in">ورودها</option><option value="out">خروج‌ها</option></select></div><div className="table-wrap"><table><thead><tr><th>زمان</th><th>کد کالا</th><th>کالا</th><th>انبار / بچ</th><th>نوع</th><th>مقدار</th><th>مانده</th><th>شرح</th></tr></thead><tbody>{visibleMovements.length === 0 ? <tr><td colSpan={8} className="empty-state">گردشی برای نمایش وجود ندارد.</td></tr> : visibleMovements.map(m=><tr key={m.id}><td>{new Date(m.createdAt).toLocaleString('fa-IR')}</td><td>{m.productCode}</td><td>{m.productName}</td><td>{m.warehouseName || '—'}{m.batchCode ? ` / ${m.batchCode}` : ''}</td><td>{movementTypeLabel(m.movementType)} ({m.type==='in'?'ورود':'خروج'})</td><td>{money(m.quantity)} {m.unit}</td><td>{money(m.balanceAfter)} {m.unit}</td><td>{m.description||'—'}</td></tr>)}</tbody></table></div></section>
      </section>}
        </Suspense>
      </main>

      {customerModalOpen && (
        <div className="modal-backdrop" onMouseDown={(event) => {
          if (event.target === event.currentTarget) setCustomerModalOpen(false)
        }}>
          <section className="product-modal">
            <div className="modal-heading">
              <div>
                <h2>{editingCustomerId ? 'ویرایش مشتری' : 'ثبت مشتری جدید'}</h2>
                <p>سقف اعتبار صفر یعنی فروش نقدی؛ مهلت پرداخت، موعد فاکتورهای مشتری را می‌سازد.</p>
              </div>
              <button className="close-button" onClick={() => setCustomerModalOpen(false)}>×</button>
            </div>
            <form onSubmit={saveCustomer}>
              <div className="form-grid">
                <label>کد مشتری <b>*</b>
                  <input required maxLength={50} value={customerForm.code} onChange={(e) => setCustomerForm({ ...customerForm, code: e.target.value })} placeholder="مثلاً C-001" />
                </label>
                <label>نام مشتری <b>*</b>
                  <input required maxLength={200} value={customerForm.name} onChange={(e) => setCustomerForm({ ...customerForm, name: e.target.value })} placeholder="نام فروشگاه یا شرکت" />
                </label>
                <label>نوع مشتری
                  <select value={customerForm.type} onChange={(e) => setCustomerForm({ ...customerForm, type: e.target.value })}>
                    {Object.entries(customerTypeLabels).map(([value, label]) => <option key={value} value={value}>{label}</option>)}
                  </select>
                </label>
                <label>نام رابط
                  <input maxLength={200} value={customerForm.contactName} onChange={(e) => setCustomerForm({ ...customerForm, contactName: e.target.value })} placeholder="اختیاری" />
                </label>
                <label>تلفن تماس
                  <input maxLength={30} dir="ltr" value={customerForm.phone} onChange={(e) => setCustomerForm({ ...customerForm, phone: e.target.value })} placeholder="09..." />
                </label>
                <label>شهر
                  <input maxLength={100} value={customerForm.city} onChange={(e) => setCustomerForm({ ...customerForm, city: e.target.value })} placeholder="اختیاری" />
                </label>
                <label className="full-field">نشانی
                  <input maxLength={500} value={customerForm.address} onChange={(e) => setCustomerForm({ ...customerForm, address: e.target.value })} placeholder="اختیاری" />
                </label>
                <label>شناسه‌ی مالیاتی/اقتصادی
                  <input maxLength={50} value={customerForm.taxId} onChange={(e) => setCustomerForm({ ...customerForm, taxId: e.target.value })} placeholder="اختیاری" />
                </label>
                <label>سقف اعتبار (تومان)
                  <input type="number" min="0" step="0.01" value={customerForm.creditLimit} onChange={(e) => setCustomerForm({ ...customerForm, creditLimit: e.target.value })} />
                </label>
                <label>مهلت پرداخت (روز)
                  <input type="number" min="0" max="365" step="1" value={customerForm.paymentTermsDays} onChange={(e) => setCustomerForm({ ...customerForm, paymentTermsDays: e.target.value })} />
                </label>
                <label>لیست قیمت
                  <select value={customerForm.priceListId} onChange={(e) => setCustomerForm({ ...customerForm, priceListId: e.target.value })}>
                    <option value="">بدون لیست (پیش‌فرض / قیمت پایه)</option>
                    {priceLists.filter((list) => list.isActive || String(list.id) === customerForm.priceListId).map((list) => (
                      <option key={list.id} value={list.id}>{list.name}{list.isDefault ? ' (پیش‌فرض)' : ''}{list.isActive ? '' : ' (غیرفعال)'}</option>
                    ))}
                  </select>
                </label>
              </div>
              <label className="active-toggle">
                <input type="checkbox" checked={customerForm.isActive} onChange={(e) => setCustomerForm({ ...customerForm, isActive: e.target.checked })} />
                مشتری فعال باشد (مشتری غیرفعال سفارش تازه نمی‌گیرد)
              </label>
              {error && <div className="alert">{error}</div>}
              <div className="modal-actions">
                <button type="button" className="secondary-button" onClick={() => setCustomerModalOpen(false)}>انصراف</button>
                <button type="submit" className="primary-button" disabled={customerSaving}>
                  {customerSaving ? 'در حال ذخیره...' : editingCustomerId ? 'ذخیره تغییرات' : 'ثبت مشتری'}
                </button>
              </div>
            </form>
          </section>
        </div>
      )}

      {priceListModalOpen && (
        <div className="modal-backdrop" onMouseDown={(event) => {
          if (event.target === event.currentTarget) setPriceListModalOpen(false)
        }}>
          <section className="product-modal">
            <div className="modal-heading">
              <div>
                <h2>{editingPriceListId ? 'ویرایش لیست قیمت' : 'ثبت لیست قیمت جدید'}</h2>
                <p>لیست پیش‌فرض برای مشتری بدون لیست منتسب به کار می‌رود؛ حداکثر یک لیست پیش‌فرض فعال وجود دارد.</p>
              </div>
              <button className="close-button" onClick={() => setPriceListModalOpen(false)}>×</button>
            </div>
            <form onSubmit={savePriceList}>
              <div className="form-grid">
                <label>کد لیست قیمت <b>*</b>
                  <input required maxLength={50} value={priceListForm.code} onChange={(e) => setPriceListForm({ ...priceListForm, code: e.target.value })} placeholder="مثلاً PL-WHOLESALE" />
                </label>
                <label>نام لیست قیمت <b>*</b>
                  <input required maxLength={200} value={priceListForm.name} onChange={(e) => setPriceListForm({ ...priceListForm, name: e.target.value })} placeholder="مثلاً قیمت عمده‌فروشی" />
                </label>
                <label className="full-field">توضیح
                  <input maxLength={500} value={priceListForm.description} onChange={(e) => setPriceListForm({ ...priceListForm, description: e.target.value })} placeholder="اختیاری" />
                </label>
              </div>
              <label className="active-toggle">
                <input type="checkbox" checked={priceListForm.isActive} onChange={(e) => setPriceListForm({ ...priceListForm, isActive: e.target.checked })} />
                لیست قیمت فعال باشد
              </label>
              <label className="active-toggle">
                <input type="checkbox" checked={priceListForm.isDefault} onChange={(e) => setPriceListForm({ ...priceListForm, isDefault: e.target.checked })} />
                لیست پیش‌فرض باشد (پیش‌فرض قبلی کنار می‌رود)
              </label>
              {error && <div className="alert">{error}</div>}
              <div className="modal-actions">
                <button type="button" className="secondary-button" onClick={() => setPriceListModalOpen(false)}>انصراف</button>
                <button type="submit" className="primary-button" disabled={priceListSaving}>
                  {priceListSaving ? 'در حال ذخیره...' : editingPriceListId ? 'ذخیره تغییرات' : 'ثبت لیست قیمت'}
                </button>
              </div>
            </form>
          </section>
        </div>
      )}


      {orderModalOpen && (
        <div className="modal-overlay">
          <section className="modal">
            <div className="modal-heading">
              <div>
                <h2>{editingOrderId ? 'ویرایش پیش‌نویس سفارش' : 'سفارش جدید'}</h2>
                <p>قیمت هر ردیف خودکار از لیست قیمت مشتری، لیست پیش‌فرض یا قیمت پایه می‌آید و هنگام ذخیره عکس‌برداری می‌شود؛ قیمت دستی فقط با واردکردن صریح اعمال می‌شود.</p>
              </div>
              <button className="close-button" onClick={() => setOrderModalOpen(false)}>×</button>
            </div>
            <form onSubmit={saveOrder}>
              <div className="form-grid">
                <label>
                  مشتری
                  <select required value={orderCustomerId} onChange={(e) => {
                    setOrderCustomerId(e.target.value)
                    orderLinesForm.forEach((line, index) => {
                      if (line.productId) void refreshLinePrice(index, e.target.value, line.productId)
                    })
                  }}>
                    <option value="">انتخاب مشتری...</option>
                    {customers.map(c => (
                      <option key={c.id} value={c.id} disabled={!c.isActive}>
                        {c.code} — {c.name}{c.isActive ? '' : ' (غیرفعال)'} — اعتبار قابل استفاده {money(c.availableCredit)} تومان
                      </option>
                    ))}
                  </select>
                </label>
                <label>
                  انبار مبدأ
                  <select value={orderWarehouseId} onChange={(e) => setOrderWarehouseId(e.target.value)}>
                    {mainWarehouses.map(w => <option key={w.id} value={w.id}>{w.name}</option>)}
                  </select>
                </label>
              </div>
              {orderCustomer && (
                <div className="alert">
                  سقف اعتبار {orderCustomer.creditLimit > 0 ? `${money(orderCustomer.creditLimit)} تومان` : 'صفر (فروش نقدی)'} —
                  مواجهه‌ی سفارش‌های تأییدشده {money(orderCustomer.confirmedOrderExposure || 0)} تومان —
                  اعتبار قابل استفاده {money(orderCustomer.availableCredit)} تومان.
                  عبور از سقف هنگام تأیید، تأیید مدیر با دلیل می‌خواهد.
                </div>
              )}

              {orderLinesForm.map((line, index) => {
                const product = products.find(p => p.id === Number(line.productId))
                const hint = line.priceHint ? line.priceHint.split('|') : null
                const available = product && orderWarehouseId
                  ? availableFor(product.id, Number(orderWarehouseId)) : null
                return (
                  <div className="form-grid" key={index}>
                    <label>
                      کالا
                      <select required value={line.productId} onChange={(e) => updateOrderLine(index, { productId: e.target.value })}>
                        <option value="">انتخاب کالا...</option>
                        {products.map(p => (
                          <option key={p.id} value={p.id} disabled={!p.isActive}>
                            {p.code} — {p.name}{p.isActive ? '' : ' (غیرفعال)'}
                          </option>
                        ))}
                      </select>
                      {product && available !== null && <small>موجودی قابل فروش انبار: {money(available)} {product.unit}</small>}
                    </label>
                    <label>
                      مقدار
                      <input type="number" min="0" step="0.001" required value={line.quantity}
                        onChange={(e) => updateOrderLine(index, { quantity: e.target.value })} />
                    </label>
                    <label>
                      واحد
                      <select value={line.unit} onChange={(e) => updateOrderLine(index, { unit: e.target.value })}>
                        {product && <option value={product.unit}>{product.unit} (پایه)</option>}
                        {product?.unitConversions?.map(c => (
                          <option key={c.unitName} value={c.unitName}>{c.unitName} (هر واحد {money(c.factorToBase)} {product.unit})</option>
                        ))}
                      </select>
                    </label>
                    <label>
                      قیمت واحد پایه (خالی = خودکار)
                      <input type="number" min="0" step="0.01" value={line.unitPrice}
                        placeholder={hint ? hint[0] : product ? String(product.price) : ''}
                        onChange={(e) => updateOrderLine(index, { unitPrice: e.target.value })} />
                      {hint && <small>قیمت خودکار: {money(Number(hint[0]))} تومان — {hint[1]}</small>}
                    </label>
                    <label>
                      تخفیف ردیف (٪)
                      <input type="number" min="0" max="100" step="0.01" value={line.discountPercent}
                        onChange={(e) => updateOrderLine(index, { discountPercent: e.target.value })} />
                      {Number(line.discountPercent) > salesMaxDiscount && <small>بالاتر از سقف {money(salesMaxDiscount)}٪؛ هنگام تأیید تأیید مدیر می‌خواهد.</small>}
                    </label>
                    <label>
                      ردیف
                      <button type="button" className="secondary-button"
                        disabled={orderLinesForm.length <= 1}
                        onClick={() => setOrderLinesForm(previous => previous.filter((_, i) => i !== index))}>
                        حذف ردیف
                      </button>
                    </label>
                  </div>
                )
              })}
              <button type="button" className="text-button"
                onClick={() => setOrderLinesForm(previous => [...previous, { ...emptyOrderLineForm }])}>
                ＋ افزودن ردیف
              </button>

              <div className="form-grid">
                <label>
                  تخفیف کل سفارش (٪)
                  <input type="number" min="0" max="100" step="0.01" value={orderDiscountPercent}
                    onChange={(e) => setOrderDiscountPercent(e.target.value)} />
                </label>
                <label>
                  یا مبلغ تخفیف کل (تومان)
                  <input type="number" min="0" step="0.01" value={orderDiscountAmount}
                    onChange={(e) => setOrderDiscountAmount(e.target.value)} />
                </label>
                <label>
                  یادداشت
                  <input maxLength={1000} value={orderNotes} onChange={(e) => setOrderNotes(e.target.value)} placeholder="اختیاری" />
                </label>
              </div>

              <div className="alert">
                پیش‌نمایش: جمع خام {money(Math.round(orderPreview.subtotal))} — تخفیف ردیف‌ها {money(Math.round(orderPreview.lineDiscount))} —
                تخفیف کل {money(Math.round(orderPreview.orderDiscount))} — مالیات {money(salesTaxRate)}٪ {money(Math.round(orderPreview.tax))} —
                <strong> جمع نهایی {money(Math.round(orderPreview.total))} تومان</strong> (عدد نهایی را سرور محاسبه می‌کند)
              </div>

              {error && <div className="alert">{error}</div>}

              <div className="modal-actions">
                <button type="button" className="secondary-button" onClick={() => setOrderModalOpen(false)}>انصراف</button>
                <button type="submit" className="primary-button" disabled={orderSaving}>
                  {orderSaving ? 'در حال ذخیره...' : editingOrderId ? 'ذخیره‌ی پیش‌نویس' : 'ثبت پیش‌نویس سفارش'}
                </button>
              </div>
            </form>
          </section>
        </div>
      )}

      {modalOpen && (
        <div className="modal-backdrop" onMouseDown={(event) => {
          if (event.target === event.currentTarget) setModalOpen(false)
        }}>
          <section className="product-modal">
            <div className="modal-heading">
              <div>
                <h2>{editingId ? 'ویرایش کالا' : 'ثبت کالای جدید'}</h2>
                <p>اطلاعات محصول را در فرم زیر وارد کنید.</p>
              </div>
              <button className="close-button" onClick={() => setModalOpen(false)}>×</button>
            </div>

            <form onSubmit={saveProduct}>
              <div className="form-grid">
                <label>
                  کد کالا <b>*</b>
                  <input required maxLength={50} value={form.code} onChange={(e) => setForm({ ...form, code: e.target.value })} placeholder="مثلاً FOOD-001" />
                </label>
                <label>
                  نام کالا <b>*</b>
                  <input required maxLength={200} value={form.name} onChange={(e) => setForm({ ...form, name: e.target.value })} placeholder="نام محصول" />
                </label>
                <label>
                  گروه کالا
                  <input maxLength={100} value={form.category} onChange={(e) => setForm({ ...form, category: e.target.value })} placeholder="مثلاً لبنیات" />
                </label>
                <label>
                  واحد شمارش
                  <select value={form.unit} onChange={(e) => setForm({ ...form, unit: e.target.value })}>
                    <option value="عدد">عدد</option>
                    <option value="بسته">بسته</option>
                    <option value="کارتن">کارتن</option>
                    <option value="کیلوگرم">کیلوگرم</option>
                    <option value="گرم">گرم</option>
                    <option value="لیتر">لیتر</option>
                  </select>
                </label>
                <label className="full-field">
                  قیمت فروش (تومان)
                  <input type="number" min="0" step="0.01" value={form.price} onChange={(e) => setForm({ ...form, price: Number(e.target.value) })} />
                </label>
              </div>

              <div className="form-grid">
                <label className="active-toggle">
                  <input type="checkbox" checked={form.trackBatch} onChange={(e) => setForm({ ...form, trackBatch: e.target.checked, trackExpiry: e.target.checked && form.trackExpiry })} />
                  ردیابی بچ
                </label>
                <label className="active-toggle">
                  <input type="checkbox" disabled={!form.trackBatch} checked={form.trackBatch && form.trackExpiry} onChange={(e) => setForm({ ...form, trackExpiry: e.target.checked })} />
                  تاریخ انقضا دارد
                </label>
                <label>
                  عمر مفید (روز)
                  <input type="number" min="0" step="1" value={form.shelfLifeDays} onChange={(e) => setForm({ ...form, shelfLifeDays: e.target.value })} placeholder="اختیاری" />
                </label>
                <label>
                  واحد تبدیل (مثلاً کارتن)
                  <input maxLength={30} value={form.conversionUnit} onChange={(e) => setForm({ ...form, conversionUnit: e.target.value })} placeholder="اختیاری" />
                </label>
                <label>
                  وزن هر واحد پایه (کیلوگرم، برای ظرفیت خودرو)
                  <input type="number" min="0" step="0.001" value={form.weightKgPerUnit} onChange={(e) => setForm({ ...form, weightKgPerUnit: e.target.value })} placeholder="اختیاری" />
                </label>
                <label>
                  حجم هر واحد پایه (مترمکعب)
                  <input type="number" min="0" step="0.000001" value={form.volumeM3PerUnit} onChange={(e) => setForm({ ...form, volumeM3PerUnit: e.target.value })} placeholder="اختیاری" />
                </label>
                <label className="active-toggle">
                  <input type="checkbox" checked={form.requiresRefrigeration} onChange={(e) => setForm({ ...form, requiresRefrigeration: e.target.checked })} />
                  نیازمند زنجیره‌ی سرد (یخچال)
                </label>
                <label>
                  هر واحد تبدیل چند واحد پایه؟
                  <input type="number" min="0" step="0.001" value={form.conversionFactor} onChange={(e) => setForm({ ...form, conversionFactor: e.target.value })} placeholder="مثلاً ۱۲" />
                </label>
              </div>

              <label className="active-toggle">
                <input type="checkbox" checked={form.isActive} onChange={(e) => setForm({ ...form, isActive: e.target.checked })} />
                کالا فعال باشد
              </label>

              {error && <div className="alert">{error}</div>}

              <div className="modal-actions">
                <button type="button" className="secondary-button" onClick={() => setModalOpen(false)}>انصراف</button>
                <button type="submit" className="primary-button" disabled={saving}>
                  {saving ? 'در حال ذخیره...' : editingId ? 'ذخیره تغییرات' : 'ثبت کالا'}
                </button>
              </div>
            </form>
          </section>
        </div>
      )}
    </div>
  )
}
