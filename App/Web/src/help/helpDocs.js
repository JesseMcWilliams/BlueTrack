// D-415: in-app help. The Markdown in User_Docs/ is bundled at build time (helpContent.js) and searched here, in the
// browser: each document is split into sections at its headings, and a search lists the sections that contain every
// word, best first. The same slugs name the sections in the search results and the headings' ids on the page.
import MarkdownIt from 'markdown-it'

// Who sees each document: "user" documents everyone signed in, "admin" ones whoever may open Admin. Listed in the
// order the Help page shows them. README and the developer host setup aren't help.
const ORDER = [
  ['User_GettingStarted', 'user'], ['User_Guide', 'user'], ['User_Viewer', 'user'], ['User_Analyst', 'user'],
  ['User_Approver', 'user'], ['User_Auditor', 'user'], ['Release_Notes', 'user'],
  ['Admin_Configuration', 'admin'], ['Admin_SettingsReference', 'admin'], ['Admin_SettingsReference_Data', 'admin'],
  ['Admin_SettingsReference_Notifications', 'admin'], ['Admin_DataManagement', 'admin'], ['Admin_OperationsGuide', 'admin'],
  ['Admin_ApiAccess', 'admin'], ['Admin_UpgradeGuide', 'admin'], ['Admin_Installation', 'admin'], ['Admin_DeploymentRunbook', 'admin']
]
const EXCLUDED = new Set(['README', 'Developer_HostSetup'])

/** The documents from { 'path/Name.md': markdown }: { id, title, audience, markdown }, in the Help page's order. */
export function buildDocs(files) {
  const byId = new Map()
  for (const [path, markdown] of Object.entries(files)) {
    const id = path.replace(/^.*[\\/]/, '').replace(/\.md$/i, '')
    if (EXCLUDED.has(id)) continue
    const title = /^#\s+(.+?)\s*#*\s*$/m.exec(markdown)?.[1] ?? id.replace(/_/g, ' ')
    byId.set(id, { id, title: plainText(title), markdown, audience: id.startsWith('User_') || id === 'Release_Notes' ? 'user' : 'admin' })
  }
  const listed = ORDER.filter(([id]) => byId.has(id)).map(([id, audience]) => ({ ...byId.get(id), audience }))
  const rest = [...byId.values()].filter(d => !ORDER.some(([id]) => id === d.id)).sort((a, b) => a.id.localeCompare(b.id))
  return [...listed, ...rest]
}

/** A heading's slug: lower case, letters and digits, words joined by "-". */
export function slugify(text) {
  return plainText(text).toLowerCase().normalize('NFKD').replace(/[̀-ͯ]/g, '')
    .replace(/[^\p{L}\p{N}\s-]/gu, '').trim().replace(/[\s-]+/g, '-') || 'section'
}

function uniqueSlug(text, used) {
  const base = slugify(text)
  const count = used.get(base) ?? 0
  used.set(base, count + 1)
  return count === 0 ? base : `${base}-${count + 1}`
}

/** Markdown inline syntax removed: links keep their text, emphasis and code marks go, table pipes become spaces. */
export function plainText(markdown) {
  return markdown
    .replace(/!\[([^\]]*)\]\([^)]*\)/g, '$1')
    .replace(/\[([^\]]*)\]\([^)]*\)/g, '$1')
    .replace(/`+/g, '')
    .replace(/(\*\*|__|\*|~~)/g, '')
    .replace(/^\s*\|?[-:\s|]+\|[-:\s|]*$/gm, ' ')
    .replace(/\|/g, ' ')
    .replace(/^\s*>\s?/gm, '')
    .replace(/[ \t]+/g, ' ')
    .trim()
}

/**
 * A document's sections, one per ATX heading (code blocks skipped), with the text up to the next heading. Text
 * before the first heading belongs to a section named after the document. Slugs are unique within the document, in
 * the order the renderer meets the headings.
 */
export function splitSections(doc) {
  const sections = []
  const used = new Map()
  let current = { docId: doc.id, heading: doc.title, slug: '', level: 0, lines: [] }
  let fence = null
  for (const line of doc.markdown.split(/\r?\n/)) {
    const fenceMatch = /^\s*(```|~~~)/.exec(line)
    if (fenceMatch) {
      fence = fence === null ? fenceMatch[1] : (fence === fenceMatch[1] ? null : fence)
      current.lines.push(line)
      continue
    }
    const heading = fence === null ? /^(#{1,6})\s+(.+?)\s*#*\s*$/.exec(line) : null
    if (heading) {
      sections.push(current)
      current = { docId: doc.id, heading: plainText(heading[2]), slug: uniqueSlug(heading[2], used), level: heading[1].length, lines: [] }
    } else {
      current.lines.push(line)
    }
  }
  sections.push(current)
  return sections
    .map(s => ({ docId: s.docId, heading: s.heading, slug: s.slug, level: s.level, text: plainText(s.lines.join('\n')) }))
    .filter(s => s.slug !== '' || s.text !== '')
}

