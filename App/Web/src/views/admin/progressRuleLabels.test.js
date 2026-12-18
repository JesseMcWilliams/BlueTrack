import { describe, it, expect } from 'vitest'
import { valueFitsOperator } from './progressRuleLabels'

// D-410: whether a condition's value is kept when only its operator changes.
describe('valueFitsOperator', () => {
  it.each([
    ['success', 'Equals', 'NotEquals', true],
    ['svc_', 'StartsWith', 'Contains', true],
    ['PRIVCLOUD', 'Equals', 'In', true],          // one value is a list of one
    ['a, b', 'In', 'NotIn', true],
    ['a, b', 'In', 'Equals', false],              // a list doesn't fit a single value
    ['a, b', 'Equals', 'In', false],              // nor is text with a comma taken as a list
    ['30', 'WithinDays', 'OlderThanDays', true],
    ['30', 'WithinDays', 'IsEmpty', false],
    ['', 'IsEmpty', 'Equals', false],
    ['', 'IsEmpty', 'IsNotEmpty', true]
  ])('%s: %s to %s keeps it: %s', (value, from, to, kept) => {
    expect(valueFitsOperator(value, from, to)).toBe(kept)
  })
})
