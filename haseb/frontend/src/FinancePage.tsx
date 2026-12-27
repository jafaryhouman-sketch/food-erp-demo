import { useEffect, useRef, useState } from 'react'
import { apiFetch, hasPermission } from './api'
import { formatJalali } from './jalali'

// خزانه‌داری و دفتر اسناد مالی (فاز A مالی؛ سند طراحی
// docs/design/finance-reports-fa.md). مانده‌ی هر حساب جمع ردیف‌های دفتر
// است و سرور آن را محاسبه می‌کند؛ شناسه‌های بانکی ماسک‌شده نشان داده
// می‌شوند و سند نهایی فقط با سند برگشتی اصلاح می‌شود.

export type TreasuryAccount = {
  id: number; branchId?: number; code: string; name: string; type: string; typeLabel: string
  bankName?: string | null
  accountNumberMasked?: string | null; ibanMasked?: string | null
  cardNumberMasked?: string | null
  isActive: boolean; isDefault: boolean; allowNegativeBalance: boolean
  notes?: string | null; balance: number; entryCount: number
  reconciled: boolean
}

type FinanceCategory = {
  id: number; kind: string; kindLabel: string; name: string
  isActive: boolean; isSystem: boolean
}

type FinancialEntry = {
  id: number; treasuryAccountId: number; treasuryAccountName?: string | null
  entryType: string; entryTypeLabel: string; sourceDocumentNumber: string
  financeCategoryName?: string | null; customerName?: string | null
  supplierName?: string | null; amount: number; balanceAfter: number
  entryDate: string; description?: string | null
}

type FinancialDocument = {
  id: number; documentNumber: string; type: string; typeLabel: string
  status: string; statusLabel: string; treasuryAccountId: number
  treasuryAccountName?: string | null
  counterTreasuryAccountName?: string | null
  financeCategoryName?: string | null; amount: number; documentDate: string
  reference?: string | null; notes?: string | null
  reversesDocumentNumber?: string | null; reversalReason?: string | null
  entries: FinancialEntry[]
}

const money = (value: number) =>
  new Intl.NumberFormat('fa-IR', { maximumFractionDigits: 2 }).format(value)

const newKey = (prefix: string) =>
  `${prefix}-${Date.now()}-${Math.random().toString(36).slice(2, 10)}`

async function readBody(response: Response) {
  return (await response.json().catch(() => null)) as
    // eslint-disable-next-line @typescript-eslint/no-explicit-any
    any
}

export async function loadTreasuryAccounts(): Promise<TreasuryAccount[]> {
  const response = await apiFetch('/api/v1/finance/accounts')
  const body = await readBody(response)
  if (!response.ok)
    throw new Error(body?.error || 'دریافت حساب‌های خزانه ناموفق بود.')
  return body.items as TreasuryAccount[]
}

const documentTypeLabels: Record<string, string> = {
  Opening: 'افتتاحیه', Expense: 'هزینه', Income: 'درآمد متفرقه',
  Transfer: 'انتقال بین حساب‌ها', Reversal: 'سند برگشتی',
}

