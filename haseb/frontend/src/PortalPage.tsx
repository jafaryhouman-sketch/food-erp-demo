import { useEffect, useState } from 'react'
import { apiFetch } from './api'

// پورتال مشتری: فقط سفارش‌ها، فاکتورها و مانده‌ی خود مشتری.
// سرور مشتری را از پیوند حساب کاربری تشخیص می‌دهد؛ هیچ شناسه‌ای از
// مرورگر فرستاده نمی‌شود، پس دیدن داده‌ی مشتری دیگر ممکن نیست.

type PortalMe = { customerCode: string; customerName: string; creditLimit: number; customerIsActive: boolean }
type PortalOrder = { id: number; orderNumber: string; statusLabel: string; grandTotal: number }
type PortalInvoice = { id: number; invoiceNumber: string; statusLabel: string; grandTotal: number; amountRemaining: number }
type PortalBalance = { balance: number; creditLimit: number; availableCredit: number; openInvoiceTotal: number; overdueInvoiceTotal: number }

const money = (n: number) => new Intl.NumberFormat('fa-IR').format(n)

export function PortalPage() {
  const [me, setMe] = useState<PortalMe | null>(null)
  const [orders, setOrders] = useState<PortalOrder[]>([])
  const [invoices, setInvoices] = useState<PortalInvoice[]>([])
  const [balance, setBalance] = useState<PortalBalance | null>(null)
  const [error, setError] = useState('')

  useEffect(() => {
    (async () => {
      try {
        const [meRes, ordersRes, invoicesRes, balanceRes] = await Promise.all([
          apiFetch('/api/v1/portal/me'),
          apiFetch('/api/v1/portal/orders?pageSize=50'),
          apiFetch('/api/v1/portal/invoices?pageSize=50'),
          apiFetch('/api/v1/portal/balance'),
        ])
        if (!meRes.ok) throw new Error('دسترسی به حساب مشتری ممکن نشد.')
        setMe(await meRes.json())
        if (ordersRes.ok) setOrders((await ordersRes.json()).items ?? [])
        if (invoicesRes.ok) setInvoices((await invoicesRes.json()).items ?? [])
        if (balanceRes.ok) setBalance(await balanceRes.json())
      } catch (err) {
        setError(err instanceof Error ? err.message : 'خطا در بارگذاری')
      }
    })()
  }, [])

  return (
    <section className="page-content">
      <div className="page-heading">
        <div>
          <div className="eyebrow">حساب مشتری</div>
          <h1>{me ? `${me.customerName} (${me.customerCode})` : 'حساب من'}</h1>
          <p>سفارش‌ها، فاکتورها و مانده‌ی حساب شما</p>
        </div>
      </div>
      {error && <div className="auth-error" role="alert">{error}</div>}
      {balance && (
        <section className="stats-grid">
          <article className="stat-card"><div><span>مانده بدهی</span><strong>{money(balance.balance)} تومان</strong></div></article>
          <article className="stat-card"><div><span>اعتبار قابل استفاده</span><strong>{money(balance.availableCredit)} تومان</strong></div></article>
          <article className="stat-card"><div><span>مبلغ سررسید گذشته</span><strong>{money(balance.overdueInvoiceTotal)} تومان</strong></div></article>
        </section>
      )}
      <section className="table-card">
        <div className="table-heading"><h2>سفارش‌های من</h2><span>{money(orders.length)} سفارش</span></div>
        <div className="table-wrap"><table>
          <thead><tr><th>شماره سفارش</th><th>وضعیت</th><th>مبلغ</th></tr></thead>
          <tbody>{orders.map(o => (
            <tr key={o.id}><td>{o.orderNumber}</td><td>{o.statusLabel}</td><td className="price-cell">{money(o.grandTotal)} <small>تومان</small></td></tr>
          ))}</tbody>
        </table></div>
        {orders.length === 0 && <div className="empty-state">هنوز سفارشی ثبت نشده است.</div>}
      </section>
      <section className="table-card" style={{ marginTop: 16 }}>
        <div className="table-heading"><h2>فاکتورهای من</h2><span>{money(invoices.length)} فاکتور</span></div>
        <div className="table-wrap"><table>
          <thead><tr><th>شماره فاکتور</th><th>وضعیت</th><th>مبلغ</th><th>مانده</th></tr></thead>
          <tbody>{invoices.map(i => (
            <tr key={i.id}><td>{i.invoiceNumber}</td><td>{i.statusLabel}</td>
              <td className="price-cell">{money(i.grandTotal)} <small>تومان</small></td>
              <td className="price-cell">{money(i.amountRemaining)} <small>تومان</small></td></tr>
          ))}</tbody>
        </table></div>
        {invoices.length === 0 && <div className="empty-state">هنوز فاکتوری صادر نشده است.</div>}
      </section>
    </section>
  )
}
