import { useEffect, useMemo, useState } from 'react'
import { apiFetch } from './api'

// ابزارهای آماده‌سازی و بازبینی: ورود گروهی کالا/مشتری از اکسل و CSV،
// انبارگردانی دوره‌ای با شمارش و مغایرت، و چاپ برچسب بارکد کالا.
// قرارداد بک‌اند:
//   POST /api/v1/import/{products|customers}/preview|commit
//     { csvText } | { fileName, contentBase64 }
//     -> { rows, valid, errors: [{ row, message }], created, skipped }
//   GET/POST /api/v1/stocktakes, GET /api/v1/stocktakes/{id}
//   PUT /api/v1/stocktakes/{id}/counts { lines: [{ lineId, countedQuantity }] }
//   POST /api/v1/stocktakes/{id}/approve | /cancel
// پاسخ‌ها دفاعی خوانده می‌شوند (آرایه یا {items}، عدد یا آرایه) تا
// تفاوت جزئی قرارداد صفحه را نشکند؛ سرور مرجع نهایی دسترسی و صحت است.

type ImportKind = 'products' | 'customers'
type ImportError = { row: number | string; message: string }
type ImportResult = {
  rows?: number | Record<string, unknown>[]
  valid?: number | boolean | unknown[]
  errors?: ImportError[]
  created?: number
  skipped?: number
}
type Warehouse = { id: number; code?: string; name: string; type?: string; isActive?: boolean }
type Product = {
  id: number; code: string; name: string; unit?: string; price?: number
  barcode?: string | null; isActive?: boolean
}
type StocktakeLine = {
  id?: number; lineId?: number
  productId?: number; productCode?: string; productName?: string; unit?: string
  batchCode?: string | null
  systemQty?: number; expectedQty?: number; expectedQuantity?: number; bookQty?: number; quantity?: number
  countedQty?: number | null; countedQuantity?: number | null; variance?: number | null
}
type Stocktake = {
  id: number; number?: string; warehouseId?: number; warehouseName?: string
  status?: string; statusLabel?: string; createdAt?: string
  lines?: StocktakeLine[]
}

const fa = (n: number) => new Intl.NumberFormat('fa-IR').format(n || 0)
const faSigned = (n: number) => (n > 0 ? `+${fa(n)}` : fa(n))

async function jsonOrThrow(res: Response) {
  const body = await res.json().catch(() => ({}))
  if (!res.ok) throw new Error(body.error || body.message || 'درخواست انجام نشد.')
  return body
}
const asArray = <T,>(body: unknown): T[] =>
  Array.isArray(body) ? body as T[]
    : Array.isArray((body as { items?: unknown })?.items)
      ? (body as { items: T[] }).items : []

const stocktakeStatusLabels: Record<string, string> = {
  Draft: 'پیش‌نویس', Open: 'باز', Counting: 'در حال شمارش',
  Counted: 'شمارش‌شده', Approved: 'تأییدشده', Cancelled: 'لغوشده',
}
const isClosed = (s?: string) => s === 'Approved' || s === 'Cancelled'
const systemQtyOf = (l: StocktakeLine) =>
  l.systemQty ?? l.expectedQuantity ?? l.expectedQty ?? l.bookQty ?? l.quantity ?? 0
const lineIdOf = (l: StocktakeLine) => l.lineId ?? l.id ?? 0

// تبدیل فایل اکسل به base64 بدون سرریز پشته برای فایل‌های بزرگ.
async function fileToBase64(file: File): Promise<string> {
  const bytes = new Uint8Array(await file.arrayBuffer())
  let binary = ''
  const chunk = 0x8000
  for (let i = 0; i < bytes.length; i += chunk)
    binary += String.fromCharCode(...bytes.subarray(i, i + chunk))
  return btoa(binary)
}

