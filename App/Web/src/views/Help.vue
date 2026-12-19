<script setup>
// D-415: Help: the user documentation (User_Docs/), searchable. A search lists the sections that contain every word,
// best first, with the words marked; a document shows whole, with links between documents kept inside Help.
// Administration documents are listed for someone who may open Admin. ?q= keeps the search in the address, and a
// section's #id opens the document there.
import { ref, computed, watch, nextTick } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { useI18n } from 'vue-i18n'
import { useRightsStore } from '../stores/rights'
import { canOpenAdmin } from '../router/routePermissions'
import { DOCS, SECTIONS } from '../help/helpContent'
import { search, createRenderer } from '../help/helpDocs'

const props = defineProps({ doc: { type: String, default: '' } })
const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const rights = useRightsStore()

const DEFAULT_DOC = 'User_GettingStarted'

const docs = computed(() => DOCS.filter(d => d.audience === 'user' || canOpenAdmin(rights)))
const userDocs = computed(() => docs.value.filter(d => d.audience === 'user'))
const adminDocs = computed(() => docs.value.filter(d => d.audience === 'admin'))
const docIds = computed(() => new Set(docs.value.map(d => d.id)))
const titles = computed(() => new Map(docs.value.map(d => [d.id, d.title])))

const query = ref(typeof route.query.q === 'string' ? route.query.q : '')
const results = computed(() => search(SECTIONS.filter(s => docIds.value.has(s.docId)), query.value))
const searching = computed(() => query.value.trim().length > 0)

const currentId = computed(() => props.doc || DEFAULT_DOC)
const current = computed(() => docs.value.find(d => d.id === currentId.value) ?? null)
const render = computed(() => createRenderer(docIds.value, (id, hash) => router.resolve({ name: 'help', params: { doc: id }, hash }).href))
const html = computed(() => (current.value ? render.value(current.value.markdown) : ''))

let timer = null
let openingResult = false
watch(query, value => {
  clearTimeout(timer)
  // Opening a result clears the box; its own navigation already drops ?q=, so don't replace it (and lose its #section).
  if (openingResult) {
    openingResult = false
    return
  }
  timer = setTimeout(() => {
    const q = value.trim()
    router.replace({ query: q ? { q } : {}, hash: route.hash })
  }, 300)
})
watch(() => route.query.q, q => {
  const value = typeof q === 'string' ? q : ''
  if (value.trim() !== query.value.trim()) query.value = value
})

function sectionLink(section) {
  return { name: 'help', params: { doc: section.docId }, hash: section.slug ? `#${section.slug}` : '' }
}

function openResult() {
  clearTimeout(timer)
  openingResult = query.value !== ''
  query.value = ''
}

// A link to another help document stays inside the app; other links behave as links do.
function onContentClick(event) {
  const link = event.target.closest?.('a[data-help-doc]')
  if (!link || event.ctrlKey || event.metaKey || event.shiftKey || event.button !== 0) return
  event.preventDefault()
  const hashAt = link.getAttribute('href').indexOf('#')
  router.push({ name: 'help', params: { doc: link.dataset.helpDoc }, hash: hashAt >= 0 ? link.getAttribute('href').slice(hashAt) : '' })
}

const content = ref(null)
async function scrollToSection() {
  await nextTick()
  const id = decodeURIComponent(route.hash.replace(/^#/, ''))
  if (id) document.getElementById(id)?.scrollIntoView?.()
  else content.value?.scrollIntoView?.({ block: 'start' })
}
watch(() => [currentId.value, route.hash, searching.value], () => { if (!searching.value) scrollToSection() }, { immediate: true })
</script>

<template>
  <div class="help">
    <h1>{{ t('pages.help.title') }}</h1>
    <p>
      <label class="help-search">
        <span>{{ t('pages.help.searchLabel') }}</span>
        <input v-model="query" type="search" name="q" :placeholder="t('pages.help.searchPlaceholder')" autocomplete="off" />
      </label>
    </p>

    <section v-if="searching" class="help-results" :aria-label="t('pages.help.resultsLabel')">
      <p v-if="results.length === 0" role="status">{{ t('pages.help.noResults') }}</p>
      <template v-else>
        <p role="status">{{ t('pages.help.resultCount', { count: results.length }) }}</p>
        <ol>
          <li v-for="r in results" :key="`${r.docId}#${r.slug}`">
            <router-link :to="sectionLink(r)" @click="openResult">{{ titles.get(r.docId) }}<template v-if="r.slug"> › {{ r.heading }}</template></router-link>
            <p class="help-excerpt"><template v-for="(part, i) in r.excerpt" :key="i"><mark v-if="part.match">{{ part.text }}</mark><template v-else>{{ part.text }}</template></template></p>
          </li>
        </ol>
      </template>
    </section>

    <div v-else class="help-layout">
      <nav class="help-docs" :aria-label="t('pages.help.docsLabel')">
        <h2>{{ t('pages.help.userDocs') }}</h2>
        <ul>
          <li v-for="d in userDocs" :key="d.id">
            <router-link :to="{ name: 'help', params: { doc: d.id } }" :aria-current="d.id === currentId ? 'page' : undefined">{{ d.title }}</router-link>
          </li>
        </ul>
        <template v-if="adminDocs.length">
          <h2>{{ t('pages.help.adminDocs') }}</h2>
          <ul>
            <li v-for="d in adminDocs" :key="d.id">
              <router-link :to="{ name: 'help', params: { doc: d.id } }" :aria-current="d.id === currentId ? 'page' : undefined">{{ d.title }}</router-link>
            </li>
          </ul>
        </template>
      </nav>
      <p v-if="!current" role="alert">{{ t('pages.help.notFound') }}</p>
      <!-- The Markdown is BlueTrack's own documentation, rendered without raw HTML (markdown-it, html: false). -->
      <!-- eslint-disable-next-line vue/no-v-html -->
      <article v-else ref="content" class="help-content" @click="onContentClick" v-html="html" />
    </div>
  </div>
</template>

<style scoped>
.help-search {
  display: flex;
  gap: var(--space-2);
  align-items: center;
}
.help-search input {
  width: min(40rem, 100%);
}
.help-layout {
  display: grid;
  grid-template-columns: minmax(12rem, 16rem) 1fr;
  gap: var(--space-4);
  align-items: start;
}
.help-docs {
  position: sticky;
  top: var(--space-2);
}
.help-docs h2 {
  font-size: 1rem;
  margin: var(--space-2) 0 var(--space-1);
}
.help-docs ul {
  list-style: none;
  margin: 0;
  padding: 0;
}
.help-docs a[aria-current='page'] {
  font-weight: 700;
}
.help-content {
  min-width: 0;
  max-width: 60rem;
}
.help-content :deep(table) {
  display: block;
  overflow-x: auto;
}
.help-content :deep(pre) {
  overflow-x: auto;
}
.help-excerpt {
  margin: var(--space-1) 0 var(--space-3);
}
@media (max-width: 48rem) {
  .help-layout {
    grid-template-columns: 1fr;
  }
  .help-docs {
    position: static;
  }
}
</style>
