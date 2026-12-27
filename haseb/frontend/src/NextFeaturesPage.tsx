import { useEffect, useState } from 'react'
import { apiFetch } from './api'

const money = (n: number) => new Intl.NumberFormat('fa-IR').format(n || 0)
async function body(res: Response) {
  const b = await res.json().catch(() => ({}))
  if (!res.ok) throw new Error(b.error || 'درخواست انجام نشد.')
  return b
}

// برچسب فارسی وضعیت‌ها و نوع‌ها؛ مقدار خام انگلیسی هرگز به کاربر نشان داده نمی‌شود.
const accountTypeFa: Record<string, string> = {
  Asset: 'دارایی', Liability: 'بدهی', Equity: 'سرمایه', Revenue: 'درآمد', Expense: 'هزینه',
}
const statusFa: Record<string, string> = {
  Posted: 'ثبت‌شده', Reversed: 'برگشت‌خورده', Draft: 'پیش‌نویس', Ready: 'آماده ارسال',
  Submitted: 'ارسال‌شده', Approved: 'تأییدشده', Paid: 'پرداخت‌شده',
  Pending: 'در انتظار تأیید', Confirmed: 'تأییدشده',
}
const sourceFa: Record<string, string> = {
  Sale: 'فروش', Purchase: 'خرید', Payroll: 'حقوق', PayrollPayment: 'پرداخت حقوق',
  Reversal: 'برگشت سند', Manual: 'دستی', Treasury: 'خزانه',
  SalesInvoice: 'فاکتور فروش', PurchaseInvoice: 'فاکتور خرید',
  CustomerReceipt: 'دریافت مشتری', SupplierPayment: 'پرداخت تأمین‌کننده',
  PosSale: 'فروش صندوق', FinancialDocument: 'سند خزانه',
}
const fa = (map: Record<string, string>, v: string) => map[v] || v || '—'