// میله‌های بارکد نمایشی از روی رقم‌های کد کالا (CSS خالص).
// هر رقم الگوی ثابت پهنا دارد تا برچسب یک کالا همیشه یک شکل بماند.
const digitBars: Record<string, number[]> = {
  '0': [2, 1, 1, 2], '1': [1, 2, 1, 1], '2': [1, 1, 2, 1], '3': [2, 2, 1, 1],
  '4': [1, 1, 1, 2], '5': [2, 1, 2, 1], '6': [1, 2, 2, 1], '7': [2, 1, 1, 1],
  '8': [1, 1, 2, 2], '9': [2, 2, 2, 1],
}
function BarcodeBars({ code }: { code: string }) {
  const bars: { w: number; dark: boolean }[] = [{ w: 2, dark: true }, { w: 1, dark: false }]
  for (const ch of code.replace(/\D/g, '') || '0')
    digitBars[ch].forEach((w, i) => bars.push({ w, dark: i % 2 === 0 }))
  bars.push({ w: 1, dark: false }, { w: 2, dark: true })
  return (
    <div className="barcode-bars" dir="ltr" aria-hidden="true">
      {bars.map((b, i) => (
        <span key={i} style={{ width: b.w * 2, background: b.dark ? '#111' : 'transparent' }} />
      ))}
    </div>
  )
}

const templates: Record<ImportKind, { file: string; csv: string; hint: string }> = {
  products: {
    file: 'haseb-products-template.csv',
    csv: 'code,name,category,unit,price\nP-1001,روغن سرخ‌کردنی ۱.۵ لیتری,روغن,عدد,185000\n',
    hint: 'ستون‌ها: code (کد)، name (نام)، category (گروه)، unit (واحد)، price (قیمت تومان)',
  },
  customers: {
    file: 'haseb-customers-template.csv',
    csv: 'code,name,phone,city,creditLimit\nC-1001,فروشگاه نمونه,09120000000,تهران,50000000\n',
    hint: 'ستون‌ها: code (کد)، name (نام)، phone (تلفن)، city (شهر)، creditLimit (سقف اعتبار تومان)',
  },
}