/** The words of a search: lower case, at least two characters each. */
export function searchWords(query) {
  return [...new Set((query ?? '').toLowerCase().split(/\s+/).map(w => w.trim()).filter(w => w.length >= 2))]
}

function countOf(haystack, word) {
  let count = 0
  for (let at = haystack.indexOf(word); at !== -1 && count < 10; at = haystack.indexOf(word, at + word.length)) count++
  return count
}

/**
 * The sections that contain every word (in the heading or the text), best first: a word in the heading counts 20, each
 * time it appears in the text 1 (up to 10 a word); ties keep the documents' order. At most `max`.
 */
export function search(sections, query, max = 30) {
  const words = searchWords(query)
  if (words.length === 0) return []
  const results = []
  sections.forEach((section, index) => {
    const heading = section.heading.toLowerCase()
    const text = section.text.toLowerCase()
    let score = 0
    for (const word of words) {
      const inHeading = heading.includes(word)
      const inText = countOf(text, word)
      if (!inHeading && inText === 0) return
      score += (inHeading ? 20 : 0) + inText
    }
    results.push({ section, score, index })
  })
  return results
    .sort((a, b) => b.score - a.score || a.index - b.index)
    .slice(0, max)
    .map(r => ({ ...r.section, excerpt: excerpt(r.section.text, words) }))
}

/** About 200 characters of the text around the first word found, split into { text, match } parts to show. */
export function excerpt(text, words, before = 70, after = 130) {
  const lower = text.toLowerCase()
  const first = words.map(w => lower.indexOf(w)).filter(i => i >= 0).sort((a, b) => a - b)[0] ?? 0
  const start = Math.max(0, first - before)
  const end = Math.min(text.length, first + after)
  const piece = (start > 0 ? '…' : '') + text.slice(start, end) + (end < text.length ? '…' : '')
  const pattern = new RegExp(`(${words.map(w => w.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')).join('|')})`, 'gi')
  return piece.split(pattern).filter(p => p !== '').map(p => ({ text: p, match: words.includes(p.toLowerCase()) }))
}

/**
 * A renderer for the help pages: no raw HTML from the Markdown, headings carry the same ids as the sections, a link to
 * another help document (Name.md or Name.md#part) goes to that document's page (`linkTo(id, hash)` gives the href) and
 * is marked data-help-doc, and a web link opens in a new tab.
 */
export function createRenderer(docIds, linkTo) {
  const md = new MarkdownIt({ html: false, linkify: false, typographer: false })
  md.core.ruler.push('help_heading_ids', state => {
    const used = new Map()
    state.tokens.forEach((token, i) => {
      if (token.type === 'heading_open') token.attrSet('id', uniqueSlug(state.tokens[i + 1].content, used))
    })
  })
  const defaultLinkOpen = md.renderer.rules.link_open ?? ((tokens, idx, options, env, self) => self.renderToken(tokens, idx, options))
  md.renderer.rules.link_open = (tokens, idx, options, env, self) => {
    const token = tokens[idx]
    const href = token.attrGet('href') ?? ''
    const doc = /^(?:\.\/)?(?:User_Docs\/)?([A-Za-z0-9_]+)\.md(#.*)?$/.exec(href)
    if (doc && docIds.has(doc[1])) {
      token.attrSet('href', linkTo(doc[1], doc[2] ?? ''))
      token.attrSet('data-help-doc', doc[1])
    } else if (/^https?:\/\//i.test(href)) {
      token.attrSet('target', '_blank')
      token.attrSet('rel', 'noopener noreferrer')
    }
    return defaultLinkOpen(tokens, idx, options, env, self)
  }
  return markdown => md.render(markdown)
}