export default function FinancePage() {
  const [accounts, setAccounts] = useState<TreasuryAccount[]>([])
  const [summary, setSummary] = useState(
    { totalBalance: 0, cashBalance: 0, bankBalance: 0 })
  const [categories, setCategories] = useState<FinanceCategory[]>([])
  const [documents, setDocuments] = useState<FinancialDocument[]>([])
  const [entries, setEntries] = useState<FinancialEntry[]>([])
  const [entryAccountId, setEntryAccountId] = useState('')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [loading, setLoading] = useState(false)
  const [saving, setSaving] = useState(false)

  // فرم سند مالی
  const [docType, setDocType] = useState('Expense')
  const [docAccountId, setDocAccountId] = useState('')
  const [docCounterId, setDocCounterId] = useState('')
  const [docCategoryId, setDocCategoryId] = useState('')
  const [docAmount, setDocAmount] = useState('')
  const [docDate, setDocDate] = useState(
    () => new Date().toISOString().slice(0, 10))
  const [docReference, setDocReference] = useState('')
  const [docNotes, setDocNotes] = useState('')
  const docKeyRef = useRef(newKey('finance-document'))
  const reverseKeysRef = useRef<Record<number, string>>({})

  // فرم حساب تازه
  const [accountFormOpen, setAccountFormOpen] = useState(false)
  const [accCode, setAccCode] = useState('')
  const [accName, setAccName] = useState('')
  const [accType, setAccType] = useState('Bank')
  const [accBranchId, setAccBranchId] = useState('')
  const [branches, setBranches] = useState<{ id: number; name: string }[]>([])
  const [accBankName, setAccBankName] = useState('')
  const [accAccountNumber, setAccAccountNumber] = useState('')
  const [accIban, setAccIban] = useState('')
  const [accCardNumber, setAccCardNumber] = useState('')
  const [accAllowNegative, setAccAllowNegative] = useState(false)
  const [accIsDefault, setAccIsDefault] = useState(false)
  const accountKeyRef = useRef(newKey('treasury-account'))

  // فرم دسته‌بندی تازه
  const [catKind, setCatKind] = useState('Expense')
  const [catName, setCatName] = useState('')

  const canManage = hasPermission('finance.accounts.manage')
  const canCreate = hasPermission('finance.documents.create')
  const canReverse = hasPermission('finance.documents.reverse')

  async function loadAll(accountFilter = entryAccountId) {
    const accountsResponse = await apiFetch(
      '/api/v1/finance/accounts?includeInactive=true')
    const accountsBody = await readBody(accountsResponse)
    if (!accountsResponse.ok)
      throw new Error(accountsBody?.error || 'دریافت حساب‌های خزانه ناموفق بود.')
    setAccounts(accountsBody.items as TreasuryAccount[])
    const branchesResponse = await apiFetch('/api/v1/branches')
    const branchesBody = await readBody(branchesResponse)
    if (branchesResponse.ok) setBranches(branchesBody.items)
    setSummary({
      totalBalance: accountsBody.totalBalance,
      cashBalance: accountsBody.cashBalance,
      bankBalance: accountsBody.bankBalance,
    })
    const [categoriesResponse, documentsResponse, entriesResponse] =
      await Promise.all([
        apiFetch('/api/v1/finance/categories?includeInactive=true'),
        apiFetch('/api/v1/finance/documents?pageSize=200'),
        apiFetch(`/api/v1/finance/entries?pageSize=200${
          accountFilter ? `&treasuryAccountId=${accountFilter}` : ''}`),
      ])
    const categoriesBody = await readBody(categoriesResponse)
    if (categoriesResponse.ok)
      setCategories(categoriesBody.items as FinanceCategory[])
    const documentsBody = await readBody(documentsResponse)
    if (documentsResponse.ok)
      setDocuments(documentsBody.items as FinancialDocument[])
    const entriesBody = await readBody(entriesResponse)
    if (entriesResponse.ok)
      setEntries(entriesBody.items as FinancialEntry[])
  }

  useEffect(() => {
    setLoading(true)
    loadAll().catch((err: Error) => setError(err.message))
      .finally(() => setLoading(false))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  const activeAccounts = accounts.filter(a => a.isActive)
  const docCategories = categories.filter(c => c.isActive
    && c.kind === (docType === 'Income' ? 'Income' : 'Expense'))

  async function submitDocument(event: React.FormEvent) {
    event.preventDefault()
    setSaving(true); setError(''); setNotice('')
    try {
      const amount = Number(docAmount)
      if (!docAccountId) throw new Error('حساب خزانه را انتخاب کنید.')
      if (docType === 'Opening' ? amount === 0 || Number.isNaN(amount)
          : !(amount > 0))
        throw new Error(docType === 'Opening'
          ? 'مبلغ افتتاحیه نمی‌تواند صفر باشد.'
          : 'مبلغ سند باید مثبت باشد.')
      if (docType === 'Transfer' && !docCounterId)
        throw new Error('حساب مقصد انتقال را انتخاب کنید.')
      if ((docType === 'Expense' || docType === 'Income') && !docCategoryId)
        throw new Error('دسته‌بندی سند را انتخاب کنید.')
      if (!window.confirm(
        `سند ${documentTypeLabels[docType]} به مبلغ ${money(amount)} تومان ثبت شود؟ سند نهایی حذف نمی‌شود و اصلاح آن با سند برگشتی است.`))
        return
      const response = await apiFetch('/api/v1/finance/documents', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          type: docType,
          treasuryAccountId: Number(docAccountId),
          counterTreasuryAccountId: docType === 'Transfer'
            ? Number(docCounterId) : null,
          financeCategoryId: docCategoryId ? Number(docCategoryId) : null,
          amount,
          documentDate: new Date(docDate).toISOString(),
          reference: docReference.trim() || null,
          notes: docNotes.trim() || null,
          idempotencyKey: docKeyRef.current,
        }),
      })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'ثبت سند مالی انجام نشد.')
      docKeyRef.current = newKey('finance-document')
      setDocAmount(''); setDocReference(''); setDocNotes('')
      setNotice(`سند ${body.documentNumber} (${body.typeLabel}) ثبت شد.`)
      await loadAll()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setSaving(false)
    }
  }

  async function reverseDocument(document: FinancialDocument) {
    const reason = window.prompt(
      `دلیل برگشت سند ${document.documentNumber} (${document.typeLabel}، ${money(document.amount)} تومان) را بنویسید؛ سند حذف نمی‌شود و سند برگشتی ساخته می‌شود:`)
    if (reason === null) return
    if (!reason.trim()) { setError('برگشت سند دلیل می‌خواهد.'); return }
    if (!reverseKeysRef.current[document.id])
      reverseKeysRef.current[document.id] = newKey('finance-reverse')
    setError(''); setNotice('')
    try {
      const response = await apiFetch(
        `/api/v1/finance/documents/${document.id}/reverse`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            reason: reason.trim(),
            idempotencyKey: reverseKeysRef.current[document.id],
          }),
        })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'برگشت سند انجام نشد.')
      setNotice(`سند برگشتی ${body.documentNumber} ثبت شد.`)
      await loadAll()
    } catch (err) {
      setError((err as Error).message)
    }
  }

  async function submitAccount(event: React.FormEvent) {
    event.preventDefault()
    setSaving(true); setError(''); setNotice('')
    try {
      if (!accCode.trim() || !accName.trim())
        throw new Error('کد و نام حساب الزامی است.')
      const response = await apiFetch('/api/v1/finance/accounts', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          code: accCode.trim(), name: accName.trim(), type: accType,
          bankName: accBankName.trim() || null,
          accountNumber: accAccountNumber.trim() || null,
          iban: accIban.trim() || null,
          cardNumber: accCardNumber.trim() || null,
          allowNegativeBalance: accAllowNegative,
          isDefault: accIsDefault,
          branchId: accBranchId ? Number(accBranchId) : null,
          idempotencyKey: accountKeyRef.current,
        }),
      })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'ساخت حساب خزانه انجام نشد.')
      accountKeyRef.current = newKey('treasury-account')
      setAccountFormOpen(false)
      setAccCode(''); setAccName(''); setAccBankName('')
      setAccAccountNumber(''); setAccIban(''); setAccCardNumber('')
      setNotice(`حساب «${body.name}» ساخته شد؛ برای مانده‌ی آغازین سند افتتاحیه ثبت کنید.`)
      await loadAll()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setSaving(false)
    }
  }

  async function accountAction(account: TreasuryAccount, action: string) {
    setError(''); setNotice('')
    try {
      const response = await apiFetch(
        `/api/v1/finance/accounts/${account.id}/${action}`,
        { method: 'POST' })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'عملیات حساب انجام نشد.')
      setNotice(action === 'set-default'
        ? `حساب «${body.name}» پیش‌فرض شد.`
        : `حساب «${body.name}» ${body.isActive ? 'فعال' : 'غیرفعال'} شد.`)
      await loadAll()
    } catch (err) {
      setError((err as Error).message)
    }
  }

  async function submitCategory(event: React.FormEvent) {
    event.preventDefault()
    setError(''); setNotice('')
    try {
      if (!catName.trim()) throw new Error('نام دسته‌بندی الزامی است.')
      const response = await apiFetch('/api/v1/finance/categories', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          kind: catKind, name: catName.trim(),
          idempotencyKey: newKey('finance-category'),
        }),
      })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'ساخت دسته‌بندی انجام نشد.')
      setCatName('')
      setNotice(`دسته‌بندی «${body.name}» ساخته شد.`)
      await loadAll()
    } catch (err) {
      setError((err as Error).message)
    }
  }

  async function toggleCategory(category: FinanceCategory) {
    setError(''); setNotice('')
    try {
      const response = await apiFetch(
        `/api/v1/finance/categories/${category.id}`, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ isActive: !category.isActive }),
        })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'تغییر دسته‌بندی انجام نشد.')
      await loadAll()
    } catch (err) {
      setError((err as Error).message)
    }
  }

  return (
    <section className="page-content">
      <div className="page-heading">
        <div>
          <div className="eyebrow">مدیریت مالی</div>
          <h1>خزانه‌داری، چک و اسناد مالی</h1>
          <p>مانده‌ی هر حساب جمع ردیف‌های دفتر مالی است؛ سند نهایی حذف نمی‌شود و اصلاح آن با سند برگشتی است. دریافت مشتری و پرداخت تأمین‌کننده هم روی همین دفتر می‌نشینند.</p>
        </div>
        {canManage && (
          <button className="primary-button"
            onClick={() => { setAccountFormOpen(!accountFormOpen); setError('') }}>
            <span>＋</span> حساب خزانه‌ی جدید
          </button>
        )}
      </div>

      {error && <div className="auth-error" role="alert">{error}</div>}
      {notice && <div className="admin-notice" role="status">{notice}</div>}

      <section className="stats-grid">
        <article className="stat-card">
          <div className="stat-icon violet">▦</div>
          <div><span>نقدینگی کل حساب‌های فعال</span><strong>{money(summary.totalBalance)} تومان</strong></div>
        </article>
        <article className="stat-card">
          <div className="stat-icon green">✓</div>
          <div><span>مانده‌ی صندوق‌ها</span><strong>{money(summary.cashBalance)} تومان</strong></div>
        </article>
        <article className="stat-card">
          <div className="stat-icon orange">▤</div>
          <div><span>مانده‌ی حساب‌های بانکی</span><strong>{money(summary.bankBalance)} تومان</strong></div>
        </article>
      </section>

      {accountFormOpen && canManage && (
        <section className="table-card">
          <div className="table-heading">
            <div>
              <h2>حساب خزانه‌ی جدید</h2>
              <span>شناسه‌های بانکی اختیاری‌اند و در همه‌ی نماها ماسک‌شده نشان داده می‌شوند.</span>
            </div>
          </div>
          <form onSubmit={submitAccount}>
            <div className="table-actions">
              <input aria-label="کد حساب" value={accCode}
                onChange={e => setAccCode(e.target.value)}
                placeholder="کد حساب (مثل BANK-MELLI)" />
              <input aria-label="نام حساب" value={accName}
                onChange={e => setAccName(e.target.value)}
                placeholder="نام حساب" />
              <select aria-label="شعبه حساب" value={accBranchId}
                onChange={e => setAccBranchId(e.target.value)}>
                <option value="">شعبه‌ی پیش‌فرض</option>
                {branches.map(b => (
                  <option key={b.id} value={b.id}>{b.name}</option>
                ))}
              </select>
              <select aria-label="نوع حساب" value={accType}
                onChange={e => setAccType(e.target.value)}>
                <option value="Cash">صندوق</option>
                <option value="Bank">بانک</option>
              </select>
              <input aria-label="نام بانک" value={accBankName}
                onChange={e => setAccBankName(e.target.value)}
                placeholder="نام بانک (اختیاری)" />
              <input aria-label="شماره حساب" value={accAccountNumber}
                onChange={e => setAccAccountNumber(e.target.value)}
                placeholder="شماره حساب (اختیاری)" />
              <input aria-label="شبا" value={accIban}
                onChange={e => setAccIban(e.target.value)}
                placeholder="شبا (اختیاری)" />
              <input aria-label="شماره کارت" value={accCardNumber}
                onChange={e => setAccCardNumber(e.target.value)}
                placeholder="شماره کارت (اختیاری)" />
              <label>
                <input type="checkbox" checked={accAllowNegative}
                  onChange={e => setAccAllowNegative(e.target.checked)} />
                اجازه‌ی مانده‌ی منفی
              </label>
              <label>
                <input type="checkbox" checked={accIsDefault}
                  onChange={e => setAccIsDefault(e.target.checked)} />
                حساب پیش‌فرض شود
              </label>
              <button className="primary-button" type="submit" disabled={saving}>
                ساخت حساب
              </button>
            </div>
          </form>
        </section>
      )}

      <section className="table-card">
        <div className="table-heading">
          <div>
            <h2>حساب‌های خزانه</h2>
            <span>{money(accounts.length)} حساب؛ دریافت و پرداخت بدون انتخاب حساب روی حساب پیش‌فرض می‌نشیند.</span>
          </div>
        </div>
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th>حساب</th><th>نوع</th><th>شناسه‌های بانکی</th>
                <th>مانده</th><th>وضعیت</th><th>عملیات</th>
              </tr>
            </thead>
            <tbody>
              {loading ? (
                <tr><td colSpan={6} className="empty-state">در حال دریافت اطلاعات...</td></tr>
              ) : accounts.map(account => (
                <tr key={account.id}>
                  <td>
                    <span className="product-code">{account.code}</span>{' '}
                    <span className="product-name">{account.name}</span>
                    {account.isDefault && <> <small>(پیش‌فرض)</small></>}
                    {account.allowNegativeBalance && <><br /><small>اجازه‌ی مانده‌ی منفی دارد</small></>}
                  </td>
                  <td>{account.typeLabel}{account.bankName ? ` — ${account.bankName}` : ''}</td>
                  <td>
                    {account.accountNumberMasked && <>حساب {account.accountNumberMasked}<br /></>}
                    {account.ibanMasked && <>شبا {account.ibanMasked}<br /></>}
                    {account.cardNumberMasked && <>کارت {account.cardNumberMasked}</>}
                    {!account.accountNumberMasked && !account.ibanMasked
                      && !account.cardNumberMasked && '—'}
                  </td>
                  <td className="price-cell">
                    {money(account.balance)} <small>تومان</small>
                    <br /><small>{money(account.entryCount)} ردیف دفتر{account.reconciled ? '' : ' — ناآشتی!'}</small>
                  </td>
                  <td>{account.isActive
                    ? <span className="status status-active"><i /> فعال</span>
                    : <span className="severity-badge severity-warning">غیرفعال</span>}</td>
                  <td>
                    {canManage && (
                      <div className="row-actions">
                        {account.isActive && !account.isDefault && (
                          <button title="پیش‌فرض شود"
                            onClick={() => accountAction(account, 'set-default')}>★</button>
                        )}
                        {account.isActive ? (
                          <button title="غیرفعال شود"
                            onClick={() => accountAction(account, 'deactivate')}>⏸</button>
                        ) : (
                          <button title="فعال شود"
                            onClick={() => accountAction(account, 'activate')}>▶</button>
                        )}
                      </div>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>

      {canCreate && (
        <section className="table-card">
          <div className="table-heading">
            <div>
              <h2>ثبت سند مالی</h2>
              <span>هزینه، درآمد متفرقه، انتقال بین حساب‌ها یا سند افتتاحیه؛ برای هر حساب فقط یک افتتاحیه‌ی نهایی مجاز است.</span>
            </div>
          </div>
          <form onSubmit={submitDocument}>
            <div className="table-actions">
              <select aria-label="نوع سند مالی" value={docType}
                onChange={e => { setDocType(e.target.value); setDocCategoryId('') }}>
                <option value="Expense">هزینه</option>
                <option value="Income">درآمد متفرقه</option>
                <option value="Transfer">انتقال بین حساب‌ها</option>
                <option value="Opening">افتتاحیه</option>
              </select>
              <select aria-label="حساب خزانه‌ی سند" value={docAccountId}
                onChange={e => setDocAccountId(e.target.value)}>
                <option value="">{docType === 'Transfer' ? 'حساب مبدأ' : 'حساب خزانه'}</option>
                {activeAccounts.map(a => (
                  <option key={a.id} value={a.id}>
                    {a.name} ({a.typeLabel}، مانده {money(a.balance)} تومان)
                  </option>
                ))}
              </select>
              {docType === 'Transfer' && (
                <select aria-label="حساب مقصد انتقال" value={docCounterId}
                  onChange={e => setDocCounterId(e.target.value)}>
                  <option value="">حساب مقصد</option>
                  {activeAccounts
                    .filter(a => String(a.id) !== docAccountId)
                    .map(a => (
                      <option key={a.id} value={a.id}>{a.name} ({a.typeLabel})</option>
                    ))}
                </select>
              )}
              {(docType === 'Expense' || docType === 'Income') && (
                <select aria-label="دسته‌بندی سند" value={docCategoryId}
                  onChange={e => setDocCategoryId(e.target.value)}>
                  <option value="">دسته‌بندی</option>
                  {docCategories.map(c => (
                    <option key={c.id} value={c.id}>{c.name}</option>
                  ))}
                </select>
              )}
              <input aria-label="مبلغ سند" type="number" step="any"
                value={docAmount} onChange={e => setDocAmount(e.target.value)}
                placeholder="مبلغ (تومان)" />
              <input aria-label="تاریخ سند" type="date" value={docDate}
                onChange={e => setDocDate(e.target.value)} />
              <input aria-label="مرجع سند" value={docReference}
                onChange={e => setDocReference(e.target.value)}
                placeholder="مرجع (اختیاری)" />
              <input aria-label="یادداشت سند" value={docNotes}
                onChange={e => setDocNotes(e.target.value)}
                placeholder="یادداشت (اختیاری)" />
              <button className="primary-button" type="submit" disabled={saving}>
                ثبت سند
              </button>
            </div>
          </form>
        </section>
      )}

      <section className="table-card">
        <div className="table-heading">
          <div>
            <h2>سندهای مالی</h2>
            <span>{money(documents.length)} سند؛ اصلاح سند اشتباه با سند برگشتی و دلیل است.</span>
          </div>
        </div>
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th>شماره سند</th><th>نوع / دسته</th><th>حساب</th>
                <th>تاریخ</th><th>مبلغ</th><th>وضعیت</th><th>عملیات</th>
              </tr>
            </thead>
            <tbody>
              {documents.length === 0 ? (
                <tr><td colSpan={7} className="empty-state">هنوز سند مالی ثبت نشده است.</td></tr>
              ) : documents.map(document => (
                <tr key={document.id}>
                  <td><span className="product-code">{document.documentNumber}</span>
                    {document.reversesDocumentNumber
                      && <><br /><small>برگشت {document.reversesDocumentNumber}</small></>}
                  </td>
                  <td>{document.typeLabel}
                    {document.financeCategoryName
                      && <><br /><small>{document.financeCategoryName}</small></>}
                  </td>
                  <td>{document.treasuryAccountName || '—'}
                    {document.counterTreasuryAccountName
                      && <> ← {document.counterTreasuryAccountName}</>}
                  </td>
                  <td>{new Date(document.documentDate).toLocaleDateString('fa-IR')}
                    {document.reference && <><br /><small>مرجع: {document.reference}</small></>}
                  </td>
                  <td className="price-cell">{money(document.amount)} <small>تومان</small></td>
                  <td>{document.status === 'Reversed'
                    ? <span className="severity-badge severity-warning">برگشت‌خورده</span>
                    : <span className="status status-active"><i /> {document.statusLabel}</span>}
                  </td>
                  <td>
                    {canReverse && document.status === 'Finalized'
                      && document.type !== 'Reversal' && (
                      <div className="row-actions">
                        <button title="برگشت سند" className="delete-action"
                          onClick={() => reverseDocument(document)}>⌫</button>
                      </div>
                    )}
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
            <h2>دفتر اسناد مالی</h2>
            <span>ردیف‌های فقط‌افزودنی دفتر؛ مانده‌ی پس از هر ردیف با جمع دفتر همان حساب آشتی می‌کند.</span>
          </div>
          <div className="table-actions">
            <select aria-label="پالایش دفتر بر اساس حساب" value={entryAccountId}
              onChange={e => {
                setEntryAccountId(e.target.value)
                loadAll(e.target.value)
                  .catch((err: Error) => setError(err.message))
              }}>
              <option value="">همه‌ی حساب‌ها</option>
              {accounts.map(a => (
                <option key={a.id} value={a.id}>{a.name}</option>
              ))}
            </select>
          </div>
        </div>
        <div className="table-wrap">
          <table>
            <thead>
              <tr>
                <th>سند</th><th>نوع ردیف</th><th>حساب</th><th>شرح</th>
                <th>تاریخ</th><th>مبلغ</th><th>مانده‌ی پس از ردیف</th>
              </tr>
            </thead>
            <tbody>
              {entries.length === 0 ? (
                <tr><td colSpan={7} className="empty-state">هنوز ردیف دفتری ثبت نشده است.</td></tr>
              ) : entries.map(entry => (
                <tr key={entry.id}>
                  <td><span className="product-code">{entry.sourceDocumentNumber}</span></td>
                  <td>{entry.entryTypeLabel}
                    {entry.financeCategoryName
                      && <><br /><small>{entry.financeCategoryName}</small></>}
                  </td>
                  <td>{entry.treasuryAccountName || '—'}</td>
                  <td>{entry.description || entry.customerName
                    || entry.supplierName || '—'}</td>
                  <td>{new Date(entry.entryDate).toLocaleDateString('fa-IR')}</td>
                  <td className="price-cell">{money(entry.amount)} <small>تومان</small></td>
                  <td className="price-cell">{money(entry.balanceAfter)} <small>تومان</small></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>

      <section className="table-card">
        <div className="table-heading">
          <div>
            <h2>دسته‌بندی هزینه و درآمد</h2>
            <span>دسته‌ی غیرفعال در سند تازه انتخاب نمی‌شود ولی روی اسناد قبلی می‌ماند.</span>
          </div>
        </div>
        {canManage && (
          <form onSubmit={submitCategory}>
            <div className="table-actions">
              <select aria-label="نوع دسته‌بندی" value={catKind}
                onChange={e => setCatKind(e.target.value)}>
                <option value="Expense">هزینه</option>
                <option value="Income">درآمد</option>
              </select>
              <input aria-label="نام دسته‌بندی" value={catName}
                onChange={e => setCatName(e.target.value)}
                placeholder="نام دسته‌بندی تازه" />
              <button className="primary-button" type="submit">
                ساخت دسته‌بندی
              </button>
            </div>
          </form>
        )}
        <div className="table-wrap">
          <table>
            <thead>
              <tr><th>دسته‌بندی</th><th>نوع</th><th>وضعیت</th><th>عملیات</th></tr>
            </thead>
            <tbody>
              {categories.map(category => (
                <tr key={category.id}>
                  <td className="product-name">{category.name}
                    {category.isSystem && <> <small>(پایه)</small></>}</td>
                  <td>{category.kindLabel}</td>
                  <td>{category.isActive
                    ? <span className="status status-active"><i /> فعال</span>
                    : <span className="severity-badge severity-warning">غیرفعال</span>}</td>
                  <td>
                    {canManage && (
                      <div className="row-actions">
                        <button title={category.isActive ? 'غیرفعال شود' : 'فعال شود'}
                          onClick={() => toggleCategory(category)}>
                          {category.isActive ? '⏸' : '▶'}
                        </button>
                      </div>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </section>

      {hasPermission('finance.cheques.view') && (
        <ChequesSection accounts={activeAccounts}
          onChanged={() => loadAll().catch(() => undefined)} />
      )}
    </section>
  )
}

// چک‌های دریافتی/پرداختی (فاز B مالی؛ سند طراحی بخش ۴): ردیف دفتر
// فقط هنگام وصول/پاس‌شدن ساخته می‌شود و برگشت چک طلب/بدهی طرف حساب
// را برمی‌گرداند.
type Cheque = {
  id: number; direction: string; directionLabel: string
  status: string; statusLabel: string; isOpen: boolean
  chequeNumber: string; bankName: string; dueDate: string
  amount: number; customerName?: string | null
  supplierName?: string | null
  customerPaymentNumber?: string | null
  supplierPaymentNumber?: string | null
  treasuryAccountName?: string | null; bounceReason?: string | null
}

function ChequesSection({ accounts, onChanged }: {
  accounts: TreasuryAccount[]
  onChanged: () => void
}) {
  const [cheques, setCheques] = useState<Cheque[]>([])
  const [totals, setTotals] = useState({ received: 0, issued: 0 })
  const [filter, setFilter] = useState('open')
  const [accountId, setAccountId] = useState('')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')
  const [busyId, setBusyId] = useState<number | null>(null)
  const actionKeysRef = useRef<Record<string, string>>({})
  const canManageCheques = hasPermission('finance.cheques.manage')

  async function loadCheques(nextFilter = filter) {
    const params = new URLSearchParams({ pageSize: '200' })
    if (nextFilter === 'open') params.set('openOnly', 'true')
    else if (nextFilter !== 'all') params.set('status', nextFilter)
    const response = await apiFetch(`/api/v1/finance/cheques?${params}`)
    const body = await readBody(response)
    if (!response.ok)
      throw new Error(body?.error || 'دریافت چک‌ها ناموفق بود.')
    setCheques(body.items as Cheque[])
    setTotals({
      received: body.openReceivedTotal, issued: body.openIssuedTotal,
    })
  }

  useEffect(() => {
    loadCheques('open').catch((err: Error) => setError(err.message))
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  async function chequeAction(cheque: Cheque,
    action: 'deposit' | 'clear' | 'bounce') {
    setError(''); setNotice('')
    let reason: string | null = null
    if (action === 'bounce') {
      reason = window.prompt(
        `دلیل برگشت چک ${cheque.chequeNumber} را بنویسید (طلب/بدهی طرف حساب برمی‌گردد):`)
      if (reason === null) return
      if (!reason.trim()) {
        setError('برگشت چک دلیل می‌خواهد.')
        return
      }
    } else if (!window.confirm(action === 'deposit'
      ? `چک ${cheque.chequeNumber} به مبلغ ${money(cheque.amount)} تومان به بانک واگذار شود؟`
      : `وصول/پاس‌شدن چک ${cheque.chequeNumber} به مبلغ ${money(cheque.amount)} تومان ثبت و ردیف دفتر ساخته شود؟`)) {
      return
    }
    const keyName = `${cheque.id}-${action}`
    actionKeysRef.current[keyName] ??= newKey(`cheque-${action}`)
    setBusyId(cheque.id)
    try {
      const response = await apiFetch(
        `/api/v1/finance/cheques/${cheque.id}/${action}`, {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({
            treasuryAccountId: accountId ? Number(accountId) : null,
            reason: reason?.trim() || null,
            idempotencyKey: actionKeysRef.current[keyName],
          }),
        })
      const body = await readBody(response)
      if (!response.ok)
        throw new Error(body?.error || 'عملیات چک انجام نشد.')
      delete actionKeysRef.current[keyName]
      setNotice(
        `چک ${body.chequeNumber} اکنون «${body.statusLabel}» است.`)
      await loadCheques()
      onChanged()
    } catch (err) {
      setError((err as Error).message)
    } finally {
      setBusyId(null)
    }
  }

  return (
    <section className="table-card">
      <div className="table-heading">
        <h2>چک‌های دریافتی و پرداختی</h2>
        <span>
          باز دریافتی: {money(totals.received)} تومان — باز پرداختی:
          {' '}{money(totals.issued)} تومان
        </span>
      </div>
      {error && <div className="auth-error" role="alert">{error}</div>}
      {notice && <div className="admin-notice" role="status">{notice}</div>}
      <div className="report-filters">
        <label>نمایش
          <select value={filter} onChange={e => {
            setFilter(e.target.value)
            loadCheques(e.target.value)
              .catch((err: Error) => setError(err.message))
          }}>
            <option value="open">چک‌های باز (سررسید نزدیک‌تر اول)</option>
            <option value="all">همه‌ی چک‌ها</option>
            <option value="Received">دریافت‌شده</option>
            <option value="Deposited">واگذار به بانک</option>
            <option value="Issued">صادرشده</option>
            <option value="Cleared">وصول/پاس‌شده</option>
            <option value="Bounced">برگشتی</option>
          </select>
        </label>
        {canManageCheques && (
          <label>حساب بانکی واگذاری/وصول
            <select value={accountId}
              onChange={e => setAccountId(e.target.value)}>
              <option value="">حساب پیش‌فرض / حساب واگذاری قبلی</option>
              {accounts.map(account => (
                <option key={account.id} value={account.id}>
                  {account.code} — {account.name}
                </option>
              ))}
            </select>
          </label>
        )}
      </div>
      <div className="table-wrap">
        <table>
          <thead>
            <tr>
              <th>جهت</th><th>شماره چک / بانک</th><th>طرف حساب</th>
              <th>سند پیوست</th><th>سررسید</th><th>مبلغ</th>
              <th>وضعیت</th><th>عملیات</th>
            </tr>
          </thead>
          <tbody>
            {cheques.length === 0
              ? <tr><td colSpan={8} className="empty-state">
                  چکی برای نمایش وجود ندارد. چک با ثبت دریافت/پرداخت با
                  روش «چک» ساخته می‌شود.
                </td></tr>
              : cheques.map(cheque => (
                <tr key={cheque.id}>
                  <td>{cheque.directionLabel}</td>
                  <td className="product-name">
                    {cheque.chequeNumber}
                    <br /><small>{cheque.bankName}</small>
                  </td>
                  <td>{cheque.customerName || cheque.supplierName || '—'}</td>
                  <td>{cheque.customerPaymentNumber
                    || cheque.supplierPaymentNumber || '—'}</td>
                  <td>{formatJalali(cheque.dueDate)}</td>
                  <td className="price-cell">{money(cheque.amount)} تومان</td>
                  <td>
                    <span className={`status ${cheque.isOpen
                      ? 'status-active' : 'status-inactive'}`}>
                      <i />{cheque.statusLabel}
                    </span>
                    {cheque.treasuryAccountName && (
                      <><br /><small>{cheque.treasuryAccountName}</small></>
                    )}
                    {cheque.bounceReason && (
                      <><br /><small>دلیل برگشت: {cheque.bounceReason}</small></>
                    )}
                  </td>
                  <td>
                    {canManageCheques && cheque.isOpen && (
                      <div className="row-actions">
                        {cheque.status === 'Received' && (
                          <button disabled={busyId === cheque.id}
                            onClick={() => chequeAction(cheque, 'deposit')}>
                            واگذار به بانک
                          </button>
                        )}
                        {(cheque.status === 'Deposited'
                          || cheque.status === 'Issued') && (
                          <button disabled={busyId === cheque.id}
                            onClick={() => chequeAction(cheque, 'clear')}>
                            {cheque.direction === 'Received'
                              ? 'وصول شد' : 'پاس شد'}
                          </button>
                        )}
                        <button disabled={busyId === cheque.id}
                          onClick={() => chequeAction(cheque, 'bounce')}>
                          برگشت چک
                        </button>
                      </div>
                    )}
                  </td>
                </tr>
              ))}
          </tbody>
        </table>
      </div>
    </section>
  )
}
