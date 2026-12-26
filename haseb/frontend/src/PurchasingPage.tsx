import { useEffect, useMemo, useRef, useState } from 'react'
import { apiFetch, hasPermission } from './api'
import {
  InvoicesTab, ReceiptForm, ReceiptsTab, SupplierPayableView,
  ThreeWayMatchView,
} from './PurchasingDocuments'
import {
  PaymentsTab, ReorderTab, ReturnsTab, StatementTab,
} from './PurchasingPhaseC'

// خرید و تأمین‌کنندگان (فازهای A و B؛ سند طراحی
// docs/design/purchasing-suppliers-fa.md). این صفحه فقط وقتی دیده می‌شود
// که کاربر دست‌کم یکی از دسترسی‌های مشاهده‌ی خرید را داشته باشد؛ سرور در
// هر درخواست دوباره دسترسی را بررسی می‌کند و مخفی‌بودن دکمه جای آن را
// نمی‌گیرد. سفارش خرید به‌تنهایی موجودی را زیاد نمی‌کند؛ ورود کالا فقط
// با رسید خرید است و فاکتور تأمین‌کننده روی ردیف‌های رسید ثبت می‌شود.

type Supplier = {
  id: number; code: string; name: string
  contactName?: string | null; phone?: string | null; email?: string | null
  city?: string | null; address?: string | null
  taxId?: string | null; economicCode?: string | null
  paymentTermsDays: number; notes?: string | null; isActive: boolean
  purchaseOrderCount: number
}

type UnitConversion = {
  id?: number; unitName: string; factorToBase: number
  isDefaultForPurchase: boolean; isDefaultForSale: boolean
}
type Product = {
  id: number; code: string; name: string; unit: string; isActive: boolean
  taxRatePercent?: number | null; unitConversions?: UnitConversion[]
}
type Warehouse = {
  id: number; code: string; name: string; type: string; isActive: boolean
}

type PurchaseOrderLine = {
  id: number; productId: number
  productCode?: string | null; productName?: string | null
  baseUnit?: string | null
  trackBatch?: boolean | null; trackExpiry?: boolean | null
  quantity: number; unit: string; conversionFactorToBase: number
  baseQuantity: number; unitCost: number; baseUnitCost: number
  discountPercent: number; taxRatePercent: number
  lineSubtotal: number; lineDiscountAmount: number
  orderDiscountAllocated: number; lineTaxAmount: number; lineTotal: number
  receivedQuantity: number; remainingCancelledQuantity: number
  remainingQuantity: number
}

type PurchaseOrder = {
  id: number; orderNumber: string; supplierId: number
  supplierCode?: string | null; supplierName?: string | null
  warehouseId: number; warehouseName?: string | null
  status: string; statusLabel: string; allowedTransitions: string[]
  expectedDeliveryDate?: string | null; notes?: string | null
  orderDiscountPercent: number; orderDiscountAmount: number
  taxRatePercent: number; paymentTermsDays: number
  subtotal: number; lineDiscountTotal: number; orderDiscountTotal: number
  discountTotal: number; taxTotal: number; grandTotal: number
  createdAt: string; confirmedAt?: string | null
  cancelledAt?: string | null; cancelReason?: string | null
  completedAt?: string | null; completionReason?: string | null
  lines: PurchaseOrderLine[]
}

type SupplierForm = {
  code: string; name: string; contactName: string; phone: string
  email: string; city: string; address: string; taxId: string
  economicCode: string; paymentTermsDays: string; notes: string
  isActive: boolean
}
const emptySupplierForm: SupplierForm = {
  code: '', name: '', contactName: '', phone: '', email: '', city: '',
  address: '', taxId: '', economicCode: '', paymentTermsDays: '30',
  notes: '', isActive: true,
}

type OrderLineForm = {
  productId: string; quantity: string; unit: string
  unitCost: string; discountPercent: string
}
const emptyLineForm: OrderLineForm = {
  productId: '', quantity: '1', unit: '', unitCost: '', discountPercent: '0',
}

const statusLabels: Record<string, string> = {
  Draft: 'پیش‌نویس',
  Confirmed: 'تأییدشده (در انتظار رسید)',
  PartiallyReceived: 'رسید جزئی',
  Received: 'رسید کامل',
  Completed: 'تکمیل‌شده',
  Cancelled: 'لغوشده',
}

const money = (value: number) =>
  new Intl.NumberFormat('fa-IR', { maximumFractionDigits: 2 }).format(value || 0)
const dateLabel = (value?: string | null) =>
  value ? new Date(value).toLocaleDateString('fa-IR') : '—'
const dateTimeLabel = (value?: string | null) =>
  value ? new Date(value).toLocaleString('fa-IR') : '—'

async function readBody(response: Response) {
  return response.json().catch(() => null)
}

function newKey(prefix: string) {
  return `${prefix}-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`
}