export function NextFeaturesPage() {
  const [tab, setTab] = useState('accounting')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [accounts, setAccounts] = useState<any[]>([])
  const [report, setReport] = useState<any>(null)
  const [journal, setJournal] = useState<any[]>([])
  const [employees, setEmployees] = useState<any[]>([])
  const [einvoices, setEinvoices] = useState<any[]>([])
  const [suggestions, setSuggestions] = useState<any[]>([])
  const [trips, setTrips] = useState<any[]>([])
  const [slots, setSlots] = useState<any[]>([])
  const [emp, setEmp] = useState({ code: '', fullName: '', baseSalary: '' })
  const [period, setPeriod] = useState('')
  const [periodFrom, setPeriodFrom] = useState('')
  const [periodTo, setPeriodTo] = useState('')
  const [runs, setRuns] = useState<any[]>([])
  const [invoices, setInvoices] = useState<any[]>([])
  const [recon, setRecon] = useState<any>(null)
  const [buyer, setBuyer] = useState({ salesInvoiceId: '', buyerTaxId: '' })
  const [tripId, setTripId] = useState('')
  const [route, setRoute] = useState<any>(null)
  const [slotId, setSlotId] = useState('')
  const [ai, setAi] = useState<any>(null)
  const [confirmCounts, setConfirmCounts] = useState<Record<number, string>>({})

  const load = async () => {
    try {
      const [a, r, j, e, t, s, tr, sl, pr, inv, rc] = await Promise.all([
        apiFetch('/api/v1/accounting/accounts'), apiFetch('/api/v1/accounting/reports'),
        apiFetch('/api/v1/accounting/journal'), apiFetch('/api/v1/payroll/employees'),
        apiFetch('/api/v1/tax/einvoices'), apiFetch('/api/v1/visual/ai-suggestions'),
        apiFetch('/api/v1/distribution/trips'), apiFetch('/api/v1/visual/slots'),
        apiFetch('/api/v1/payroll/runs'), apiFetch('/api/v1/invoices?pageSize=100'),
        apiFetch('/api/v1/accounting/reconciliation'),
      ])
      if (a.ok) setAccounts(await a.json())
      if (r.ok) setReport(await r.json())
      if (j.ok) setJournal(await j.json())
      if (e.ok) setEmployees(await e.json())
      if (t.ok) setEinvoices(await t.json())
      if (s.ok) setSuggestions(await s.json())
      if (tr.ok) { const d = await tr.json(); setTrips(d.items || []) }
      if (sl.ok) { const d = await sl.json(); setSlots(d.items || []) }
      if (pr.ok) setRuns(await pr.json())
      if (inv.ok) { const d = await inv.json(); setInvoices(d.items || []) }
      if (rc.ok) setRecon(await rc.json())
    } catch (err) { setError(err instanceof Error ? err.message : 'خطا') }
  }
  useEffect(() => { load() }, [])

  const post = async (url: string, data: any, msg: string) => {
    try {
      setError(''); setNotice('')
      const b = await body(await apiFetch(url, {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(data),
      }))
      setNotice(msg); await load(); return b
    } catch (err) { setError(err instanceof Error ? err.message : 'خطا') }
  }

  const analyzeImage = (file: File) => {
    const img = new Image()
    img.onload = () => {
      const canvas = document.createElement('canvas')
      const w = Math.min(320, img.width), h = Math.round(img.height * w / img.width)
      canvas.width = w; canvas.height = h
      const ctx = canvas.getContext('2d')!
      ctx.drawImage(img, 0, 0, w, h)
      const px = ctx.getImageData(0, 0, w, h).data
      const dark = new Uint8Array(w * h)
      for (let i = 0; i < w * h; i++) {
        const lum = 0.299 * px[i * 4] + 0.587 * px[i * 4 + 1] + 0.114 * px[i * 4 + 2]
        dark[i] = lum < 140 ? 1 : 0
      }
      const seen = new Uint8Array(w * h); let components = 0
      for (let i = 0; i < w * h; i++) {
        if (!dark[i] || seen[i]) continue
        let size = 0; const stack = [i]; seen[i] = 1
        while (stack.length) {
          const cur = stack.pop()!; size++
          const x = cur % w
          for (const n of [cur - 1, cur + 1, cur - w, cur + w]) {
            if (n < 0 || n >= w * h || seen[n] || !dark[n]) continue
            if (Math.abs((n % w) - x) > 1) continue
            seen[n] = 1; stack.push(n)
          }
        }
        if (size >= 80) components++
      }
      setAi({ count: components, confidence: null, name: file.name })
      setNotice('شمارش آزمایشی انجام شد؛ حتماً با چشم تأیید کنید.')
    }
    img.src = URL.createObjectURL(file)
  }

  const slotName = (id: number) => {
    const s = slots.find((x: any) => x.id === id)
    return s ? `${s.locationName} — ${s.productName}` : `قفسه ${id}`
  }

  return (
    <section className="page-content next-page">
      <div className="page-heading"><div>
        <div className="eyebrow">مالی و وصول</div>
        <h1>حسابداری، حقوق، مودیان، GPS و شمارش تصویری</h1>
        <p>سند تراز، فیش حقوقی، صورتحساب آماده ارسال، موقعیت سفر و پیشنهاد شمارش با تأیید انسانی.</p>
      </div></div>
      {error && <div className="alert error">{error}</div>}
      {notice && <div className="alert success">{notice}</div>}
      <div className="tabs" role="tablist">
        {[['accounting', 'حسابداری'], ['payroll', 'حقوق و دستمزد'], ['tax', 'سامانه مودیان'], ['gps', 'GPS و مسیر'], ['ai', 'شمارش تصویری']].map(([k, v]) => (
          <button key={k} role="tab" aria-selected={tab === k} className={tab === k ? 'selected' : ''} onClick={() => setTab(k)}>{v}</button>
        ))}
      </div>

      {tab === 'accounting' && <>
        <div className="stats-grid">
          <div className="stat-card"><span>جمع بدهکار</span><strong>{money(report?.totalDebit)}</strong></div>
          <div className="stat-card"><span>جمع بستانکار</span><strong>{money(report?.totalCredit)}</strong></div>
          <div className="stat-card"><span>سود خالص</span><strong>{money(report?.profitLoss?.net)}</strong></div>
          <div className="stat-card"><span>دارایی</span><strong>{money(report?.balanceSheet?.assets)}</strong></div>
        </div>
        <div className="table-card"><h3 className="next-card-title">تراز آزمایشی</h3>
          <div className="table-wrap"><table>
            <thead><tr><th>کد</th><th>حساب</th><th>نوع</th><th>مانده</th></tr></thead>
            <tbody>{(report?.trialBalance?.length ? report.trialBalance : accounts).map((a: any) => (
              <tr key={a.code}><td>{a.code}</td><td>{a.name}</td><td>{fa(accountTypeFa, a.type)}</td><td>{money(a.balance || 0)}</td></tr>
            ))}</tbody>
          </table></div>
        </div>
        <div className="table-card"><h3 className="next-card-title">آشتی اسناد واقعی با دفتر</h3>
          <p className="next-note">سندخورده: {money(recon?.postedCount)} — جاافتاده: {money(recon?.missingCount)} — ناهم‌خوان: {money(recon?.mismatchedCount)}. سند خودکار فقط از فاکتور، دریافت، پرداخت و سند خزانه‌ی واقعی ساخته می‌شود؛ مبلغ دستی گرفته نمی‌شود.</p>
          <button className="primary-button" disabled={!recon?.missingCount}
            onClick={() => post('/api/v1/accounting/reconciliation/post-missing', {}, 'اسناد جاافتاده ثبت شدند.')}>ثبت اسناد جاافتاده</button>
        </div>
        <div className="table-card"><h3 className="next-card-title">دفتر روزنامه</h3>
          <div className="table-wrap"><table>
            <thead><tr><th>شماره</th><th>شرح</th><th>منبع</th><th>مبلغ</th><th>وضعیت</th></tr></thead>
            <tbody>{journal.map((j: any) => (
              <tr key={j.id}><td>{j.number}</td><td>{j.description}</td><td>{fa(sourceFa, j.sourceType)}</td><td>{money(j.totalDebit)}</td><td>{fa(statusFa, j.status)}</td></tr>
            ))}</tbody>
          </table></div>
        </div>
      </>}

      {tab === 'payroll' && <>
        <div className="table-card">
          <h3 className="next-card-title">ثبت کارکن تازه</h3>
          <div className="form-row">
            <label>کد کارکن<input placeholder="مثل E-106" value={emp.code} onChange={e => setEmp({ ...emp, code: e.target.value })} /></label>
            <label>نام و نام خانوادگی<input placeholder="نام کارکن" value={emp.fullName} onChange={e => setEmp({ ...emp, fullName: e.target.value })} /></label>
            <label>حقوق پایه (تومان)<input placeholder="مثل ۱۷٬۶۰۰٬۰۰۰" inputMode="numeric" value={emp.baseSalary} onChange={e => setEmp({ ...emp, baseSalary: e.target.value })} /></label>
            <button className="primary-button" disabled={!emp.code || !emp.fullName || !emp.baseSalary}
              onClick={() => post('/api/v1/payroll/employees', { code: emp.code, fullName: emp.fullName, baseSalary: Number(emp.baseSalary.replace(/[^\d]/g, '')) }, 'کارکن ثبت شد.')}>ثبت کارکن</button>
          </div>
        </div>
        <div className="table-card">
          <h3 className="next-card-title">محاسبه حقوق دوره</h3>
          <div className="form-row">
            <label>نام دوره<input placeholder="مثل ۱۴۰۵-۰۹" value={period} onChange={e => setPeriod(e.target.value)} /></label>
            <label>از تاریخ<input type="date" value={periodFrom} onChange={e => setPeriodFrom(e.target.value)} /></label>
            <label>تا تاریخ<input type="date" value={periodTo} onChange={e => setPeriodTo(e.target.value)} /></label>
            <button className="primary-button" disabled={!period || !periodFrom || !periodTo}
              onClick={async () => { const run = await post('/api/v1/payroll/runs', { periodName: period, periodFrom, periodTo }, 'حقوق محاسبه شد.'); if (run?.id) setNotice(`حقوق دوره «${period}» محاسبه شد؛ جمع خالص ${money(run.totalNet)} تومان.`) }}>محاسبه حقوق</button>
          </div>
          <p className="next-note">حضور و اضافه‌کاری فقط داخل همین بازه حساب می‌شود و برای هر دوره فقط یک اجرا ساخته می‌شود. تأیید و پرداخت باید با نفرهای جدا از سازنده انجام شود.</p>
        </div>
        <div className="table-card"><h3 className="next-card-title">اجراهای حقوق</h3>
          <div className="table-wrap"><table>
            <thead><tr><th>دوره</th><th>بازه</th><th>ناخالص</th><th>کسورات</th><th>خالص</th><th>وضعیت</th><th>تأیید</th><th>پرداخت</th></tr></thead>
            <tbody>{runs.map((r: any) => (
              <tr key={r.id}><td>{r.periodName}</td><td>{r.periodFrom} تا {r.periodTo}</td>
                <td>{money(r.totalGross)}</td><td>{money(r.totalDeductions)}</td><td>{money(r.totalNet)}</td>
                <td>{fa(statusFa, r.status)}</td>
                <td>{r.status === 'Draft'
                  ? <button onClick={() => post(`/api/v1/payroll/runs/${r.id}/approve`, {}, 'حقوق تأیید و سندش ثبت شد.')}>تأیید</button> : '—'}</td>
                <td>{r.status === 'Approved'
                  ? <button onClick={() => post(`/api/v1/payroll/runs/${r.id}/pay`, {}, 'حقوق پرداخت شد.')}>پرداخت</button> : '—'}</td></tr>
            ))}</tbody>
          </table></div>
        </div>
        <div className="table-card"><h3 className="next-card-title">کارکنان</h3>
          <div className="table-wrap"><table>
            <thead><tr><th>کد</th><th>نام</th><th>حقوق پایه (تومان)</th></tr></thead>
            <tbody>{employees.map((e: any) => (
              <tr key={e.id}><td>{e.code}</td><td>{e.fullName}</td><td>{money(e.baseSalary)}</td></tr>
            ))}</tbody>
          </table></div>
        </div>
      </>}

      {tab === 'tax' && <>
        <p className="next-note">ارسال رسمی فقط با کلید و قرارداد شرکت انجام می‌شود؛ اینجا صورتحساب اعتبارسنجی و آماده ارسال می‌شود و دکمه‌ی ارسال، در نبود کلید، دلیل روشن نشان می‌دهد.</p>
        <div className="table-card">
          <h3 className="next-card-title">آماده‌سازی صورتحساب الکترونیکی</h3>
          <div className="form-row">
            <label>فاکتور فروش واقعی
              <select value={buyer.salesInvoiceId} onChange={e => setBuyer({ ...buyer, salesInvoiceId: e.target.value })}>
                <option value="">فاکتور را انتخاب کنید…</option>
                {invoices.map((inv: any) => (
                  <option key={inv.id} value={inv.id}>{inv.invoiceNumber} — {inv.customerName} — {money(inv.grandTotal)} تومان</option>
                ))}
              </select>
            </label>
            <label>شناسه مالیاتی خریدار (اگر روی مشتری نیست)<input placeholder="شناسه مالیاتی" inputMode="numeric" value={buyer.buyerTaxId} onChange={e => setBuyer({ ...buyer, buyerTaxId: e.target.value })} /></label>
            <button className="primary-button" disabled={!buyer.salesInvoiceId}
              onClick={() => post('/api/v1/tax/einvoices', { salesInvoiceId: Number(buyer.salesInvoiceId), buyerTaxId: buyer.buyerTaxId || null }, 'صورتحساب از فاکتور واقعی آماده شد.')}>آماده‌سازی صورتحساب</button>
          </div>
          <p className="next-note">خریدار و مبلغ‌ها از خود فاکتور فروش خوانده می‌شود؛ مبلغ دستی گرفته نمی‌شود و برای هر فاکتور فقط یک صورتحساب ساخته می‌شود.</p>
        </div>
        <div className="table-card"><h3 className="next-card-title">صورتحساب‌ها</h3>
          <div className="table-wrap"><table>
            <thead><tr><th>خریدار</th><th>جمع (تومان)</th><th>وضعیت</th><th>خطای اعتبارسنجی</th><th>ارسال رسمی</th></tr></thead>
            <tbody>{einvoices.map((e: any) => (
              <tr key={e.id}><td>{e.buyerName}</td><td>{money(e.total)}</td><td>{fa(statusFa, e.status)}</td><td>{e.validationErrors || '—'}</td>
                <td><button disabled={e.status !== 'Ready'} title={e.status !== 'Ready' ? 'اول خطاهای اعتبارسنجی را رفع کنید' : 'ارسال رسمی با کلید شرکت'}
                  onClick={() => post(`/api/v1/tax/einvoices/${e.id}/submit`, {}, 'صورتحساب ارسال شد.')}>ارسال به مودیان</button></td></tr>
            ))}</tbody>
          </table></div>
        </div>
      </>}

      {tab === 'gps' && <>
        <div className="table-card">
          <h3 className="next-card-title">موقعیت و ترتیب توقف سفر</h3>
          <div className="form-row">
            <label>سفر توزیع
              <select value={tripId} onChange={e => { setTripId(e.target.value); setRoute(null) }}>
                <option value="">سفر را انتخاب کنید…</option>
                {trips.map((t: any) => (
                  <option key={t.id} value={t.id}>{t.tripNumber} — {t.statusLabel || fa(statusFa, t.status)}{t.vehiclePlate ? ` — خودرو ${t.vehiclePlate}` : ''}</option>
                ))}
              </select>
            </label>
            <button className="primary-button" disabled={!tripId}
              onClick={() => navigator.geolocation.getCurrentPosition(
                p => post('/api/v1/distribution/locations', { distributionTripId: Number(tripId), latitude: p.coords.latitude, longitude: p.coords.longitude }, 'موقعیت ثبت شد.'),
                () => setError('دسترسی موقعیت داده نشد.'))}>ثبت موقعیت من</button>
            <button className="secondary-button" disabled={!tripId}
              onClick={async () => { try { setError(''); setRoute(await body(await apiFetch(`/api/v1/distribution/trips/${tripId}/route-suggestion`))) } catch (err) { setError(err instanceof Error ? err.message : 'خطا') } }}>پیشنهاد ترتیب توقف</button>
          </div>
          {trips.length === 0 && <p className="next-note">سفری برای انتخاب نیست؛ اول در بخش «سفرهای توزیع» سفر بسازید.</p>}
          <p className="next-note">موقعیت فقط برای سفر باز و راننده‌ی همان سفر ثبت می‌شود؛ سفر تکمیل/بسته/لغوشده موقعیت نمی‌پذیرد و موقعیت‌ها پس از دوره‌ی نگهداری (پیش‌فرض ۹۰ روز) پاک‌سازی می‌شوند.</p>
          {route && (route.stops?.length
            ? <ol className="next-route">{route.stops.map((s: any) => (
                <li key={s.stopId}>{s.customerName} — <a href={s.mapUrl} target="_blank" rel="noreferrer">نمایش روی نقشه</a></li>))}</ol>
            : <p className="next-note">برای توقف‌های این سفر مختصات مشتری ثبت نشده است.</p>)}
        </div>
      </>}

      {tab === 'ai' && <>
        <p className="next-note">نمونه آزمایشی: بسته‌های تیره و جدا در عکس شمرده می‌شوند؛ دقت آن روی قفسه واقعی اندازه‌گیری نشده، اطمینان کالیبره‌نشده است، عکس روی سرور ذخیره نمی‌شود و تأیید انسانی لازم دارد. تأیید شمارش موجودی انبار را تغییر نمی‌دهد.</p>
        <div className="table-card">
          <h3 className="next-card-title">شمارش تازه از عکس قفسه</h3>
          <div className="form-row">
            <label>قفسه
              <select value={slotId} onChange={e => setSlotId(e.target.value)}>
                <option value="">قفسه را انتخاب کنید…</option>
                {slots.map((s: any) => (
                  <option key={s.id} value={s.id}>{s.locationName} — {s.productName} (ظرفیت {s.capacity})</option>
                ))}
              </select>
            </label>
            <label>عکس قفسه<input type="file" accept="image/*" onChange={e => e.target.files?.[0] && analyzeImage(e.target.files[0])} /></label>
            {ai && <div className="next-ai-result">
              <strong>پیشنهاد شمارش آزمایشی: {ai.count} عدد — اطمینان کالیبره‌نشده و نامشخص؛ عکس روی سرور ذخیره نمی‌شود</strong>
              <button className="primary-button" disabled={!slotId}
                onClick={() => post('/api/v1/visual/ai-suggestions', { shelfSlotId: Number(slotId), imageRef: `local-file:${ai.name}`, suggestedCount: ai.count, confidence: null }, 'پیشنهاد شمارش ثبت شد؛ حالا در جدول زیر تأییدش کنید.')}>ثبت پیشنهاد</button>
            </div>}
          </div>
          {slots.length === 0 && <p className="next-note">قفسه‌ای تعریف نشده است؛ اول در «صندوق و انبارگردانی تصویری» قفسه بسازید.</p>}
        </div>
        <div className="table-card"><h3 className="next-card-title">پیشنهادهای شمارش</h3>
          <div className="table-wrap"><table>
            <thead><tr><th>قفسه</th><th>پیشنهاد</th><th>اطمینان</th><th>وضعیت</th><th>عدد تأییدشده</th><th>تأیید انسانی</th></tr></thead>
            <tbody>{suggestions.map((s: any) => (
              <tr key={s.id}><td>{slotName(s.shelfSlotId)}</td><td>{s.suggestedCount}</td><td>{s.confidence == null ? 'نامشخص (کالیبره‌نشده)' : `${Math.round(s.confidence * 100)}٪ (تأییدنشده)`}</td>
                <td>{fa(statusFa, s.status)}</td>
                <td>{s.status === 'Confirmed'
                  ? (s.confirmedCount ?? '—')
                  : <input inputMode="numeric" aria-label="عدد تأییدشده" value={confirmCounts[s.id] ?? String(s.suggestedCount)}
                      onChange={e => setConfirmCounts({ ...confirmCounts, [s.id]: e.target.value })} />}</td>
                <td>{s.status === 'Confirmed' ? '—' : (
                  <button onClick={() => post(`/api/v1/visual/ai-suggestions/${s.id}/confirm`,
                    { confirmedCount: Number((confirmCounts[s.id] ?? String(s.suggestedCount)).replace(/[^\d]/g, '') || 0) },
                    'شمارش تأیید شد.')}>تأیید شمارش</button>)}</td></tr>
            ))}</tbody>
          </table></div>
        </div>
      </>}
    </section>
  )
}
