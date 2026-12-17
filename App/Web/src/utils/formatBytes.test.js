import { describe, it, expect, afterEach } from 'vitest'
import { formatBytes } from './formatBytes'
import { setFormatLocale } from './formatLocale'

describe('formatBytes', () => {
  afterEach(() => setFormatLocale(null))

  it('uses the largest unit that keeps the size at 1 or more, with a decimal below 10', () => {
    setFormatLocale('en-US')
    expect(formatBytes(512)).toBe('512 B')
    expect(formatBytes(68 * 1024 * 1024)).toBe('68 MB')
    expect(formatBytes(3.1 * 1024 ** 3)).toBe('3.1 GB')
    expect(formatBytes(17 * 1024 ** 3)).toBe('17 GB')
    expect(formatBytes(1536)).toBe('1.5 KB')
    expect(formatBytes(0)).toBe('0 B')
  })

  it('writes the number as the viewer’s locale does', () => {
    setFormatLocale('de-DE')
    expect(formatBytes(3.1 * 1024 ** 3)).toBe('3,1 GB')
  })

  it('leaves an unknown size blank', () => {
    expect(formatBytes(null)).toBe('')
    expect(formatBytes(undefined)).toBe('')
  })
})
