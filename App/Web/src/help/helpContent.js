// D-415: the help documents, bundled from User_Docs/ when the web app is built (the installer builds it from the
// repository, so they are there). Imported only by the Help page, so they load when it first opens.
import { buildDocs, splitSections } from './helpDocs'

const files = import.meta.glob('../../../../User_Docs/*.md', { query: '?raw', import: 'default', eager: true })

export const DOCS = buildDocs(files)
export const SECTIONS = DOCS.flatMap(splitSections)
