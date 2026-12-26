// تبدیل تاریخ جلالی و میلادی برای رابط کاربری (فاز B مالی).
// API همیشه میلادی (UTC) است؛ کاربر تاریخ را جلالی می‌بیند و وارد
// می‌کند و تبدیل همین‌جا انجام می‌شود. الگوریتم استاندارد تقویم
// جلالی (jalaali) بدون وابستگی خارجی.

const div = (a: number, b: number) => Math.trunc(a / b)
const mod = (a: number, b: number) => a - div(a, b) * b

const breaks = [
  -61, 9, 38, 199, 426, 686, 756, 818, 1111, 1181, 1210, 1635, 2060,
  2097, 2192, 2262, 2324, 2394, 2456, 3178,
]

function jalCal(jy: number) {
  const bl = breaks.length
  const gy = jy + 621
  let leapJ = -14
  let jp = breaks[0]
  if (jy < jp || jy >= breaks[bl - 1])
    throw new Error('سال جلالی خارج از بازه‌ی پشتیبانی است.')
  let jump = 0
  for (let i = 1; i < bl; i++) {
    const jm = breaks[i]
    jump = jm - jp
    if (jy < jm) break
    leapJ += div(jump, 33) * 8 + div(mod(jump, 33), 4)
    jp = jm
  }
  let n = jy - jp
  leapJ += div(n, 33) * 8 + div(mod(n, 33) + 3, 4)
  if (mod(jump, 33) === 4 && jump - n === 4) leapJ += 1
  const leapG = div(gy, 4) - div((div(gy, 100) + 1) * 3, 4) - 150
  const march = 20 + leapJ - leapG
  if (jump - n < 6) n = n - jump + div(jump + 4, 33) * 33
  let leap = mod(mod(n + 1, 33) - 1, 4)
  if (leap === -1) leap = 4
  return { leap, gy, march }
}

function g2d(gy: number, gm: number, gd: number) {
  let d = div((gy + div(gm - 8, 6) + 100100) * 1461, 4)
    + div(153 * mod(gm + 9, 12) + 2, 5) + gd - 34840408
  d = d - div(div(gy + 100100 + div(gm - 8, 6), 100) * 3, 4) + 752
  return d
}

function d2g(jdn: number) {
  let j = 4 * jdn + 139361631
  j += div(div(4 * jdn + 183187720, 146097) * 3, 4) * 4 - 3908
  const i = div(mod(j, 1461), 4) * 5 + 308
  const gd = div(mod(i, 153), 5) + 1
  const gm = mod(div(i, 153), 12) + 1
  const gy = div(j, 1461) - 100100 + div(8 - gm, 6)
  return { gy, gm, gd }
}

function j2d(jy: number, jm: number, jd: number) {
  const r = jalCal(jy)
  return g2d(r.gy, 3, r.march) + (jm - 1) * 31 - div(jm, 7) * (jm - 7)
    + jd - 1
}

function d2j(jdn: number) {
  const gy = d2g(jdn).gy
  let jy = gy - 621
  const r = jalCal(jy)
  const jdn1f = g2d(gy, 3, r.march)
  let jd: number
  let jm: number
  let k = jdn - jdn1f
  if (k >= 0) {
    if (k <= 185) {
      jm = 1 + div(k, 31)
      jd = mod(k, 31) + 1
      return { jy, jm, jd }
    }
    k -= 186
  } else {
    jy -= 1
    k += 179
    if (r.leap === 1) k += 1
  }
  jm = 7 + div(k, 30)
  jd = mod(k, 30) + 1
  return { jy, jm, jd }
}

export function toJalaali(date: Date) {
  return d2j(g2d(date.getFullYear(), date.getMonth() + 1, date.getDate()))
}

export function toGregorian(jy: number, jm: number, jd: number) {
  return d2g(j2d(jy, jm, jd))
}

const faDigits = '۰۱۲۳۴۵۶۷۸۹'
export const toFaDigits = (value: string | number) =>
  String(value).replace(/\d/g, d => faDigits[Number(d)])

const normalizeDigits = (value: string) =>
  value.replace(/[۰-۹]/g, d => String(faDigits.indexOf(d)))
    .replace(/[٠-٩]/g, d => String('٠١٢٣٤٥٦٧٨٩'.indexOf(d)))

// ورودی جلالی «۱۴۰۵/۰۱/۱۵» را به تاریخ میلادی ISO (yyyy-MM-dd)
// تبدیل می‌کند؛ ورودی نامعتبر null برمی‌گرداند.
export function parseJalaliInput(value: string): string | null {
  const match = normalizeDigits(value.trim())
    .match(/^(\d{4})[/-](\d{1,2})[/-](\d{1,2})$/)
  if (!match) return null
  const jy = Number(match[1])
  const jm = Number(match[2])
  const jd = Number(match[3])
  if (jm < 1 || jm > 12 || jd < 1 || jd > 31) return null
  try {
    const { gy, gm, gd } = toGregorian(jy, jm, jd)
    const back = toJalaali(new Date(gy, gm - 1, gd))
    if (back.jy !== jy || back.jm !== jm || back.jd !== jd) return null
    return `${gy}-${String(gm).padStart(2, '0')}-${String(gd).padStart(2, '0')}`
  } catch {
    return null
  }
}

export function jalaliInputOf(date: Date): string {
  const { jy, jm, jd } = toJalaali(date)
  return `${jy}/${String(jm).padStart(2, '0')}/${String(jd).padStart(2, '0')}`
}

export const todayJalaliInput = () => jalaliInputOf(new Date())

// نمایش جلالی تاریخ میلادی برگشتی از API.
export function formatJalali(value?: string | null): string {
  if (!value) return '—'
  const date = new Date(value)
  if (Number.isNaN(date.getTime())) return '—'
  return date.toLocaleDateString('fa-IR')
}
