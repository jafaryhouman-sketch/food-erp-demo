import { useEffect, useMemo, useRef, useState } from 'react'
import './App.css'

type Product = {
  id: number
  code: string
  name: string
  category: string
  unit: string
  price: number
  isActive: boolean
}

type InventoryRow = { productId: number; code: string; name: string; category: string; unit: string; quantity: number; minimumQuantity: number; isLowStock: boolean }
type Movement = { id: number; productId: number; productName: string; productCode: string; type: string; quantity: number; balanceAfter: number; description?: string; createdAt: string; unit: string }

type ProductForm = {
  code: string
  name: string
  category: string
  unit: string
  price: number
  isActive: boolean
}

const emptyForm: ProductForm = {
  code: '',
  name: '',
  category: '',
  unit: 'عدد',
  price: 0,
  isActive: true,
}

const money = (value: number) =>
  new Intl.NumberFormat('fa-IR').format(value || 0)

export default function App() {
  const [products, setProducts] = useState<Product[]>([])
  const [activePage, setActivePage] = useState<'products' | 'inventory'>('products')
  const [inventory, setInventory] = useState<InventoryRow[]>([])
  const [movements, setMovements] = useState<Movement[]>([])
  const [movementProductId, setMovementProductId] = useState('')
  const [movementType, setMovementType] = useState<'in' | 'out'>('in')
  const [movementQuantity, setMovementQuantity] = useState('')
  const [movementDescription, setMovementDescription] = useState('')
  const [movementSaving, setMovementSaving] = useState(false)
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

  async function loadProducts() {
    try {
      const response = await fetch('/api/v1/products')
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
    const [stockResponse, movementResponse] = await Promise.all([
      fetch('/api/v1/inventory'), fetch('/api/v1/inventory/movements'),
    ])
    if (!stockResponse.ok || !movementResponse.ok) throw new Error('دریافت اطلاعات انبار ناموفق بود.')
    setInventory(await stockResponse.json())
    setMovements(await movementResponse.json())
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
      const response = await fetch(`/api/v1/inventory/${productId}/minimum`, {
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
  }, [movementProductId, movementType, movementQuantity, movementDescription])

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
      const response = await fetch('/api/v1/inventory/movements', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'Idempotency-Key': movementIdempotencyKey.current },
        body: JSON.stringify({ productId: Number(movementProductId), type: movementType, quantity, description: movementDescription, idempotencyKey: movementIdempotencyKey.current }),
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
    loadProducts()
      .catch((err: Error) => setError(err.message))
      .finally(() => setLoading(false))
  }, [])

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
    })
    setError('')
    setModalOpen(true)
  }

  async function saveProduct(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setSaving(true)
    setError('')

    try {
      const response = await fetch(
        editingId ? `/api/v1/products/${editingId}` : '/api/v1/products',
        {
          method: editingId ? 'PUT' : 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ ...form, price: Number(form.price) }),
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
      const response = await fetch(`/api/v1/products/${product.id}`, {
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

  return (
    <div className="app-shell" dir="rtl">
      <aside className="sidebar">
        <div className="brand">
          <div className="brand-mark">ح</div>
          <div>
            <strong>حاسب</strong>
            <span>مدیریت هوشمند پخش</span>
          </div>
        </div>

        <div className="nav-caption">مدیریت کسب‌وکار</div>
        <nav className="navigation">
          <div className="nav-item"><span>▦</span> نمای کلی</div>
          <div className="nav-item"><span>↗</span> فروش و سفارش‌ها</div>
          <button className={`nav-item ${activePage === 'products' ? 'selected' : ''}`} onClick={() => setActivePage('products')}><span>▤</span> کالاها و خدمات</button>
          <button className={`nav-item ${activePage === 'inventory' ? 'selected' : ''}`} onClick={() => { setActivePage('inventory'); setLoading(true); loadInventory().catch((err: Error) => setError(err.message)).finally(() => setLoading(false)) }}><span>▣</span> انبار و موجودی</button>
          <div className="nav-item"><span>♧</span> مشتریان</div>
          <div className="nav-item"><span>⇄</span> تأمین‌کنندگان</div>
          <div className="nav-item"><span>◫</span> گزارش‌ها</div>
        </nav>

        <div className="sidebar-bottom">
          <div className="user-avatar">م</div>
          <div className="user-info">
            <strong>مدیر سیستم</strong>
            <span>دسترسی کامل</span>
          </div>
          <span className="user-dots">•••</span>
        </div>
      </aside>

      <main className="main-content">
        <header className="topbar">
          <div className="breadcrumb">مدیریت کالاها <span>/</span> فهرست کالاها</div>
          <div className="topbar-left">
            <span className="today-label">سامانه پخش مواد غذایی</span>
            <div className="notification">♧</div>
          </div>
        </header>

        {activePage === 'products' ? <section className="page-content">
          <div className="page-heading">
            <div>
              <div className="eyebrow">مدیریت موجودیت‌ها</div>
              <h1>کالاها و محصولات</h1>
              <p>اطلاعات کالاها، قیمت‌ها و وضعیت فعال بودن محصولات را مدیریت کنید.</p>
            </div>
            <button className="primary-button" onClick={openCreate}>
              <span>＋</span> افزودن کالای جدید
            </button>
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
                        {!search && <button className="text-button" onClick={openCreate}>افزودن اولین کالا</button>}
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
                          <button title="ویرایش" onClick={() => openEdit(product)}>✎</button>
                          <button title="حذف" className="delete-action" onClick={() => deleteProduct(product)}>⌫</button>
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
        </section> : <section className="page-content">
        <div className="page-heading"><div><div className="eyebrow">مدیریت انبار</div><h1>انبار و موجودی</h1><p>موجودی لحظه‌ای، هشدار کمبود و ثبت ورود یا خروج کالا.</p></div></div>
        {error && <div className="alert">{error}</div>}
        <section className="stats-grid">
          <article className="stat-card"><div className="stat-icon violet">▣</div><div><span>اقلام انبار</span><strong>{money(inventory.length)}</strong></div></article>
          <article className="stat-card"><div className="stat-icon orange">!</div><div><span>کمبود موجودی</span><strong>{money(inventory.filter(x => x.isLowStock).length)}</strong></div></article>
          <article className="stat-card"><div className="stat-icon green">↻</div><div><span>گردش‌های اخیر</span><strong>{money(movements.length)}</strong></div></article>
        </section>
        <section className="table-card"><div className="table-heading"><div><h2>ثبت ورود / خروج</h2><span>ثبت گردش، موجودی را به‌روزرسانی می‌کند.</span></div></div>
          <form className="inventory-form" onSubmit={saveMovement}>{products.every(p=>!p.isActive) && <div className="alert">برای ثبت گردش، ابتدا یک کالای فعال ایجاد کنید.</div>}
            <label>کالا<select required value={movementProductId} onChange={e => setMovementProductId(e.target.value)}><option value="">انتخاب کالا</option>{products.filter(p=>p.isActive).map(p=><option key={p.id} value={p.id}>{p.code} — {p.name}</option>)}</select></label>
            <label>نوع گردش<select value={movementType} onChange={e=>setMovementType(e.target.value as 'in'|'out')}><option value="in">ورود به انبار</option><option value="out">خروج از انبار</option></select></label>
            <label>مقدار<input required type="number" min="0.001" step="0.001" value={movementQuantity} onChange={e=>setMovementQuantity(e.target.value)} /></label>
            <label>شرح<input maxLength={500} value={movementDescription} onChange={e=>setMovementDescription(e.target.value)} placeholder="اختیاری" /></label>
            <button className="secondary-button" type="button" onClick={()=>{setMovementProductId('');setMovementType('in');setMovementQuantity('');setMovementDescription('');setError('')}}>پاک‌کردن فرم</button><button className="primary-button" disabled={movementSaving || products.filter(p=>p.isActive).length===0}>{movementSaving ? 'در حال ثبت…' : 'ثبت گردش'}</button>
          </form>
        </section>
        <section className="table-card"><div className="table-heading"><div><h2>وضعیت موجودی</h2><span>{money(visibleInventory.length)} قلم نمایش داده می‌شود</span></div><div className="table-actions"><input aria-label="جست‌وجوی موجودی" placeholder="جست‌وجوی کد یا نام کالا" value={inventorySearch} onChange={e=>setInventorySearch(e.target.value)}/><label className="low-stock-filter"><input type="checkbox" checked={onlyLowStock} onChange={e=>setOnlyLowStock(e.target.checked)}/> فقط کمبودها</label><select aria-label="مرتب‌سازی موجودی" value={inventorySort} onChange={e=>setInventorySort(e.target.value as 'name'|'quantity')}><option value="name">مرتب‌سازی نام</option><option value="quantity">کمترین موجودی</option></select><button className="refresh-button" onClick={()=>{setLoading(true);loadInventory().catch((err:Error)=>setError(err.message)).finally(()=>setLoading(false))}}>↻</button></div></div>
          <div className="table-wrap"><table><thead><tr><th>کد</th><th>کالا</th><th>گروه</th><th>موجودی</th><th>حداقل</th><th>واحد</th><th>وضعیت</th><th>تنظیم حداقل</th></tr></thead><tbody>{loading ? <tr><td colSpan={8} className="empty-state">در حال دریافت…</td></tr> : visibleInventory.length === 0 ? <tr><td colSpan={8} className="empty-state">موردی با این فیلتر پیدا نشد.</td></tr> : visibleInventory.map(row=><tr key={row.productId}><td>{row.code}</td><td className="product-name">{row.name}</td><td>{row.category||'—'}</td><td>{money(row.quantity)}</td><td>{money(row.minimumQuantity)}</td><td>{row.unit}</td><td><span className={`status ${row.isLowStock?'status-inactive':'status-active'}`}><i/>{row.isLowStock?'کمبود':'مناسب'}</span></td><td><div className="minimum-editor"><input aria-label={`حداقل موجودی ${row.name}`} type="number" min="0" step="0.001" value={minimumDrafts[row.productId] ?? String(row.minimumQuantity)} onChange={e=>setMinimumDrafts(previous=>({...previous,[row.productId]:e.target.value}))}/><button className="text-button" onClick={()=>saveMinimum(row.productId,row.minimumQuantity)}>ذخیره</button></div></td></tr>)}</tbody></table></div>
        </section>
        <section className="table-card"><div className="table-heading"><div><h2>آخرین گردش‌های انبار</h2><span>{money(visibleMovements.length)} رویداد</span></div><select aria-label="فیلتر نوع گردش" value={movementFilter} onChange={e=>setMovementFilter(e.target.value as 'all'|'in'|'out')}><option value="all">همه گردش‌ها</option><option value="in">ورودها</option><option value="out">خروج‌ها</option></select></div><div className="table-wrap"><table><thead><tr><th>زمان</th><th>کد کالا</th><th>کالا</th><th>نوع</th><th>مقدار</th><th>مانده</th><th>شرح</th></tr></thead><tbody>{visibleMovements.length === 0 ? <tr><td colSpan={7} className="empty-state">گردشی برای نمایش وجود ندارد.</td></tr> : visibleMovements.map(m=><tr key={m.id}><td>{new Date(m.createdAt).toLocaleString('fa-IR')}</td><td>{m.productCode}</td><td>{m.productName}</td><td>{m.type==='in'?'ورود':'خروج'}</td><td>{money(m.quantity)} {m.unit}</td><td>{money(m.balanceAfter)} {m.unit}</td><td>{m.description||'—'}</td></tr>)}</tbody></table></div></section>
      </section>}
      </main>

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
