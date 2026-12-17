// D-392: a size in bytes as the viewer's number format writes it, in the largest unit that keeps it at 1 or more:
// "512 B", "68 MB", "3.1 GB" (1 KB = 1,024 bytes, as SQL Server counts its pages). Up to one decimal place below 10,
// none above. Blank for null/undefined/'' so an unknown size stays blank rather than showing 0.
import { numberFormat } from './formatLocale'

const UNITS = ['B', 'KB', 'MB', 'GB', 'TB']

export function formatBytes(value) {
  if (value === null || value === undefined || value === '') return ''
  let number = Number(value)
  if (!Number.isFinite(number)) return String(value)
  let unit = 0
  while (Math.abs(number) >= 1024 && unit < UNITS.length - 1) {
    number /= 1024
    unit++
  }
  const digits = unit > 0 && Math.abs(number) < 10 ? 1 : 0
  return `${numberFormat({ maximumFractionDigits: digits, minimumFractionDigits: 0 }).format(number)} ${UNITS[unit]}`
}
