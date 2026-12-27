import { useEffect, useState } from 'react'
import { apiFetch, hasPermission } from './api'

// صندوق فروشگاهی + انبارگردانی تصویری روزانه.
// شمارش تصویری در این نسخه مشاهده‌ی ساخت‌یافته‌ی انسانی است (با عکس/
// فیلم مرجع)؛ پیشنهاد هوش مصنوعی فقط با برچسب و تأیید انسانی وارد
// می‌شود و هیچ اصلاح موجودی خودکاری بدون تأیید مدیر انجام نمی‌شود.

type PosProduct = { id: number; code: string; barcode?: string; name: string; unit: string; price: number; available: number }
type Shift = { id: number; number: string; warehouseId: number; openingCash: number; status: string; expectedCash?: number; countedCash?: number; cashDifference?: number }
type Sale = { id: number; number: string; kind: string; total: number; cashAmount: number; cardAmount: number; changeAmount: number; taxAmount: number; lines: { productName: string; quantity: number; unitPrice: number; lineTotal: number }[] }
type Slot = { id: number; code: string; locationName: string; locationType: string; productId: number; productName: string; unit: string; capacity: number; lowThreshold: number; expectedQuantity: number; isLow: boolean }
type Session = { id: number; number: string; status: string; varianceCount: number; lines: { slotCode: string; productName: string; capacity: number; expectedQuantity: number; observedQuantity: number; variance: number; status: string }[] }

const money = (n: number) => new Intl.NumberFormat('fa-IR').format(n)

async function jsonOrThrow(res: Response) {
  const body = await res.json().catch(() => ({}))
  if (!res.ok) throw new Error(body.error || 'درخواست انجام نشد.')
  return body
}