export default function PurchasingPage() {
  const canSuppliers = hasPermission('suppliers.view')
  const canOrders = hasPermission('purchase-orders.view')
  const canReceipts = hasPermission('purchase-receipts.view')
  const canInvoices = hasPermission('purchase-invoices.view')
  const canPayments = hasPermission('supplier-payments.view')
  const canReturns = hasPermission('purchase-returns.view')
  const canStatement = hasPermission('suppliers.balance.view')
  const [tab, setTab] = useState<
    'suppliers' | 'orders' | 'receipts' | 'invoices' | 'payments'
    | 'returns' | 'statement' | 'reorder'>(
    canOrders ? 'orders'
      : canReceipts ? 'receipts'
        : canInvoices ? 'invoices'
          : canPayments ? 'payments'
            : canReturns ? 'returns' : 'suppliers')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [loading, setLoading] = useState(false)

  const [suppliers, setSuppliers] = useState<Supplier[]>([])
  const [orders, setOrders] = useState<PurchaseOrder[]>([])
  const [products, setProducts] = useState<Product[]>([])
  const [warehouses, setWarehouses] = useState<Warehouse[]>([])
  const [taxRatePercent, setTaxRatePercent] = useState(10)

  // کلید ضدتکرار هر تلاش ارسال ثابت می‌ماند تا اگر پاسخ گم شد و کاربر
  // دوباره فرستاد، سند دوم ساخته نشود؛ بعد از موفقیت کلید تازه می‌شود.
  const supplierKeyRef = useRef(newKey('supplier'))
  const orderKeyRef = useRef(newKey('purchase-order'))
  const actionKeysRef = useRef<Record<string, string>>({})

  async function loadSuppliers() {
    const response = await apiFetch('/api/v1/suppliers?pageSize=500')
    const body = await readBody(response)
    if (!response.ok)
      throw new Error(body?.error || 'دریافت تأمین‌کنندگان ناموفق بود.')
    setSuppliers(body.items as Supplier[])
  }
  async function loadOrders() {
    const response = await apiFetch('/api/v1/purchase-orders?pageSize=500')
    const body = await readBody(response)
    if (!response.ok)
      throw new Error(body?.error || 'دریافت سفارش‌های خرید ناموفق بود.')
    setOrders(body.items as PurchaseOrder[])
    if (typeof body.taxRatePercent === 'number')
      setTaxRatePercent(body.taxRatePercent)
  }
  async function loadCatalogs() {
    const jobs: Promise<void>[] = []
    if (hasPermission('products.view')) {
      jobs.push((async () => {
        const response = await apiFetch('/api/v1/products')
        if (response.ok) setProducts(await readBody(response) as Product[])
      })())
    }
    if (hasPermission('warehouses.view')) {
      jobs.push((async () => {
        const response = await apiFetch('/api/v1/warehouses')
        if (response.ok) setWarehouses(await readBody(response) as Warehouse[])
      })())
    }
    await Promise.all(jobs)
  }

  useEffect(() => {
    setLoading(true)
    const jobs: Promise<void>[] = [loadCatalogs()]
    if (canSuppliers) jobs.push(loadSuppliers())
    if (canOrders) jobs.push(loadOrders())
    Promise.all(jobs)
      .catch((err: Error) => setError(err.message))
      .finally(() => setLoading(false))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  // ---- تأمین‌کنندگان ----
  const [supplierSearch, setSupplierSearch] = useState('')
  const [supplierActiveFilter, setSupplierActiveFilter] = useState('')
  const [supplierForm, setSupplierForm] = useState<SupplierForm>(emptySupplierForm)
  const [editingSupplierId, setEditingSupplierId] = useState<number | null>(null)
  const [supplierFormOpen, setSupplierFormOpen] = useState(false)
  const [supplierSaving, setSupplierSaving] = useState(false)
  const [supplierActionId, setSupplierActionId] = useState<number | null>(null)

  const visibleSuppliers = suppliers.filter(s => {
    if (supplierActiveFilter === 'active' && !s.isActive) return false
    if (supplierActiveFilter === 'inactive' && s.isActive) return false
    const term = supplierSearch.trim().toLocaleLowerCase()
    return !term || `${s.code} ${s.name} ${s.phone ?? ''} ${s.city ?? ''}`
      .toLocaleLowerCase().includes(term)
  })

  function openCreateSupplier() {
    setEditingSupplierId(null)
    setSupplierForm(emptySupplierForm)
    supplierKeyRef.current = newKey('supplier')
    setError('')
    setSupplierFormOpen(true)
  }
  function openEditSupplier(supplier: Supplier) {
    setEditingSupplierId(supplier.id)
    setSupplierForm({
      code: supplier.code, name: supplier.name,
      contactName: supplier.contactName ?? '', phone: supplier.phone ?? '',
      email: supplier.email ?? '', city: supplier.city ?? '',
      address: supplier.address ?? '', taxId: supplier.taxId ?? '',
      economicCode: supplier.economicCode ?? '',
      paymentTermsDays: String(supplier.paymentTermsDays),
      notes: supplier.notes ?? '', isActive: supplier.isActive,
    })
    setError('')
    setSupplierFormOpen(true)
  }

  async function saveSupplier(event: React.FormEvent) {
    event.preventDefault()
    setSupplierSaving(true); setError(''); setNotice('')
    try {
      const payload = {
        code: supplierForm.code, name: supplierForm.name,
        contactName: supplierForm.contactName || null,
        phone: supplierForm.phone || null,
        email: supplierForm.email || null,
        city: supplierForm.city || null,
        address: supplierForm.address || null,
        taxId: supplierForm.taxId || null,
        economicCode: supplierForm.economicCode || null,
        paymentTermsDays: Number(supplierForm.paymentTermsDays),
        notes: supplierForm.notes || null,
        isActive: supplierForm.isActive,
        idempotencyKey: editingSupplierId ? null : supplierKeyRef.current,
      }
      const response = await apiFetch(
        editingSupplierId
          ? `/api/v1/suppliers/${editingSupplierId}`
          : '/api/v1/suppliers',
        {
          method: editingSupplierId ? 'PUT' : 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload),
        })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'ذخیره‌ی تأمین‌کننده ناموفق بود.')
      supplierKeyRef.current = newKey('supplier')
      setSupplierFormOpen(false)
      setNotice(editingSupplierId
        ? 'تأمین‌کننده ویرایش شد.' : 'تأمین‌کننده ثبت شد.')
      await loadSuppliers()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setSupplierSaving(false)
    }
  }

  async function toggleSupplierActive(supplier: Supplier) {
    const action = supplier.isActive ? 'deactivate' : 'activate'
    if (!window.confirm(supplier.isActive
      ? `تأمین‌کننده‌ی «${supplier.name}» غیرفعال شود؟ سفارش خرید تازه نمی‌گیرد.`
      : `تأمین‌کننده‌ی «${supplier.name}» فعال شود؟`)) return
    setSupplierActionId(supplier.id); setError(''); setNotice('')
    try {
      const response = await apiFetch(
        `/api/v1/suppliers/${supplier.id}/${action}`, { method: 'POST' })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'تغییر وضعیت تأمین‌کننده ناموفق بود.')
      setNotice(supplier.isActive
        ? 'تأمین‌کننده غیرفعال شد.' : 'تأمین‌کننده فعال شد.')
      await loadSuppliers()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setSupplierActionId(null)
    }
  }

  async function deleteSupplier(supplier: Supplier) {
    if (!window.confirm(
      `تأمین‌کننده‌ی «${supplier.name}» حذف شود؟ اگر سابقه‌ی خرید داشته باشد سرور حذف را رد می‌کند و باید غیرفعالش کنید.`)) return
    setSupplierActionId(supplier.id); setError(''); setNotice('')
    try {
      const response = await apiFetch(`/api/v1/suppliers/${supplier.id}`,
        { method: 'DELETE' })
      if (!response.ok) {
        const body = await readBody(response)
        throw new Error(body?.error || 'حذف تأمین‌کننده ناموفق بود.')
      }
      setNotice('تأمین‌کننده حذف شد.')
      await loadSuppliers()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setSupplierActionId(null)
    }
  }

  // ---- سفارش‌های خرید ----
  const [orderSearch, setOrderSearch] = useState('')
  const [orderStatusFilter, setOrderStatusFilter] = useState('')
  const [selectedOrder, setSelectedOrder] = useState<PurchaseOrder | null>(null)
  const [orderFormOpen, setOrderFormOpen] = useState(false)
  const [editingOrderId, setEditingOrderId] = useState<number | null>(null)
  const [orderSupplierId, setOrderSupplierId] = useState('')
  const [orderWarehouseId, setOrderWarehouseId] = useState('')
  const [expectedDeliveryDate, setExpectedDeliveryDate] = useState('')
  const [orderDiscountPercent, setOrderDiscountPercent] = useState('0')
  const [orderDiscountAmount, setOrderDiscountAmount] = useState('0')
  const [orderNotes, setOrderNotes] = useState('')
  const [lineForms, setLineForms] = useState<OrderLineForm[]>([{ ...emptyLineForm }])
  const [orderSaving, setOrderSaving] = useState(false)
  const [orderActionId, setOrderActionId] = useState<number | null>(null)
  // فرم رسید خرید از جزئیات/فهرست سفارش باز می‌شود (فاز B).
  const [receiptOrder, setReceiptOrder] = useState<PurchaseOrder | null>(null)
  const [matchOrderId, setMatchOrderId] = useState<number | null>(null)
  const [payableSupplierId, setPayableSupplierId] =
    useState<number | null>(null)

  const visibleOrders = orders.filter(o => {
    if (orderStatusFilter && o.status !== orderStatusFilter) return false
    const term = orderSearch.trim().toLocaleLowerCase()
    return !term || `${o.orderNumber} ${o.supplierCode ?? ''} ${o.supplierName ?? ''}`
      .toLocaleLowerCase().includes(term)
  })

  const activeSuppliers = suppliers.filter(s => s.isActive)
  const mainWarehouses = warehouses.filter(w => w.isActive && w.type === 'Main')
  const activeProducts = products.filter(p => p.isActive)

  function productOf(line: OrderLineForm) {
    return products.find(p => p.id === Number(line.productId))
  }
  function unitOptions(line: OrderLineForm): { unit: string; factor: number }[] {
    const product = productOf(line)
    if (!product) return []
    return [
      { unit: product.unit, factor: 1 },
      ...(product.unitConversions ?? []).map(c => ({
        unit: c.unitName, factor: c.factorToBase,
      })),
    ]
  }

  // پیش‌نمایش جمع‌ها با همان قاعده‌ی سرور؛ مرجع نهایی همیشه سرور است و
  // عدد ذخیره‌شده از پاسخ سرور می‌آید.
  const preview = useMemo(() => {
    const round2 = (v: number) => Math.round(v * 100) / 100
    const lines = lineForms.map(line => {
      const product = productOf(line)
      const quantity = Number(line.quantity) || 0
      const unitCost = Number(line.unitCost) || 0
      const discountPercent = Number(line.discountPercent) || 0
      const subtotal = round2(quantity * unitCost)
      const lineDiscount = round2(subtotal * discountPercent / 100)
      const taxRate = product?.taxRatePercent ?? taxRatePercent
      return { subtotal, lineDiscount, taxRate }
    })
    const subtotal = lines.reduce((sum, l) => sum + l.subtotal, 0)
    const lineDiscountTotal = lines.reduce((sum, l) => sum + l.lineDiscount, 0)
    const afterLine = subtotal - lineDiscountTotal
    const discountAmount = Number(orderDiscountAmount) || 0
    const discountPercent = Number(orderDiscountPercent) || 0
    const orderDiscountTotal = discountAmount > 0
      ? round2(Math.min(discountAmount, afterLine))
      : round2(afterLine * discountPercent / 100)
    let allocated = 0
    let taxTotal = 0
    let grandTotal = 0
    lines.forEach((line, index) => {
      const base = line.subtotal - line.lineDiscount
      const share = index === lines.length - 1
        ? orderDiscountTotal - allocated
        : afterLine === 0 ? 0 : round2(orderDiscountTotal * base / afterLine)
      allocated += share
      const taxable = base - share
      const tax = round2(taxable * line.taxRate / 100)
      taxTotal += tax
      grandTotal += taxable + tax
    })
    return { subtotal, lineDiscountTotal, orderDiscountTotal, taxTotal, grandTotal }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [lineForms, orderDiscountPercent, orderDiscountAmount, products, taxRatePercent])

  function openCreateOrder() {
    setEditingOrderId(null)
    setOrderSupplierId(activeSuppliers[0] ? String(activeSuppliers[0].id) : '')
    setOrderWarehouseId(mainWarehouses[0] ? String(mainWarehouses[0].id) : '')
    setExpectedDeliveryDate('')
    setOrderDiscountPercent('0')
    setOrderDiscountAmount('0')
    setOrderNotes('')
    setLineForms([{ ...emptyLineForm }])
    orderKeyRef.current = newKey('purchase-order')
    setError('')
    setOrderFormOpen(true)
  }
  function openEditOrder(order: PurchaseOrder) {
    setEditingOrderId(order.id)
    setOrderSupplierId(String(order.supplierId))
    setOrderWarehouseId(String(order.warehouseId))
    setExpectedDeliveryDate(order.expectedDeliveryDate ?? '')
    setOrderDiscountPercent(String(order.orderDiscountPercent))
    setOrderDiscountAmount(String(order.orderDiscountAmount))
    setOrderNotes(order.notes ?? '')
    setLineForms(order.lines.map(l => ({
      productId: String(l.productId), quantity: String(l.quantity),
      unit: l.unit, unitCost: String(l.unitCost),
      discountPercent: String(l.discountPercent),
    })))
    setError('')
    setOrderFormOpen(true)
  }

  async function saveOrder(event: React.FormEvent) {
    event.preventDefault()
    setOrderSaving(true); setError(''); setNotice('')
    try {
      const payload = {
        supplierId: Number(orderSupplierId),
        warehouseId: orderWarehouseId ? Number(orderWarehouseId) : null,
        expectedDeliveryDate: expectedDeliveryDate || null,
        orderDiscountPercent: Number(orderDiscountPercent) || 0,
        orderDiscountAmount: Number(orderDiscountAmount) || 0,
        notes: orderNotes || null,
        lines: lineForms.map(line => ({
          productId: Number(line.productId),
          quantity: Number(line.quantity),
          unit: line.unit || null,
          unitCost: Number(line.unitCost) || 0,
          discountPercent: Number(line.discountPercent) || 0,
        })),
        idempotencyKey: editingOrderId ? null : orderKeyRef.current,
      }
      const response = await apiFetch(
        editingOrderId
          ? `/api/v1/purchase-orders/${editingOrderId}`
          : '/api/v1/purchase-orders',
        {
          method: editingOrderId ? 'PUT' : 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(payload),
        })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'ذخیره‌ی سفارش خرید ناموفق بود.')
      orderKeyRef.current = newKey('purchase-order')
      setOrderFormOpen(false)
      setSelectedOrder(body as PurchaseOrder)
      setNotice(editingOrderId
        ? 'پیش‌نویس سفارش خرید ویرایش شد.'
        : `پیش‌نویس سفارش خرید ${body.orderNumber} ثبت شد؛ موجودی انبار با سفارش خرید تغییر نمی‌کند.`)
      await loadOrders()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setOrderSaving(false)
    }
  }

  async function orderAction(
    order: PurchaseOrder, action: 'confirm' | 'cancel' | 'complete') {
    let reason: string | null = null
    if (action === 'confirm') {
      if (!window.confirm(
        `سفارش خرید ${order.orderNumber} تأیید شود؟ تأیید تعهد خرید است و موجودی انبار را زیاد نمی‌کند؛ ورود کالا با رسید خرید انجام می‌شود.`)) return
    } else if (action === 'cancel') {
      reason = window.prompt(
        order.status === 'Confirmed'
          ? 'دلیل لغو سفارش خرید تأییدشده را بنویسید:'
          : 'دلیل لغو پیش‌نویس (اختیاری):')
      if (reason === null) return
      if (order.status === 'Confirmed' && !reason.trim()) {
        setError('لغو سفارش خرید تأییدشده دلیل می‌خواهد.')
        return
      }
    } else {
      reason = window.prompt(
        order.status === 'PartiallyReceived'
          ? 'دلیل بستن باقی‌مانده‌ی سفارش نیمه‌دریافت را بنویسید:'
          : 'توضیح تکمیل سفارش خرید (اختیاری):')
      if (reason === null) return
      if (order.status === 'PartiallyReceived' && !reason.trim()) {
        setError('بستن باقی‌مانده‌ی سفارش خرید نیمه‌دریافت دلیل می‌خواهد.')
        return
      }
    }
    const actionKey = `${order.id}:${action}`
    if (!actionKeysRef.current[actionKey])
      actionKeysRef.current[actionKey] = newKey(`po-${action}`)
    setOrderActionId(order.id); setError(''); setNotice('')
    try {
      const response = await apiFetch(
        `/api/v1/purchase-orders/${order.id}/${action}`,
        {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            reason: reason?.trim() || null,
            idempotencyKey: actionKeysRef.current[actionKey],
          }),
        })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'عملیات سفارش خرید ناموفق بود.')
      delete actionKeysRef.current[actionKey]
      setSelectedOrder(body as PurchaseOrder)
      setNotice(action === 'confirm'
        ? `سفارش خرید ${order.orderNumber} تأیید شد؛ موجودی انبار تغییر نکرد.`
        : action === 'cancel'
          ? `سفارش خرید ${order.orderNumber} لغو شد.`
          : `سفارش خرید ${order.orderNumber} تکمیل شد.`)
      await loadOrders()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setOrderActionId(null)
    }
  }

  function orderActionButtons(order: PurchaseOrder) {
    return (
      <div className="minimum-editor">
        {order.status === 'Draft' && hasPermission('purchase-orders.update') && (
          <button type="button" className="text-button"
            onClick={() => openEditOrder(order)}>ویرایش پیش‌نویس</button>
        )}
        {order.status === 'Draft' && hasPermission('purchase-orders.confirm') && (
          <button type="button" className="text-button"
            disabled={orderActionId === order.id}
            onClick={() => orderAction(order, 'confirm')}>تأیید</button>
        )}
        {(order.status === 'Draft' || order.status === 'Confirmed')
          && hasPermission('purchase-orders.cancel') && (
            <button type="button" className="text-button"
              disabled={orderActionId === order.id}
              onClick={() => orderAction(order, 'cancel')}>لغو</button>
          )}
        {(order.status === 'Confirmed'
          || order.status === 'PartiallyReceived'
          || order.status === 'Received')
          && hasPermission('purchase-receipts.create') && (
            <button type="button" className="text-button"
              onClick={() => { setReceiptOrder(order); setError('') }}>
              ثبت رسید
            </button>
          )}
        {(order.status === 'PartiallyReceived' || order.status === 'Received')
          && hasPermission('purchase-orders.complete') && (
            <button type="button" className="text-button"
              disabled={orderActionId === order.id}
              onClick={() => orderAction(order, 'complete')}>
              {order.status === 'PartiallyReceived' ? 'بستن باقی‌مانده' : 'تکمیل'}
            </button>
          )}
      </div>
    )
  }

  return (
    <section className="page-content">
      <div className="page-heading">
        <div>
          <div className="eyebrow">مدیریت خرید</div>
          <h1>خرید و تأمین‌کنندگان</h1>
          <p>تأمین‌کنندگان، سفارش‌های خرید، رسیدها، فاکتورها، پرداخت‌ها و
            برگشت کالا را مدیریت کنید. سفارش خرید به‌تنهایی موجودی انبار را
            زیاد نمی‌کند؛ ورود کالا فقط با رسید خرید انجام می‌شود.</p>
        </div>
        {tab === 'suppliers' && hasPermission('suppliers.create') && (
          <button className="primary-button" onClick={openCreateSupplier}>
            <span>＋</span> تأمین‌کننده‌ی جدید
          </button>
        )}
        {tab === 'orders' && hasPermission('purchase-orders.create') && (
          <button className="primary-button" onClick={openCreateOrder}>
            <span>＋</span> سفارش خرید جدید
          </button>
        )}
      </div>

      <div className="admin-tabs">
        {canOrders && (
          <button className={tab === 'orders' ? 'selected' : ''}
            onClick={() => setTab('orders')}>سفارش‌های خرید</button>
        )}
        {canSuppliers && (
          <button className={tab === 'suppliers' ? 'selected' : ''}
            onClick={() => setTab('suppliers')}>تأمین‌کنندگان</button>
        )}
        {canReceipts && (
          <button className={tab === 'receipts' ? 'selected' : ''}
            onClick={() => setTab('receipts')}>رسیدهای خرید</button>
        )}
        {canInvoices && (
          <button className={tab === 'invoices' ? 'selected' : ''}
            onClick={() => setTab('invoices')}>فاکتورهای خرید</button>
        )}
        {canPayments && (
          <button className={tab === 'payments' ? 'selected' : ''}
            onClick={() => setTab('payments')}>پرداخت‌ها</button>
        )}
        {canReturns && (
          <button className={tab === 'returns' ? 'selected' : ''}
            onClick={() => setTab('returns')}>برگشت به تأمین‌کننده</button>
        )}
        {canStatement && (
          <button className={tab === 'statement' ? 'selected' : ''}
            onClick={() => setTab('statement')}>صورت‌حساب تأمین‌کننده</button>
        )}
        {canOrders && (
          <button className={tab === 'reorder' ? 'selected' : ''}
            onClick={() => setTab('reorder')}>پیشنهاد سفارش مجدد</button>
        )}
      </div>

      {error && <div className="auth-error" role="alert">{error}</div>}
      {notice && <div className="admin-notice" role="status">{notice}</div>}
      {loading && <div className="admin-notice">در حال دریافت…</div>}

      {tab === 'suppliers' && canSuppliers && (
        <>
          {supplierFormOpen && (
            <form className="admin-form" onSubmit={saveSupplier}>
              <h2>{editingSupplierId ? 'ویرایش تأمین‌کننده' : 'تأمین‌کننده‌ی جدید'}</h2>
              <div className="admin-form-grid">
                <label>کد تأمین‌کننده
                  <input required maxLength={50} value={supplierForm.code}
                    onChange={e => setSupplierForm({ ...supplierForm, code: e.target.value })} />
                </label>
                <label>نام تأمین‌کننده
                  <input required maxLength={200} value={supplierForm.name}
                    onChange={e => setSupplierForm({ ...supplierForm, name: e.target.value })} />
                </label>
                <label>نام رابط
                  <input maxLength={200} value={supplierForm.contactName}
                    onChange={e => setSupplierForm({ ...supplierForm, contactName: e.target.value })} />
                </label>
                <label>تلفن
                  <input maxLength={30} value={supplierForm.phone}
                    onChange={e => setSupplierForm({ ...supplierForm, phone: e.target.value })} />
                </label>
                <label>ایمیل
                  <input maxLength={200} value={supplierForm.email}
                    onChange={e => setSupplierForm({ ...supplierForm, email: e.target.value })} />
                </label>
                <label>شهر
                  <input maxLength={100} value={supplierForm.city}
                    onChange={e => setSupplierForm({ ...supplierForm, city: e.target.value })} />
                </label>
                <label>نشانی
                  <input maxLength={500} value={supplierForm.address}
                    onChange={e => setSupplierForm({ ...supplierForm, address: e.target.value })} />
                </label>
                <label>شناسه‌ی مالیاتی (اختیاری)
                  <input maxLength={50} value={supplierForm.taxId}
                    onChange={e => setSupplierForm({ ...supplierForm, taxId: e.target.value })} />
                </label>
                <label>کد اقتصادی (اختیاری)
                  <input maxLength={50} value={supplierForm.economicCode}
                    onChange={e => setSupplierForm({ ...supplierForm, economicCode: e.target.value })} />
                </label>
                <label>مهلت پرداخت (روز)
                  <input required type="number" min="0" max="365" step="1"
                    value={supplierForm.paymentTermsDays}
                    onChange={e => setSupplierForm({ ...supplierForm, paymentTermsDays: e.target.value })} />
                </label>
                <label>یادداشت
                  <input maxLength={1000} value={supplierForm.notes}
                    onChange={e => setSupplierForm({ ...supplierForm, notes: e.target.value })} />
                </label>
                <label className="admin-check">
                  <input type="checkbox" checked={supplierForm.isActive}
                    onChange={e => setSupplierForm({ ...supplierForm, isActive: e.target.checked })} />
                  فعال
                </label>
              </div>
              <div className="admin-actions">
                <button className="primary-button" disabled={supplierSaving}>
                  {supplierSaving ? 'در حال ذخیره…' : 'ذخیره‌ی تأمین‌کننده'}
                </button>
                <button type="button" className="secondary-button"
                  onClick={() => setSupplierFormOpen(false)}>انصراف</button>
              </div>
            </form>
          )}

          <div className="admin-form">
            <div className="admin-form-grid">
              <label>جستجو
                <input placeholder="کد، نام، تلفن یا شهر" value={supplierSearch}
                  onChange={e => setSupplierSearch(e.target.value)} />
              </label>
              <label>وضعیت
                <select value={supplierActiveFilter}
                  onChange={e => setSupplierActiveFilter(e.target.value)}>
                  <option value="">همه</option>
                  <option value="active">فعال</option>
                  <option value="inactive">غیرفعال</option>
                </select>
              </label>
            </div>
          </div>

          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>کد</th><th>نام</th><th>رابط و تماس</th><th>شهر</th>
                  <th>مهلت پرداخت</th><th>سفارش‌های خرید</th><th>وضعیت</th>
                  <th>عملیات</th>
                </tr>
              </thead>
              <tbody>
                {visibleSuppliers.length === 0 ? (
                  <tr><td colSpan={8} className="empty-state">
                    تأمین‌کننده‌ای با این فیلتر پیدا نشد.</td></tr>
                ) : visibleSuppliers.map(supplier => (
                  <tr key={supplier.id}>
                    <td>{supplier.code}</td>
                    <td className="product-name">{supplier.name}</td>
                    <td>{supplier.contactName || '—'}
                      {supplier.phone ? <><br /><small>{supplier.phone}</small></> : null}
                    </td>
                    <td>{supplier.city || '—'}</td>
                    <td>{money(supplier.paymentTermsDays)} روز</td>
                    <td>{money(supplier.purchaseOrderCount)}</td>
                    <td>
                      <span className={`status ${supplier.isActive ? 'status-active' : 'status-inactive'}`}>
                        <i />{supplier.isActive ? 'فعال' : 'غیرفعال'}
                      </span>
                    </td>
                    <td>
                      <div className="minimum-editor">
                        {hasPermission('suppliers.update') && (
                          <button type="button" className="text-button"
                            onClick={() => openEditSupplier(supplier)}>ویرایش</button>
                        )}
                        {hasPermission('suppliers.activate') && (
                          <button type="button" className="text-button"
                            disabled={supplierActionId === supplier.id}
                            onClick={() => toggleSupplierActive(supplier)}>
                            {supplier.isActive ? 'غیرفعال‌کردن' : 'فعال‌کردن'}
                          </button>
                        )}
                        {hasPermission('suppliers.delete') && (
                          <button type="button" className="text-button"
                            disabled={supplierActionId === supplier.id}
                            onClick={() => deleteSupplier(supplier)}>حذف</button>
                        )}
                        {hasPermission('suppliers.balance.view') && (
                          <button type="button" className="text-button"
                            onClick={() => setPayableSupplierId(
                              payableSupplierId === supplier.id
                                ? null : supplier.id)}>
                            مانده‌ی بدهی
                          </button>
                        )}
                      </div>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {payableSupplierId !== null && (
            <SupplierPayableView supplierId={payableSupplierId} />
          )}
        </>
      )}

      {tab === 'receipts' && canReceipts && <ReceiptsTab />}
      {tab === 'invoices' && canInvoices && <InvoicesTab />}
      {tab === 'payments' && canPayments && <PaymentsTab />}
      {tab === 'returns' && canReturns && <ReturnsTab />}
      {tab === 'statement' && canStatement && <StatementTab />}
      {tab === 'reorder' && canOrders && <ReorderTab />}

      {tab === 'orders' && canOrders && (
        <>
          {orderFormOpen && (
            <form className="admin-form" onSubmit={saveOrder}>
              <h2>{editingOrderId
                ? 'ویرایش پیش‌نویس سفارش خرید' : 'سفارش خرید جدید'}</h2>
              <div className="admin-form-grid">
                <label>تأمین‌کننده
                  <select required value={orderSupplierId}
                    onChange={e => setOrderSupplierId(e.target.value)}>
                    <option value="">انتخاب کنید</option>
                    {activeSuppliers.map(s => (
                      <option key={s.id} value={s.id}>
                        {s.code} — {s.name} (مهلت پرداخت {money(s.paymentTermsDays)} روز)
                      </option>
                    ))}
                  </select>
                </label>
                <label>انبار مقصد
                  <select value={orderWarehouseId}
                    onChange={e => setOrderWarehouseId(e.target.value)}>
                    <option value="">انبار اصلی پیش‌فرض</option>
                    {mainWarehouses.map(w => (
                      <option key={w.id} value={w.id}>{w.code} — {w.name}</option>
                    ))}
                  </select>
                </label>
                <label>تاریخ تحویل مورد انتظار
                  <input type="date" value={expectedDeliveryDate}
                    onChange={e => setExpectedDeliveryDate(e.target.value)} />
                </label>
                <label>تخفیف کل (درصد)
                  <input type="number" min="0" max="100" step="0.01"
                    value={orderDiscountPercent}
                    onChange={e => setOrderDiscountPercent(e.target.value)} />
                </label>
                <label>تخفیف کل (مبلغ تومان؛ اگر مثبت باشد بر درصد مقدم است)
                  <input type="number" min="0" step="1"
                    value={orderDiscountAmount}
                    onChange={e => setOrderDiscountAmount(e.target.value)} />
                </label>
                <label>یادداشت
                  <input maxLength={1000} value={orderNotes}
                    onChange={e => setOrderNotes(e.target.value)} />
                </label>
              </div>

              <h2>ردیف‌های سفارش</h2>
              {lineForms.map((line, index) => {
                const product = productOf(line)
                const factor = unitOptions(line)
                  .find(o => o.unit === line.unit)?.factor ?? 1
                const baseQuantity = (Number(line.quantity) || 0) * factor
                return (
                  <div key={index} className="admin-form-grid">
                    <label>کالا
                      <select required value={line.productId}
                        onChange={e => {
                          const next = [...lineForms]
                          const chosen = products.find(
                            p => p.id === Number(e.target.value))
                          next[index] = {
                            ...line, productId: e.target.value,
                            unit: chosen?.unit ?? '',
                          }
                          setLineForms(next)
                        }}>
                        <option value="">انتخاب کنید</option>
                        {activeProducts.map(p => (
                          <option key={p.id} value={p.id}>
                            {p.code} — {p.name}
                          </option>
                        ))}
                      </select>
                    </label>
                    <label>مقدار
                      <input required type="number" min="0" step="0.001"
                        value={line.quantity}
                        onChange={e => {
                          const next = [...lineForms]
                          next[index] = { ...line, quantity: e.target.value }
                          setLineForms(next)
                        }} />
                    </label>
                    <label>واحد
                      <select value={line.unit}
                        onChange={e => {
                          const next = [...lineForms]
                          next[index] = { ...line, unit: e.target.value }
                          setLineForms(next)
                        }}>
                        {unitOptions(line).map(o => (
                          <option key={o.unit} value={o.unit}>{o.unit}</option>
                        ))}
                      </select>
                    </label>
                    <label>بهای هر واحد واردشده (تومان)
                      <input required type="number" min="0" step="1"
                        value={line.unitCost}
                        onChange={e => {
                          const next = [...lineForms]
                          next[index] = { ...line, unitCost: e.target.value }
                          setLineForms(next)
                        }} />
                    </label>
                    <label>تخفیف ردیف (درصد)
                      <input type="number" min="0" max="100" step="0.01"
                        value={line.discountPercent}
                        onChange={e => {
                          const next = [...lineForms]
                          next[index] = { ...line, discountPercent: e.target.value }
                          setLineForms(next)
                        }} />
                    </label>
                    <label>معادل واحد پایه
                      <input disabled
                        value={product
                          ? `${money(baseQuantity)} ${product.unit}` : '—'} />
                    </label>
                    {lineForms.length > 1 && (
                      <div className="admin-actions">
                        <button type="button" className="text-button"
                          onClick={() => setLineForms(
                            lineForms.filter((_, i) => i !== index))}>
                          حذف ردیف
                        </button>
                      </div>
                    )}
                  </div>
                )
              })}
              <div className="admin-actions">
                <button type="button" className="secondary-button"
                  onClick={() => setLineForms([...lineForms, { ...emptyLineForm }])}>
                  افزودن ردیف
                </button>
              </div>

              <div className="admin-notice">
                پیش‌نمایش جمع‌ها (مرجع نهایی سرور است): جمع خام {money(preview.subtotal)} تومان،
                تخفیف ردیف‌ها {money(preview.lineDiscountTotal)} تومان،
                تخفیف کل {money(preview.orderDiscountTotal)} تومان،
                مالیات ({money(taxRatePercent)}٪) {money(preview.taxTotal)} تومان،
                جمع نهایی {money(preview.grandTotal)} تومان.
              </div>

              <div className="admin-actions">
                <button className="primary-button" disabled={orderSaving}>
                  {orderSaving ? 'در حال ذخیره…' : 'ذخیره‌ی پیش‌نویس'}
                </button>
                <button type="button" className="secondary-button"
                  onClick={() => setOrderFormOpen(false)}>انصراف</button>
              </div>
            </form>
          )}

          <div className="admin-form">
            <div className="admin-form-grid">
              <label>جستجو
                <input placeholder="شماره‌ی سفارش، کد یا نام تأمین‌کننده"
                  value={orderSearch}
                  onChange={e => setOrderSearch(e.target.value)} />
              </label>
              <label>وضعیت
                <select value={orderStatusFilter}
                  onChange={e => setOrderStatusFilter(e.target.value)}>
                  <option value="">همه</option>
                  {Object.entries(statusLabels).map(([code, label]) => (
                    <option key={code} value={code}>{label}</option>
                  ))}
                </select>
              </label>
            </div>
          </div>

          <div className="table-wrap">
            <table>
              <thead>
                <tr>
                  <th>شماره</th><th>تأمین‌کننده</th><th>انبار مقصد</th>
                  <th>وضعیت</th><th>تحویل مورد انتظار</th>
                  <th>جمع نهایی (تومان)</th><th>عملیات</th>
                </tr>
              </thead>
              <tbody>
                {visibleOrders.length === 0 ? (
                  <tr><td colSpan={7} className="empty-state">
                    سفارش خریدی با این فیلتر پیدا نشد.</td></tr>
                ) : visibleOrders.map(order => (
                  <tr key={order.id}
                    className={selectedOrder?.id === order.id ? 'row-highlight' : ''}>
                    <td>
                      <button type="button" className="text-button"
                        onClick={() => setSelectedOrder(order)}>
                        {order.orderNumber}
                      </button>
                      <br /><small>{dateTimeLabel(order.createdAt)}</small>
                    </td>
                    <td>{order.supplierCode} — {order.supplierName}</td>
                    <td>{order.warehouseName || '—'}</td>
                    <td>
                      <span className={`status ${order.status === 'Cancelled' ? 'status-inactive' : 'status-active'}`}>
                        <i />{order.statusLabel}
                      </span>
                    </td>
                    <td>{dateLabel(order.expectedDeliveryDate)}</td>
                    <td>{money(order.grandTotal)}</td>
                    <td>{orderActionButtons(order)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>

          {receiptOrder && (
            <ReceiptForm
              order={receiptOrder}
              warehouses={warehouses}
              onClose={() => setReceiptOrder(null)}
              onCreated={(updatedOrder, receiptNumber) => {
                setReceiptOrder(null)
                setSelectedOrder(updatedOrder as PurchaseOrder)
                setNotice(
                  `رسید خرید ${receiptNumber} ثبت شد و موجودی انبار به‌روز شد؛ وضعیت سفارش: ${(updatedOrder as PurchaseOrder).statusLabel}.`)
                loadOrders().catch((err: Error) => setError(err.message))
              }}
            />
          )}

          {selectedOrder && (
            <div className="admin-form">
              <h2>جزئیات سفارش خرید {selectedOrder.orderNumber}</h2>
              <div className="admin-form-grid">
                <label>تأمین‌کننده
                  <input disabled
                    value={`${selectedOrder.supplierCode ?? ''} — ${selectedOrder.supplierName ?? ''}`} />
                </label>
                <label>انبار مقصد
                  <input disabled value={selectedOrder.warehouseName ?? '—'} />
                </label>
                <label>وضعیت
                  <input disabled value={selectedOrder.statusLabel} />
                </label>
                <label>مهلت پرداخت عکس‌برداری‌شده
                  <input disabled value={`${money(selectedOrder.paymentTermsDays)} روز`} />
                </label>
                <label>نرخ مالیات عکس‌برداری‌شده
                  <input disabled value={`${money(selectedOrder.taxRatePercent)}٪`} />
                </label>
                <label>تاریخ تحویل مورد انتظار
                  <input disabled value={dateLabel(selectedOrder.expectedDeliveryDate)} />
                </label>
              </div>
              <div className="table-wrap">
                <table>
                  <thead>
                    <tr>
                      <th>کالا</th><th>مقدار</th><th>معادل پایه</th>
                      <th>بهای واحد</th><th>تخفیف</th><th>مالیات</th>
                      <th>جمع ردیف</th><th>دریافتی</th><th>باقی‌مانده</th>
                    </tr>
                  </thead>
                  <tbody>
                    {selectedOrder.lines.map(line => (
                      <tr key={line.id}>
                        <td>{line.productCode} — {line.productName}</td>
                        <td>{money(line.quantity)} {line.unit}</td>
                        <td>{money(line.baseQuantity)} {line.baseUnit}</td>
                        <td>{money(line.unitCost)} تومان
                          <br /><small>پایه: {money(line.baseUnitCost)} تومان</small>
                        </td>
                        <td>{money(line.discountPercent)}٪
                          <br /><small>{money(line.lineDiscountAmount + line.orderDiscountAllocated)} تومان</small>
                        </td>
                        <td>{money(line.taxRatePercent)}٪
                          <br /><small>{money(line.lineTaxAmount)} تومان</small>
                        </td>
                        <td>{money(line.lineTotal)} تومان</td>
                        <td>{money(line.receivedQuantity)} {line.baseUnit}</td>
                        <td>{money(line.remainingQuantity)} {line.baseUnit}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
              <div className="admin-notice">
                جمع خام {money(selectedOrder.subtotal)} تومان،
                تخفیف‌ها {money(selectedOrder.discountTotal)} تومان،
                مالیات {money(selectedOrder.taxTotal)} تومان،
                جمع نهایی {money(selectedOrder.grandTotal)} تومان.
                {selectedOrder.cancelReason
                  ? ` دلیل لغو: ${selectedOrder.cancelReason}` : ''}
                {selectedOrder.completionReason
                  ? ` توضیح تکمیل: ${selectedOrder.completionReason}` : ''}
              </div>
              <div className="admin-actions">
                {orderActionButtons(selectedOrder)}
                {hasPermission('purchase-invoices.view') && (
                  <button type="button" className="secondary-button"
                    onClick={() => setMatchOrderId(
                      matchOrderId === selectedOrder.id
                        ? null : selectedOrder.id)}>
                    تطبیق سه‌جانبه
                  </button>
                )}
                <button type="button" className="secondary-button"
                  onClick={() => setSelectedOrder(null)}>بستن جزئیات</button>
              </div>
              {matchOrderId === selectedOrder.id && (
                <ThreeWayMatchView orderId={selectedOrder.id} />
              )}
            </div>
          )}
        </>
      )}
    </section>
  )
}