export default function ReviewToolsPage() {
  const [tab, setTab] = useState<'import' | 'stocktake' | 'labels'>('import')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [busy, setBusy] = useState(false)

  // --- ورود گروهی ---
  const [importKind, setImportKind] = useState<ImportKind>('products')
  const [fileName, setFileName] = useState('')
  const [payload, setPayload] = useState<Record<string,string> | null>(null)
  const [pastedCsv, setPastedCsv] = useState('')
  const [preview, setPreview] = useState<ImportResult | null>(null)
  const [commitResult, setCommitResult] = useState<ImportResult | null>(null)

  // --- انبارگردانی ---
  const [warehouses, setWarehouses] = useState<Warehouse[]>([])
  const [stocktakes, setStocktakes] = useState<Stocktake[]>([])
  const [newWarehouseId, setNewWarehouseId] = useState('')
  const [selected, setSelected] = useState<Stocktake | null>(null)
  const [counts, setCounts] = useState<Record<number, string>>({})

  // --- برچسب بارکد ---
  const [products, setProducts] = useState<Product[]>([])
  const [productQuery, setProductQuery] = useState('')
  const [labelIds, setLabelIds] = useState<Set<number>>(new Set())
  const [copies, setCopies] = useState('1')

  const run = async (fn: () => Promise<void>) => {
    setError(''); setNotice(''); setBusy(true)
    try { await fn() } catch (e) {
      setError(e instanceof Error ? e.message : 'خطایی رخ داد.')
    } finally { setBusy(false) }
  }

  const loadStocktakes = async () => {
    const body = await jsonOrThrow(await apiFetch('/api/v1/stocktakes'))
    setStocktakes(asArray<Stocktake>(body))
  }
  useEffect(() => {
    apiFetch('/api/v1/warehouses').then(async r => {
      if (r.ok) setWarehouses(asArray<Warehouse>(await r.json()))
    }).catch(() => {})
    apiFetch('/api/v1/products').then(async r => {
      if (r.ok) setProducts(asArray<Product>(await r.json()))
    }).catch(() => {})
    loadStocktakes().catch(() => {})
  }, [])

  const pickFile = (file: File | undefined) => {
    if (!file) return
    void run(async () => {
      setPreview(null); setCommitResult(null); setFileName(file.name)
      if (/\.xlsx$/i.test(file.name))
        setPayload({ fileName: file.name, contentBase64: await fileToBase64(file) })
      else if (/\.(csv|txt)$/i.test(file.name))
        setPayload({ csvText: await file.text() })
      else throw new Error('فقط فایل CSV یا XLSX پذیرفته می‌شود.')
      setNotice(`فایل «${file.name}» خوانده شد؛ حالا پیش‌نمایش بگیرید.`)
    })
  }

  const effectivePayload = payload
    ?? (pastedCsv.trim() ? { csvText: pastedCsv } : null)

  const doImport = (action: 'preview' | 'commit') => run(async () => {
    if (!effectivePayload) throw new Error('اول یک فایل CSV/XLSX انتخاب کنید یا متن CSV را بچسبانید.')
    if (action === 'commit' && !window.confirm(
      `ثبت نهایی ${importKind === 'products' ? 'کالاها' : 'مشتریان'} انجام شود؟ ردیف‌های خطادار رد می‌شوند.`)) return
    const body = await jsonOrThrow(await apiFetch(
      `/api/v1/import/${importKind}/${action}`,
      { method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(effectivePayload) },
    )) as ImportResult & { summary?: {total?:number;valid?:number;errors?:number;existing?:number}; skippedExisting?: number; errorRows?: {rowNumber:number;errors:string[]}[] }
    if (body.summary) { body.valid = body.summary.valid; body.errors = (Array.isArray(body.rows)?body.rows:[]).flatMap((r:any)=>(r.errors??[]).map((m:string)=>({row:r.rowNumber,message:m}))) }
    if (body.skippedExisting !== undefined) body.skipped = body.skippedExisting
    if (body.errorRows) body.errors = body.errorRows.flatMap(r=>r.errors.map(m=>({row:r.rowNumber,message:m})))
    if (action === 'preview') { setPreview(body); setCommitResult(null) }
    else {
      setCommitResult(body)
      setNotice(`ثبت نهایی انجام شد: ${fa(body.created ?? 0)} ردیف ساخته و ${fa(body.skipped ?? 0)} ردیف رد شد.`)
    }
  })

  const downloadTemplate = () => {
    const t = templates[importKind]
    const url = URL.createObjectURL(new Blob(['\ufeff' + t.csv], { type: 'text/csv;charset=utf-8' }))
    const a = document.createElement('a')
    a.href = url; a.download = t.file; a.click()
    URL.revokeObjectURL(url)
  }

  const openStocktake = (id: number) => run(async () => {
    const body = await jsonOrThrow(await apiFetch(`/api/v1/stocktakes/${id}`)) as Stocktake
    setSelected(body)
    const initial: Record<number, string> = {}
    for (const l of body.lines ?? []) {
      const cq = l.countedQuantity ?? l.countedQty
      if (cq !== null && cq !== undefined) initial[lineIdOf(l)] = String(cq)
    }
    setCounts(initial)
  })

  const createStocktake = () => run(async () => {
    if (!newWarehouseId) throw new Error('انبار انبارگردانی را انتخاب کنید.')
    const body = await jsonOrThrow(await apiFetch('/api/v1/stocktakes', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ warehouseId: Number(newWarehouseId) }),
    })) as Stocktake
    setNotice('انبارگردانی تازه ساخته شد؛ شمارش هر ردیف را وارد کنید.')
    await loadStocktakes()
    if (body.id) await openStocktake(body.id)
  })

  const saveCounts = () => run(async () => {
    if (!selected) return
    const lines = (selected.lines ?? [])
      .filter(l => (counts[lineIdOf(l)] ?? '').trim() !== '')
      .map(l => ({ lineId: lineIdOf(l), countedQuantity: Number(counts[lineIdOf(l)]) }))
    if (!lines.length) throw new Error('هیچ شمارشی وارد نشده است.')
    if (lines.some(l => Number.isNaN(l.countedQuantity) || l.countedQuantity < 0))
      throw new Error('شمارش نمی‌تواند منفی یا نامعتبر باشد.')
    await jsonOrThrow(await apiFetch(`/api/v1/stocktakes/${selected.id}/counts`, {
      method: 'PUT', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ lines }),
    }))
    setNotice(`شمارش ${fa(lines.length)} ردیف ثبت شد.`)
    await loadStocktakes(); await openStocktake(selected.id)
  })

  const stocktakeAction = (action: 'approve' | 'cancel') => run(async () => {
    if (!selected) return
    const msg = action === 'approve'
      ? 'تأیید انبارگردانی، مغایرت‌ها را به‌صورت سند اصلاح موجودی ثبت می‌کند. ادامه می‌دهید؟'
      : 'این انبارگردانی لغو شود؟ موجودی تغییر نمی‌کند.'
    if (!window.confirm(msg)) return
    await jsonOrThrow(await apiFetch(`/api/v1/stocktakes/${selected.id}/${action}`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({}),
    }))
    setNotice(action === 'approve' ? 'انبارگردانی تأیید و مغایرت‌ها ثبت شد.' : 'انبارگردانی لغو شد.')
    await loadStocktakes(); await openStocktake(selected.id)
  })

  const visibleProducts = useMemo(() => {
    const q = productQuery.trim()
    return products.filter(p => !q || p.name.includes(q) || p.code.includes(q)
      || (p.barcode ?? '').includes(q)).slice(0, 200)
  }, [products, productQuery])
  const labelProducts = products.filter(p => labelIds.has(p.id))
  const copiesCount = Math.min(100, Math.max(1, Number(copies) || 1))

  const importSummary = (r: ImportResult, title: string) => {
    const rowCount = typeof r.rows === 'number' ? r.rows
      : Array.isArray(r.rows) ? r.rows.length : undefined
    const validCount = typeof r.valid === 'number' ? r.valid
      : Array.isArray(r.valid) ? r.valid.length : undefined
    const previewRows = Array.isArray(r.rows) ? r.rows.slice(0, 50) : []
    const columns = [...new Set(previewRows.flatMap(row => Object.keys(row)))].slice(0, 8)
    return (
      <div className="review-result">
        <h3>{title}</h3>
        <div className="report-summary">
          {rowCount !== undefined && <span>کل ردیف‌ها: <strong>{fa(rowCount)}</strong></span>}
          {validCount !== undefined && <span>ردیف سالم: <strong>{fa(validCount)}</strong></span>}
          {r.created !== undefined && <span>ساخته‌شده: <strong>{fa(r.created)}</strong></span>}
          {r.skipped !== undefined && <span>ردشده: <strong>{fa(r.skipped)}</strong></span>}
          <span>خطا: <strong>{fa(r.errors?.length ?? 0)}</strong></span>
        </div>
        {!!r.errors?.length && (
          <div className="table-wrap"><table>
            <thead><tr><th>ردیف</th><th>خطا</th></tr></thead>
            <tbody>{r.errors.map((e, i) => (
              <tr key={i}><td>{fa(Number(e.row) || 0) || e.row}</td>
                <td className="variance-negative">{e.message}</td></tr>
            ))}</tbody>
          </table></div>
        )}
        {!!previewRows.length && !!columns.length && (
          <div className="table-wrap"><table>
            <thead><tr>{columns.map(c => <th key={c} dir="ltr">{c}</th>)}</tr></thead>
            <tbody>{previewRows.map((row, i) => (
              <tr key={i}>{columns.map(c => (
                <td key={c}>{row[c] === null || row[c] === undefined ? '—' : String(row[c])}</td>
              ))}</tr>
            ))}</tbody>
          </table></div>
        )}
      </div>
    )
  }

  return (
    <section className="page-content review-page">
      <div className="page-heading">
        <div>
          <div className="eyebrow">ابزارهای آماده‌سازی</div>
          <h1>ورود اطلاعات، انبارگردانی و چاپ برچسب</h1>
          <p>کالا و مشتری را از اکسل وارد کنید، موجودی انبار را دوره‌ای بشمارید و برچسب بارکد چاپ کنید.</p>
        </div>
      </div>
      {error && <div className="auth-error" role="alert">{error}</div>}
      {notice && <div className="auth-success" role="status">{notice}</div>}
      <div className="tabs no-print">
        <button className={tab === 'import' ? 'selected' : ''} onClick={() => setTab('import')}>ورود از اکسل / CSV</button>
        <button className={tab === 'stocktake' ? 'selected' : ''} onClick={() => setTab('stocktake')}>انبارگردانی دوره‌ای</button>
        <button className={tab === 'labels' ? 'selected' : ''} onClick={() => setTab('labels')}>چاپ برچسب بارکد</button>
      </div>

      {tab === 'import' && (
        <section className="table-card">
          <div className="table-heading"><div>
            <h2>ورود گروهی {importKind === 'products' ? 'کالاها' : 'مشتریان'}</h2>
            <span>{templates[importKind].hint}. اول پیش‌نمایش بگیرید، خطاها را ببینید، بعد ثبت نهایی کنید.</span>
          </div></div>
          <div className="form-row">
            <label>نوع اطلاعات
              <select value={importKind} onChange={e => {
                setImportKind(e.target.value as ImportKind)
                setPreview(null); setCommitResult(null)
              }}>
                <option value="products">کالاها</option>
                <option value="customers">مشتریان</option>
              </select>
            </label>
            <label>فایل CSV یا XLSX
              <input type="file" accept=".csv,.txt,.xlsx"
                onChange={e => pickFile(e.target.files?.[0])} />
            </label>
            <button type="button" className="secondary-button" onClick={downloadTemplate}>
              دانلود فایل نمونه
            </button>
          </div>
          <div className="form-row">
            <label>یا متن CSV را اینجا بچسبانید
              <textarea dir="ltr" rows={4} value={pastedCsv}
                placeholder={'code,name,...'}
                onChange={e => { setPastedCsv(e.target.value); setPayload(null); setFileName('') }} />
            </label>
          </div>
          <div className="form-row">
            <span className="review-file-name">{fileName ? `فایل انتخاب‌شده: ${fileName}` : 'فایلی انتخاب نشده است.'}</span>
            <button type="button" disabled={busy || !effectivePayload}
              onClick={() => doImport('preview')}>پیش‌نمایش و بررسی خطا</button>
            <button type="button" disabled={busy || !effectivePayload || !preview}
              onClick={() => doImport('commit')}>ثبت نهایی</button>
          </div>
          {preview && importSummary(preview, 'نتیجه‌ی پیش‌نمایش')}
          {commitResult && importSummary(commitResult, 'نتیجه‌ی ثبت نهایی')}
        </section>
      )}

      {tab === 'stocktake' && (
        <>
          <section className="table-card">
            <div className="table-heading"><div>
              <h2>انبارگردانی‌های دوره‌ای</h2>
              <span>با ساخت انبارگردانی، موجودی سیستمی هر کالا ثابت می‌شود؛ شمارش واقعی را وارد و مغایرت را تأیید کنید.</span>
            </div>
              <button className="refresh-button no-print" title="به‌روزرسانی"
                onClick={() => run(loadStocktakes)}>↻</button>
            </div>
            <div className="form-row no-print">
              <label>انبار
                <select value={newWarehouseId} onChange={e => setNewWarehouseId(e.target.value)}>
                  <option value="">انتخاب انبار</option>
                  {warehouses.filter(w => w.isActive !== false && w.type !== 'Transit')
                    .map(w => <option key={w.id} value={w.id}>{w.name}</option>)}
                </select>
              </label>
              <button type="button" disabled={busy} onClick={createStocktake}>ساخت انبارگردانی تازه</button>
            </div>
            <div className="table-wrap"><table>
              <thead><tr><th>شماره</th><th>انبار</th><th>تاریخ</th><th>وضعیت</th><th>عملیات</th></tr></thead>
              <tbody>
                {stocktakes.map(s => (
                  <tr key={s.id} className={selected?.id === s.id ? 'row-highlight' : ''}>
                    <td>{s.number || fa(s.id)}</td>
                    <td>{s.warehouseName || '—'}</td>
                    <td>{s.createdAt ? new Date(s.createdAt).toLocaleDateString('fa-IR') : '—'}</td>
                    <td><span className={`status ${s.status === 'Approved' ? 'status-active' : s.status === 'Cancelled' ? 'status-inactive' : ''}`}>
                      {s.statusLabel || stocktakeStatusLabels[s.status ?? ''] || s.status || '—'}</span></td>
                    <td><button type="button" onClick={() => openStocktake(s.id)}>مشاهده و شمارش</button></td>
                  </tr>
                ))}
                {!stocktakes.length && <tr><td colSpan={5}>هنوز انبارگردانی‌ای ساخته نشده است.</td></tr>}
              </tbody>
            </table></div>
          </section>

          {selected && (
            <section className="table-card">
              <div className="table-heading"><div>
                <h2>شمارش {selected.number || fa(selected.id)} — {selected.warehouseName || ''}</h2>
                <span>وضعیت: {selected.statusLabel || stocktakeStatusLabels[selected.status ?? ''] || selected.status}
                  {isClosed(selected.status) ? ' (بسته شده؛ شمارش قابل تغییر نیست)' : ' — مقدار شمرده‌شده هر ردیف را وارد کنید.'}</span>
              </div></div>
              <div className="table-wrap"><table>
                <thead><tr>
                  <th>کد</th><th>کالا</th><th>موجودی سیستمی</th>
                  <th>شمارش واقعی</th><th>مغایرت</th>
                </tr></thead>
                <tbody>
                  {(selected.lines ?? []).map(l => {
                    const id = lineIdOf(l)
                    const raw = counts[id] ?? ''
                    const counted = raw.trim() === '' ? null : Number(raw)
                    const variance = counted === null || Number.isNaN(counted)
                      ? (l.variance ?? null) : counted - systemQtyOf(l)
                    return (
                      <tr key={id}>
                        <td><span className="product-code">{l.productCode || '—'}</span></td>
                        <td className="product-name">{l.productName || '—'}
                          {l.batchCode ? <><br /><small>بچ {l.batchCode}</small></> : null}</td>
                        <td>{fa(systemQtyOf(l))} {l.unit || ''}</td>
                        <td><input type="number" min="0" step="any" inputMode="decimal"
                          aria-label={`شمارش ${l.productName || ''}`}
                          disabled={isClosed(selected.status)} value={raw}
                          onChange={e => setCounts(prev => ({ ...prev, [id]: e.target.value }))} /></td>
                        <td className={variance === null ? '' : variance > 0
                          ? 'variance-positive' : variance < 0 ? 'variance-negative' : 'variance-zero'}>
                          {variance === null ? '—' : `${faSigned(variance)} ${l.unit || ''}`}
                        </td>
                      </tr>
                    )
                  })}
                  {!(selected.lines ?? []).length &&
                    <tr><td colSpan={5}>این انبارگردانی ردیفی ندارد.</td></tr>}
                </tbody>
              </table></div>
              {!isClosed(selected.status) && (
                <div className="form-row no-print">
                  <button type="button" disabled={busy} onClick={saveCounts}>ثبت شمارش‌ها</button>
                  <button type="button" className="secondary-button" disabled={busy}
                    onClick={() => stocktakeAction('approve')}>تأیید و ثبت مغایرت</button>
                  <button type="button" className="secondary-button" disabled={busy}
                    onClick={() => stocktakeAction('cancel')}>لغو انبارگردانی</button>
                </div>
              )}
            </section>
          )}
        </>
      )}

      {tab === 'labels' && (
        <>
          <section className="table-card no-print">
            <div className="table-heading"><div>
              <h2>انتخاب کالا برای برچسب</h2>
              <span>کالاها را علامت بزنید، تعداد برچسب هر کالا را تعیین و چاپ کنید.</span>
            </div></div>
            <div className="form-row">
              <label>جست‌وجو (نام، کد یا بارکد)
                <input value={productQuery} onChange={e => setProductQuery(e.target.value)}
                  placeholder="مثلاً روغن یا P-1001" />
              </label>
              <label>تعداد برچسب از هر کالا
                <input type="number" min="1" max="100" value={copies}
                  onChange={e => setCopies(e.target.value)} />
              </label>
              <button type="button" disabled={!labelProducts.length}
                onClick={() => window.print()}>چاپ برچسب‌ها ({fa(labelProducts.length * copiesCount)})</button>
            </div>
            <div className="table-wrap"><table>
              <thead><tr><th>انتخاب</th><th>کد</th><th>کالا</th><th>قیمت</th></tr></thead>
              <tbody>
                {visibleProducts.map(p => (
                  <tr key={p.id}>
                    <td><input type="checkbox" aria-label={`انتخاب ${p.name}`}
                      checked={labelIds.has(p.id)}
                      onChange={e => setLabelIds(prev => {
                        const next = new Set(prev)
                        if (e.target.checked) next.add(p.id); else next.delete(p.id)
                        return next
                      })} /></td>
                    <td><span className="product-code">{p.barcode || p.code}</span></td>
                    <td className="product-name">{p.name}</td>
                    <td>{p.price !== undefined ? `${fa(p.price)} تومان` : '—'}</td>
                  </tr>
                ))}
                {!visibleProducts.length &&
                  <tr><td colSpan={4}>کالایی پیدا نشد.</td></tr>}
              </tbody>
            </table></div>
          </section>

          {!!labelProducts.length && (
            <section className="labels-sheet print-area" aria-label="برچسب‌های آماده چاپ">
              {labelProducts.flatMap(p => Array.from({ length: copiesCount }, (_, i) => (
                <div className="barcode-label" key={`${p.id}-${i}`}>
                  <strong>{p.name}</strong>
                  <BarcodeBars code={p.barcode || p.code} />
                  <span dir="ltr">{p.barcode || p.code}</span>
                  {p.price !== undefined && <small>{fa(p.price)} تومان{p.unit ? ` / ${p.unit}` : ''}</small>}
                </div>
              )))}
            </section>
          )}
        </>
      )}
    </section>
  )
}
