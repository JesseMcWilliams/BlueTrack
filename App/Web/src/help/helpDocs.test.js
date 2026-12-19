import { describe, it, expect } from 'vitest'
import { buildDocs, slugify, plainText, splitSections, searchWords, search, excerpt, createRenderer } from './helpDocs'
import { DOCS, SECTIONS } from './helpContent'

// D-415: the help library: which documents, their sections, the search and the renderer.
const files = {
  '../../../../User_Docs/User_Guide.md': '# User Guide\n\nIntro text.\n\n## Risk Exceptions\n\nAn **exception** needs approval.\n\n```\n## not a heading\n```\n\n## Risk Exceptions\n\nSecond one, see [Settings](Admin_Configuration.md#global) and [CyberArk](https://docs.cyberark.com/x).\n',
  '../../../../User_Docs/Admin_Configuration.md': '# Configuration\n\n## Global\n\nThe approval settings.\n',
  '../../../../User_Docs/README.md': '# Docs\n',
  '../../../../User_Docs/Developer_HostSetup.md': '# Dev\n',
  '../../../../User_Docs/Release_Notes.md': '# Release Notes\n\n## 1.0\n\nFirst.\n',
  '../../../../User_Docs/Zeta_New.md': '# Zeta\n'
}

describe('helpDocs', () => {
  it('lists the help documents in order, with their audience, leaving README and developer setup out', () => {
    const docs = buildDocs(files)
    expect(docs.map(d => [d.id, d.title, d.audience])).toEqual([
      ['User_Guide', 'User Guide', 'user'],
      ['Release_Notes', 'Release Notes', 'user'],
      ['Admin_Configuration', 'Configuration', 'admin'],
      ['Zeta_New', 'Zeta', 'admin']
    ])
  })

  it('makes slugs and plain text from Markdown', () => {
    expect(slugify('Risk **Exceptions** & `Approvals`')).toBe('risk-exceptions-approvals')
    expect(slugify('Café — notes')).toBe('cafe-notes')
    expect(plainText('See [the guide](x.md), **bold** and `code` | a | b |')).toBe('See the guide, bold and code a b')
  })

  it('splits a document at its headings, skipping code blocks, with unique slugs', () => {
    const [guide] = buildDocs(files)
    const sections = splitSections(guide)
    expect(sections.map(s => [s.heading, s.slug, s.level])).toEqual([
      ['User Guide', 'user-guide', 1], ['Risk Exceptions', 'risk-exceptions', 2], ['Risk Exceptions', 'risk-exceptions-2', 2]
    ])
    expect(sections[1].text).toMatch(/^An exception needs approval\./)
    expect(sections[1].text).toContain('## not a heading')
    expect(sections[2].text).toMatch(/^Second one/)
  })

  it('searches for every word, heading matches first, and marks the words in the excerpt', () => {
    const sections = buildDocs(files).flatMap(splitSections)
    expect(searchWords('  Approval a  approval ')).toEqual(['approval'])
    expect(search(sections, 'approval').map(r => r.slug)).toEqual(['risk-exceptions', 'global'])
    expect(search(sections, 'risk second').map(r => r.slug)).toEqual(['risk-exceptions-2'])
    expect(search(sections, 'nothing-like-this')).toEqual([])
    expect(search(sections, 'x')).toEqual([])
    expect(excerpt('An exception needs approval.', ['approval'])).toEqual([{ text: 'An exception needs ', match: false }, { text: 'approval', match: true }, { text: '.', match: false }])
  })

  it('renders without raw HTML, with heading ids, help links inside Help and web links in a new tab', () => {
    const docs = buildDocs(files)
    const render = createRenderer(new Set(docs.map(d => d.id)), (id, hash) => `/help/${id}${hash}`)
    const html = render(docs[0].markdown + '\n<script>alert(1)</script>\n')
    expect(html).toContain('<h2 id="risk-exceptions">')
    expect(html).toContain('<h2 id="risk-exceptions-2">')
    expect(html).toContain('<a href="/help/Admin_Configuration#global" data-help-doc="Admin_Configuration">Settings</a>')
    expect(html).toContain('<a href="https://docs.cyberark.com/x" target="_blank" rel="noopener noreferrer">CyberArk</a>')
    expect(html).not.toContain('<script>')
  })

  it('bundles the real guides, and each renders with its section ids', () => {
    expect(DOCS.map(d => d.id)).toContain('User_Guide')
    expect(DOCS.map(d => d.id)).not.toContain('README')
    const render = createRenderer(new Set(DOCS.map(d => d.id)), (id, hash) => `/help/${id}${hash}`)
    for (const doc of DOCS) {
      const html = render(doc.markdown)
      for (const section of SECTIONS.filter(s => s.docId === doc.id && s.slug)) {
        expect(html, `${doc.id}#${section.slug}`).toContain(`id="${section.slug}"`)
      }
    }
  })
})