export function RetailPage() {
  const [tab, setTab] = useState<'pos' | 'visual'>('pos')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [shift, setShift] = useState<Shift | null>(null)
  const [openingCash, setOpeningCash] = useState('0')
  const [countedCash, setCountedCash] = useState('')
  const [query, setQuery] = useState('')
  const [products, setProducts] = useState<PosProduct[]>([])
  const [cart, setCart] = useState<{ product: PosProduct; quantity: number }[]>([])
  const [cash, setCash] = useState('')
  const [card, setCard] = useState('')
  const [discount, setDiscount] = useState('0')
  const [discountReason, setDiscountReason] = useState('')
  const [lastSale, setLastSale] = useState<Sale | null>(null)
  const [dayReport, setDayReport] = useState<{ saleCount: number; returnCount: number; grossTotal: number; cashTotal: number; cardTotal: number; items: Sale[] } | null>(null)
  const [slots, setSlots] = useState<Slot[]>([])
  const [observed, setObserved] = useState<Record<number, string>>({})
  const [mediaRef, setMediaRef] = useState('')
  const [sessions, setSessions] = useState<Session[]>([])
  const [slotForm, setSlotForm] = useState({ code: '', locationName: '', locationType: 'Shelf', productId: '', capacity: '', lowThreshold: '0', baselineMediaReference: '' })

  const loadPos = async () => {
    const [shiftRes, prodRes] = await Promise.all([
      apiFetch('/api/v1/pos/shifts/current'),
      apiFetch('/api/v1/pos/products'),
    ])
    if (shiftRes.ok) setShift((await shiftRes.json()).shift)
    if (prodRes.ok) setProducts((await prodRes.json()).items ?? [])
    if (hasPermission('pos.report.view')) {
      const report = await apiFetch('/api/v1/pos/sales')
      if (report.ok) setDayReport(await report.json())
    }
  }
  const loadVisual = async () => {
    const [slotRes, sessionRes] = await Promise.all([
      apiFetch('/api/v1/visual/slots'),
      apiFetch('/api/v1/visual/sessions'),
    ])
    if (slotRes.ok) setSlots((await slotRes.json()).items ?? [])
    if (sessionRes.ok) setSessions((await sessionRes.json()).items ?? [])
  }
  useEffect(() => { loadPos().catch(e => setError(e.message)); loadVisual().catch(() => {}) }, [])

  const search = async () => {
    try {
      const res = await apiFetch(`/api/v1/pos/products?q=${encodeURIComponent(query)}`)
      const body = await jsonOrThrow(res)
      setProducts(body.items ?? [])
      if ((body.items ?? []).length === 1) addToCart(body.items[0])
    } catch (e) { setError(e instanceof Error ? e.message : 'خطا') }
  }
  const addToCart = (product: PosProduct) => {
    setCart(prev => {
      const found = prev.find(x => x.product.id === product.id)
      return found
        ? prev.map(x => x.product.id === product.id ? { ...x, quantity: x.quantity + 1 } : x)
        : [...prev, { product, quantity: 1 }]
    })
  }
  const subtotal = cart.reduce((sum, x) => sum + x.product.price * x.quantity, 0)
  const estimatedTotal = subtotal * 1.1 - Number(discount || 0)

  const run = async (fn: () => Promise<void>) => {
    setError(''); setNotice('')
    try { await fn() } catch (e) { setError(e instanceof Error ? e.message : 'خطا') }
  }

  return (
    <section className="page-content">
      <div className="page-heading">
        <div>
          <div className="eyebrow">خرده‌فروشی</div>
          <h1>صندوق و انبارگردانی تصویری</h1>
          <p>فروش سریع با بارکد، شیفت و بستن روز؛ مشاهده روزانه قفسه و یخچال و مقایسه با موجودی صندوق</p>
        </div>
      </div>
      {error && <div className="auth-error" role="alert">{error}</div>}
      {notice && <div className="auth-success" role="status">{notice}</div>}
      <div className="tabs">
        <button className={tab === 'pos' ? 'selected' : ''} onClick={() => setTab('pos')}>صندوق فروش</button>
        <button className={tab === 'visual' ? 'selected' : ''} onClick={() => setTab('visual')}>انبارگردانی تصویری</button>
      </div>

      {tab === 'pos' && (
        <>
          <section className="table-card">
            <div className="table-heading"><h2>شیفت صندوق</h2><span>{shift ? `${shift.number} — باز` : 'شیفت بازی ندارید'}</span></div>
            {!shift ? (
              <div className="form-row">
                <label>موجودی نقد اول شیفت (تومان)<input inputMode="numeric" value={openingCash} onChange={e => setOpeningCash(e.target.value)} /></label>
                <button onClick={() => run(async () => {
                  const body = await jsonOrThrow(await apiFetch('/api/v1/pos/shifts/open', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ warehouseId: null, openingCash: Number(openingCash || 0) }) }))
                  setShift(body); setNotice(`شیفت ${body.number} باز شد.`)
                })}>باز کردن شیفت</button>
              </div>
            ) : (
              <div className="form-row">
                <label>شمارش نقد پایان شیفت (تومان)<input inputMode="numeric" value={countedCash} onChange={e => setCountedCash(e.target.value)} /></label>
                <button onClick={() => run(async () => {
                  const body = await jsonOrThrow(await apiFetch(`/api/v1/pos/shifts/${shift.id}/close`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ countedCash: Number(countedCash || 0) }) }))
                  setShift(null)
                  setNotice(`شیفت بسته شد. نقد مورد انتظار ${money(body.expectedCash)}، شمارش ${money(body.countedCash)}، اختلاف ${money(body.cashDifference)} تومان.`)
                  await loadPos()
                })}>بستن شیفت و روز</button>
              </div>
            )}
          </section>

          <section className="table-card">
            <div className="table-heading"><h2>فروش سریع</h2><span>بارکد را اسکن یا کد/نام کالا را جستجو کنید</span></div>
            <div className="form-row">
              <input dir="ltr" placeholder="Barcode / Code" value={query} onChange={e => setQuery(e.target.value)}
                onKeyDown={e => { if (e.key === 'Enter') search() }} />
              <button onClick={search}>جستجو و افزودن</button>
            </div>
            <div className="table-wrap"><table>
              <thead><tr><th>کد</th><th>کالا</th><th>قیمت</th><th>موجودی قابل فروش</th><th></th></tr></thead>
              <tbody>
                {products.map(p => (
                  <tr key={p.id}><td dir="ltr">{p.barcode || p.code}</td><td>{p.name}</td>
                    <td>{money(p.price)} تومان</td><td>{money(p.available)} {p.unit}</td>
                    <td><button onClick={() => addToCart(p)}>افزودن</button></td></tr>
                ))}
              </tbody>
            </table></div>
          </section>

          <section className="table-card">
            <div className="table-heading"><h2>سبد</h2><span>جمع تقریبی با مالیات: {money(Math.round(estimatedTotal))} تومان</span></div>
            <div className="table-wrap"><table>
              <thead><tr><th>کالا</th><th>تعداد</th><th>جمع</th><th></th></tr></thead>
              <tbody>
                {cart.map(x => (
                  <tr key={x.product.id}><td>{x.product.name}</td>
                    <td><input type="number" min="0" step="any" value={x.quantity}
                      onChange={e => setCart(cart.map(y => y.product.id === x.product.id ? { ...y, quantity: Number(e.target.value) } : y))} /></td>
                    <td>{money(x.product.price * x.quantity)} تومان</td>
                    <td><button onClick={() => setCart(cart.filter(y => y.product.id !== x.product.id))}>حذف</button></td></tr>
                ))}
              </tbody>
            </table></div>
            <div className="form-row">
              <label>تخفیف (تومان)<input inputMode="numeric" value={discount} onChange={e => setDiscount(e.target.value)} /></label>
              <label>دلیل تخفیف<input placeholder="برای تخفیف الزامی است" value={discountReason} onChange={e => setDiscountReason(e.target.value)} /></label>
              <label>نقد (تومان)<input inputMode="numeric" value={cash} onChange={e => setCash(e.target.value)} /></label>
              <label>کارت (تومان)<input inputMode="numeric" value={card} onChange={e => setCard(e.target.value)} /></label>
              <button disabled={!shift || cart.length === 0} onClick={() => run(async () => {
                const body = await jsonOrThrow(await apiFetch('/api/v1/pos/sales', {
                  method: 'POST', headers: { 'Content-Type': 'application/json' },
                  body: JSON.stringify({
                    shiftId: shift!.id,
                    lines: cart.map(x => ({ productId: x.product.id, quantity: x.quantity })),
                    cashAmount: Number(cash || 0), cardAmount: Number(card || 0),
                    discountAmount: Number(discount || 0),
                    discountReason: discountReason || null,
                    // تأیید تخفیف بالاتر از سقف فقط با دسترسی مدیر مغازه.
                    discountApproved: hasPermission('pos.discount.approve'),
                    idempotencyKey: crypto.randomUUID(),
                  }),
                }))
                setLastSale(body); setCart([]); setCash(''); setCard(''); setDiscount('0'); setDiscountReason('')
                setNotice(`فروش ${body.number} ثبت شد؛ جمع ${money(body.total)} تومان، برگشت پول ${money(body.changeAmount)} تومان.`)
                await loadPos()
              })}>ثبت فروش</button>
            </div>
            {lastSale && (
              <div className="receipt">
                <h3>رسید {lastSale.number}</h3>
                {lastSale.lines.map((l, i) => <div key={i}>{l.productName} × {money(l.quantity)} — {money(l.lineTotal)} تومان</div>)}
                <div>مالیات: {money(lastSale.taxAmount)} تومان | جمع: {money(lastSale.total)} تومان</div>
                <button onClick={() => window.print()}>چاپ رسید</button>
                {hasPermission('pos.return') && shift && (
                  <button onClick={() => run(async () => {
                    const reason = window.prompt('دلیل برگشت فروش چیست؟')
                    if (!reason) return
                    const body = await jsonOrThrow(await apiFetch(`/api/v1/pos/sales/${lastSale.id}/return`, {
                      method: 'POST', headers: { 'Content-Type': 'application/json' },
                      body: JSON.stringify({
                        shiftId: shift.id, reason,
                        idempotencyKey: crypto.randomUUID(),
                      }),
                    }))
                    setNotice(`برگشت ${body.number} ثبت شد و کالا به انبار برگشت.`)
                    setLastSale(null); await loadPos()
                  })}>برگشت این فروش</button>
                )}
              </div>
            )}
          </section>

          {dayReport && (
            <section className="stats-grid">
              <article className="stat-card"><div><span>فروش امروز</span><strong>{money(dayReport.saleCount)} فاکتور — {money(dayReport.grossTotal)} تومان</strong></div></article>
              <article className="stat-card"><div><span>نقد امروز</span><strong>{money(dayReport.cashTotal)} تومان</strong></div></article>
              <article className="stat-card"><div><span>کارت امروز</span><strong>{money(dayReport.cardTotal)} تومان</strong></div></article>
              <article className="stat-card"><div><span>برگشت امروز</span><strong>{money(dayReport.returnCount)}</strong></div></article>
            </section>
          )}
        </>
      )}

      {tab === 'visual' && (
        <>
          <section className="table-card">
            <div className="table-heading"><h2>قفسه‌ها و ظرفیت</h2><span>آزمایشی — مورد انتظار، تخصیص موجودی انبار به قفسه‌هاست؛ دفتر قفسه هنوز وجود ندارد</span></div>
            <div className="table-wrap"><table>
              <thead><tr><th>کد</th><th>محل</th><th>کالا</th><th>ظرفیت</th><th>مورد انتظار</th><th>مشاهده امروز</th><th>وضعیت</th></tr></thead>
              <tbody>
                {slots.map(slot => (
                  <tr key={slot.id}>
                    <td dir="ltr">{slot.code}</td><td>{slot.locationName}</td><td>{slot.productName}</td>
                    <td>{money(slot.capacity)} {slot.unit}</td><td>{money(slot.expectedQuantity)}</td>
                    <td><input type="number" min="0" max={slot.capacity} step="any"
                      value={observed[slot.id] ?? ''} placeholder={String(slot.expectedQuantity)}
                      onChange={e => setObserved({ ...observed, [slot.id]: e.target.value })} /></td>
                    <td>{slot.expectedQuantity === 0 ? 'خالی' : slot.isLow ? 'کم' : 'عادی'}</td>
                  </tr>
                ))}
              </tbody>
            </table></div>
            <div className="form-row">
              <label>نشانی عکس/فیلم امروز<input dir="ltr" value={mediaRef} onChange={e => setMediaRef(e.target.value)} placeholder="https://…/shelf.jpg یا media/shelf.jpg" /></label>
              <button disabled={slots.length === 0} onClick={() => run(async () => {
                const counts = slots
                  .filter(s => observed[s.id] !== undefined && observed[s.id] !== '')
                  .map(s => ({ slotId: s.id, observedQuantity: Number(observed[s.id]), countMethod: 'Manual', confidencePercent: null, note: null }))
                if (counts.length === 0) throw new Error('مشاهده حداقل یک قفسه را وارد کنید.')
                const body = await jsonOrThrow(await apiFetch('/api/v1/visual/sessions', {
                  method: 'POST', headers: { 'Content-Type': 'application/json' },
                  body: JSON.stringify({ warehouseId: null, mediaReference: mediaRef || null, note: null, counts }),
                }))
                setNotice(`انبارگردانی ${body.number} ثبت شد؛ ${money(body.varianceCount)} مغایرت برای بررسی مدیر.`)
                setObserved({}); await loadVisual()
              })}>ثبت مشاهده روزانه</button>
            </div>
            <p>شمارش این نسخه مشاهده انسانی با مرجع عکس/فیلم است (https یا media/… یا local-file:نام فایل؛ فایل روی سرور ذخیره نمی‌شود). مغایرت قفسه موجودی انبار را اصلاح نمی‌کند؛ اصلاح فقط با انبارگردانی دوره‌ای کل انبار است.</p>
          </section>

          {hasPermission('visual.manage') && (
            <section className="table-card">
              <div className="table-heading"><h2>تعریف قفسه تازه</h2></div>
              <div className="form-row">
                <label>کد<input dir="ltr" value={slotForm.code} onChange={e => setSlotForm({ ...slotForm, code: e.target.value })} /></label>
                <label>محل<input value={slotForm.locationName} onChange={e => setSlotForm({ ...slotForm, locationName: e.target.value })} placeholder="قفسه ۱ / یخچال لبنیات" /></label>
                <label>نوع<select value={slotForm.locationType} onChange={e => setSlotForm({ ...slotForm, locationType: e.target.value })}>
                  <option value="Shelf">قفسه</option><option value="Fridge">یخچال</option><option value="Stand">استند</option></select></label>
                <label>کالا<select value={slotForm.productId} onChange={e => setSlotForm({ ...slotForm, productId: e.target.value })}>
                  <option value="">انتخاب کنید</option>
                  {products.map(p => <option key={p.id} value={p.id}>{p.name}</option>)}
                </select></label>
                <label>ظرفیت<input type="number" value={slotForm.capacity} onChange={e => setSlotForm({ ...slotForm, capacity: e.target.value })} /></label>
                <label>آستانه کمبود<input type="number" value={slotForm.lowThreshold} onChange={e => setSlotForm({ ...slotForm, lowThreshold: e.target.value })} /></label>
                <button onClick={() => run(async () => {
                  await jsonOrThrow(await apiFetch('/api/v1/visual/slots', {
                    method: 'POST', headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ warehouseId: null, code: slotForm.code, locationName: slotForm.locationName, locationType: slotForm.locationType, productId: Number(slotForm.productId), capacity: Number(slotForm.capacity), lowThreshold: Number(slotForm.lowThreshold || 0), baselineMediaReference: slotForm.baselineMediaReference || null }),
                  }))
                  setNotice('قفسه تعریف شد.'); await loadVisual()
                })}>ذخیره قفسه</button>
              </div>
            </section>
          )}

          <section className="table-card">
            <div className="table-heading"><h2>جلسه‌های انبارگردانی و مغایرت</h2></div>
            {sessions.map(session => (
              <div key={session.id}>
                <h3>{session.number} — {session.status === 'Submitted' ? 'در انتظار تأیید' : session.status === 'Approved' ? 'تأییدشده' : 'ردشده'} — {money(session.varianceCount)} مغایرت</h3>
                <div className="table-wrap"><table>
                  <thead><tr><th>قفسه</th><th>کالا</th><th>مورد انتظار</th><th>مشاهده</th><th>مغایرت</th><th>وضعیت</th></tr></thead>
                  <tbody>
                    {session.lines.map((l, i) => (
                      <tr key={i}><td dir="ltr">{l.slotCode}</td><td>{l.productName}</td>
                        <td>{money(l.expectedQuantity)}</td><td>{money(l.observedQuantity)}</td>
                        <td>{money(l.variance)}</td>
                        <td>{l.status === 'Empty' ? 'خالی' : l.status === 'Shortage' ? 'کسری' : l.status === 'Surplus' ? 'اضافه' : 'درست'}</td></tr>
                    ))}
                  </tbody>
                </table></div>
                {session.status === 'Submitted' && hasPermission('visual.approve') && (
                  <div className="form-row">
                    <button onClick={() => run(async () => {
                      await jsonOrThrow(await apiFetch(`/api/v1/visual/sessions/${session.id}/approve`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ reason: null }) }))
                      setNotice('مغایرت برای پیگیری تأیید شد؛ موجودی انبار تغییر نکرد. اصلاح موجودی فقط با انبارگردانی دوره‌ای کل انبار انجام می‌شود.'); await loadVisual(); await loadPos()
                    })}>تأیید مغایرت برای پیگیری</button>
                    <button onClick={() => run(async () => {
                      await jsonOrThrow(await apiFetch(`/api/v1/visual/sessions/${session.id}/reject`, { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ reason: null }) }))
                      setNotice('جلسه رد شد؛ موجودی تغییر نکرد.'); await loadVisual()
                    })}>رد</button>
                  </div>
                )}
              </div>
            ))}
          </section>
        </>
      )}
    </section>
  )
}
