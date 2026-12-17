import { describe, it, expect, vi, afterEach } from 'vitest'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createMemoryHistory } from 'vue-router'
import AdDiscoverySection from './AdDiscoverySection.vue'

// D-317: AD Account Discovery on Data Sources: the domains it reads, its run time, Run now and recent runs.
function jsonResponse(body, ok = true, status = 200) {
  return { ok, status, json: () => Promise.resolve(body) }
}

function makeRouter() {
  return createRouter({
    history: createMemoryHistory(),
    routes: [{ path: '/', component: { template: '<div />' } }, { path: '/admin/credentials', name: 'admin-credentials', component: { template: '<div />' } }]
  })
}

const STATUS = {
  runTime: '04:30', isRunning: false,
  domains: [{ ldapConfigKey: 1, domainName: 'corp.example', isEnabled: true, useAsDataSource: true }, { ldapConfigKey: 2, domainName: 'lab.example', isEnabled: true, useAsDataSource: true }, { ldapConfigKey: 3, domainName: 'old.example', isEnabled: false, useAsDataSource: false }],
  recentRuns: [{ adDiscoveryRunKey: 1, triggeredBy: 'Schedule', startedAt: '2026-11-04T04:30:00', finishedAt: '2026-11-04T04:31:00', status: 'Partial', domainCount: 2, domainsRead: 1, accountsFound: 40, message: 'corp.example: couldn\'t connect.' }]
}

function routeFetch(handlers) {
  globalThis.fetch = vi.fn((url, options) => {
    const handler = handlers[`${options?.method ?? 'GET'} ${url}`]
    if (!handler) throw new Error(`Unexpected fetch: ${options?.method ?? 'GET'} ${url}`)
    return Promise.resolve(typeof handler === 'function' ? handler(options) : handler)
  })
}

async function mountSection() {
  const wrapper = mount(AdDiscoverySection, { global: { plugins: [makeRouter()] } })
  await flushPromises()
  return wrapper
}

describe('AdDiscoverySection.vue', () => {
  afterEach(() => {
    vi.restoreAllMocks()
  })

  it('shows the domains, the run time and the recent runs', async () => {
    routeFetch({ 'GET /api/admin/ad-discovery': jsonResponse(STATUS) })
    const wrapper = await mountSection()

    expect(wrapper.text()).toContain('Reads 2 LDAP domains')
    expect(wrapper.text()).toContain('(disabled on Credentials & LDAP, so not read)')
    expect(wrapper.find('input[type="time"]').element.value).toBe('04:30')
    expect(wrapper.find('tbody').text()).toContain('Partial')
    expect(wrapper.find('tbody').text()).toContain('40 accounts from 1 of 2 domains')
    expect(wrapper.find('tbody').text()).toContain('couldn\'t connect')
  })

  // D-324: each domain's use as a data source is set here; the domain itself on Credentials & LDAP.
  it('turns a domain\'s use as a data source off, and links to adding a domain', async () => {
    routeFetch({
      'GET /api/admin/ad-discovery': jsonResponse(STATUS),
      'PUT /api/admin/ad-discovery/domains/2': jsonResponse(null, true, 204)
    })
    const wrapper = await mountSection()

    await wrapper.findAll('.ad-domains input')[1].setValue(false)
    await flushPromises()

    const put = globalThis.fetch.mock.calls.find(([, o]) => o?.method === 'PUT')
    expect(JSON.parse(put[1].body)).toEqual({ useAsDataSource: false })
    expect(wrapper.findAll('a').map(a => a.attributes('href'))).toContain('/admin/credentials?newDomain=discovery')
  })

  it('saves the run time', async () => {
    routeFetch({
      'GET /api/admin/ad-discovery': jsonResponse(STATUS),
      'PUT /api/admin/ad-discovery/settings': jsonResponse(null, true, 204)
    })
    const wrapper = await mountSection()

    await wrapper.find('input[type="time"]').setValue('05:15')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    const put = globalThis.fetch.mock.calls.find(([, o]) => o?.method === 'PUT')
    expect(JSON.parse(put[1].body)).toEqual({ runTime: '05:15' })
    expect(wrapper.text()).toContain('Saved.')
  })

  it('runs now, and says why when it is already running', async () => {
    routeFetch({
      'GET /api/admin/ad-discovery': jsonResponse(STATUS),
      'POST /api/admin/ad-discovery/run': jsonResponse({ detail: 'AD Account Discovery is already running.' }, false, 409)
    })
    const wrapper = await mountSection()

    await wrapper.findAll('button').find(b => b.text() === 'Run now').trigger('click')
    await flushPromises()

    expect(wrapper.find('[role="alert"]').text()).toBe('AD Account Discovery is already running.')
  })

  // D-385: the OUs discovery searches, with their base risk score and class.
  const choose = (form, name, text) => form.findAll(`select[name="${name}"] option`).find(o => o.text() === text).setSelected()
  const SCOPE = { adDiscoveryScopeKey: 7, ldapConfigKey: 1, domainName: 'corp.example', distinguishedName: 'OU=Svc,DC=corp,DC=example', isExclude: false, includeSubtree: true, isEnabled: true, baseRiskScore: 600, assignClass: 'Service', findUsers: true, findComputers: false }
  const EXCLUDE = { adDiscoveryScopeKey: 8, ldapConfigKey: 1, domainName: 'corp.example', distinguishedName: 'OU=Old,OU=Svc,DC=corp,DC=example', isExclude: true, includeSubtree: true, isEnabled: false, baseRiskScore: 0, assignClass: null, findUsers: true, findComputers: true }
  // D-386: an OU searched for computers only.
  const COMPUTERS = { adDiscoveryScopeKey: 9, ldapConfigKey: 1, domainName: 'corp.example', distinguishedName: 'OU=PCs,DC=corp,DC=example', isExclude: false, includeSubtree: true, isEnabled: true, baseRiskScore: 300, assignClass: null, findUsers: false, findComputers: true }

  it('lists the OUs searched and left out', async () => {
    routeFetch({ 'GET /api/admin/ad-discovery': jsonResponse({ ...STATUS, scopes: [SCOPE, EXCLUDE] }) })
    const wrapper = await mountSection()

    const rows = wrapper.findAll('table.scopes tbody tr').map(r => r.findAll('td').map(td => td.text()))
    expect(rows[0].slice(0, 8)).toEqual(['corp.example', 'OU=Svc,DC=corp,DC=example', 'Include', 'Users', 'This OU and the OUs under it', '600', 'Service', 'Yes'])
    expect(rows[1].slice(2, 8)).toEqual(['Exclude', '—', 'This OU and the OUs under it', '—', '—', 'No'])
  })

  it('says when no OU is set', async () => {
    routeFetch({ 'GET /api/admin/ad-discovery': jsonResponse({ ...STATUS, scopes: [] }) })
    const wrapper = await mountSection()
    expect(wrapper.text()).toContain('No OUs are set, so only the members of the inventoried Access Groups are read.')
  })

  it('adds an OU, and shows why the server refused one', async () => {
    let attempt = 0
    routeFetch({
      'GET /api/admin/ad-discovery': jsonResponse({ ...STATUS, scopes: [] }),
      'POST /api/admin/ad-discovery/scopes': () => ++attempt === 1
        ? jsonResponse({ detail: 'The OU couldn\'t be read in corp.example: There is no such object on the server.' }, false, 400)
        : jsonResponse({ adDiscoveryScopeKey: 9 }, true, 201)
    })
    const wrapper = await mountSection()
    const form = wrapper.find('form.scope-form')

    await choose(form, 'ldapConfigKey', 'corp.example')
    await form.find('input[name="distinguishedName"]').setValue('OU=Svc,DC=corp,DC=example')
    await form.find('input[name="baseRiskScore"]').setValue(600)
    await choose(form, 'assignClass', 'Service')
    await form.trigger('submit')
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toContain('There is no such object on the server.')

    await form.trigger('submit')
    await flushPromises()
    const posts = globalThis.fetch.mock.calls.filter(([url, o]) => url === '/api/admin/ad-discovery/scopes' && o?.method === 'POST')
    expect(JSON.parse(posts[1][1].body)).toEqual({ ldapConfigKey: 1, distinguishedName: 'OU=Svc,DC=corp,DC=example', isExclude: false, includeSubtree: true, isEnabled: true, baseRiskScore: 600, assignClass: 'Service', findUsers: true, findComputers: false, findGroups: false })
    expect(wrapper.text()).toContain('Saved. The next run uses it.')
  })

  it('checks an OU against the directory', async () => {
    routeFetch({
      'GET /api/admin/ad-discovery': jsonResponse({ ...STATUS, scopes: [] }),
      'POST /api/admin/ad-discovery/scopes/check': jsonResponse({ ok: false, error: 'There is no such object on the server.' })
    })
    const wrapper = await mountSection()
    const form = wrapper.find('form.scope-form')
    await choose(form, 'ldapConfigKey', 'lab.example')
    await form.find('input[name="distinguishedName"]').setValue('OU=Missing,DC=lab,DC=example')
    await wrapper.findAll('button').find(b => b.text() === 'Check').trigger('click')
    await flushPromises()

    const check = globalThis.fetch.mock.calls.find(([url]) => url === '/api/admin/ad-discovery/scopes/check')
    expect(JSON.parse(check[1].body)).toEqual({ ldapConfigKey: 2, distinguishedName: 'OU=Missing,DC=lab,DC=example' })
    expect(wrapper.find('.check-result').text()).toBe('Not readable: There is no such object on the server.')
  })

  it('edits an OU as an Exclude, which sends no score or class', async () => {
    routeFetch({
      'GET /api/admin/ad-discovery': jsonResponse({ ...STATUS, scopes: [SCOPE] }),
      'PUT /api/admin/ad-discovery/scopes/7': jsonResponse(null, true, 204)
    })
    const wrapper = await mountSection()
    await wrapper.find('button[aria-label="Edit OU=Svc,DC=corp,DC=example"]').trigger('click')
    const form = wrapper.find('form.scope-form')
    expect(form.find('input[name="distinguishedName"]').element.value).toBe('OU=Svc,DC=corp,DC=example')
    expect(form.find('select[name="ldapConfigKey"]').element.disabled).toBe(true)

    await choose(form, 'isExclude', 'Exclude')
    expect(form.find('input[name="baseRiskScore"]').exists()).toBe(false)
    await form.trigger('submit')
    await flushPromises()

    const put = globalThis.fetch.mock.calls.find(([, o]) => o?.method === 'PUT')
    expect(JSON.parse(put[1].body)).toMatchObject({ isExclude: true, baseRiskScore: 0, assignClass: null })
  })

  // D-386: computers.
  it('lists an OU searched for computers, with no class', async () => {
    routeFetch({ 'GET /api/admin/ad-discovery': jsonResponse({ ...STATUS, scopes: [COMPUTERS] }) })
    const wrapper = await mountSection()
    const row = wrapper.find('table.scopes tbody tr').findAll('td').map(td => td.text())
    expect(row.slice(2, 8)).toEqual(['Include', 'Computers', 'This OU and the OUs under it', '300', '—', 'Yes'])
  })

  it('adds an OU for computers only: no class is asked for or sent', async () => {
    routeFetch({
      'GET /api/admin/ad-discovery': jsonResponse({ ...STATUS, scopes: [] }),
      'POST /api/admin/ad-discovery/scopes': jsonResponse({ adDiscoveryScopeKey: 9 }, true, 201)
    })
    const wrapper = await mountSection()
    const form = wrapper.find('form.scope-form')
    await choose(form, 'ldapConfigKey', 'corp.example')
    await form.find('input[name="distinguishedName"]').setValue('OU=PCs,DC=corp,DC=example')
    await choose(form, 'assignClass', 'Service')
    await form.find('input[name="findComputers"]').setValue(true)
    await form.find('input[name="findUsers"]').setValue(false)
    expect(form.find('select[name="assignClass"]').exists()).toBe(false)
    await form.find('input[name="baseRiskScore"]').setValue(300)
    await form.trigger('submit')
    await flushPromises()

    const post = globalThis.fetch.mock.calls.find(([url, o]) => url === '/api/admin/ad-discovery/scopes' && o?.method === 'POST')
    expect(JSON.parse(post[1].body)).toMatchObject({ baseRiskScore: 300, assignClass: null, findUsers: false, findComputers: true })
  })

  // D-387: groups.
  it('adds an OU for users and groups, and lists what each OU finds', async () => {
    const both = { ...SCOPE, adDiscoveryScopeKey: 10, findGroups: true }
    routeFetch({
      'GET /api/admin/ad-discovery': jsonResponse({ ...STATUS, scopes: [both, COMPUTERS] }),
      'POST /api/admin/ad-discovery/scopes': jsonResponse({ adDiscoveryScopeKey: 11 }, true, 201)
    })
    const wrapper = await mountSection()
    expect(wrapper.findAll('table.scopes tbody tr').map(r => r.findAll('td')[3].text())).toEqual(['Users, Groups', 'Computers'])

    const form = wrapper.find('form.scope-form')
    await choose(form, 'ldapConfigKey', 'corp.example')
    await form.find('input[name="distinguishedName"]').setValue('OU=Admin Groups,DC=corp,DC=example')
    await form.find('input[name="findGroups"]').setValue(true)
    await form.trigger('submit')
    await flushPromises()
    const post = globalThis.fetch.mock.calls.find(([url, o]) => url === '/api/admin/ad-discovery/scopes' && o?.method === 'POST')
    expect(JSON.parse(post[1].body)).toMatchObject({ findUsers: true, findComputers: false, findGroups: true })
  })

  it('shows the groups a run found and those no longer found', async () => {
    const run = { ...STATUS.recentRuns[0], status: 'Succeeded', domainsRead: 2, message: null, targetsFound: 0, groupsFound: 12, groupsCreated: 3, groupsMissing: 1 }
    routeFetch({ 'GET /api/admin/ad-discovery': jsonResponse({ ...STATUS, scopes: [], recentRuns: [run] }) })
    const wrapper = await mountSection()
    expect(wrapper.text()).toContain('40 accounts from 2 of 2 domains; 12 groups (3 new, 1 not found)')
  })

  it('shows the computers a run found', async () => {
    const run = { ...STATUS.recentRuns[0], status: 'Succeeded', domainsRead: 2, message: null, targetsFound: 1200, targetsCreated: 35 }
    routeFetch({ 'GET /api/admin/ad-discovery': jsonResponse({ ...STATUS, scopes: [], recentRuns: [run] }) })
    const wrapper = await mountSection()
    expect(wrapper.text()).toContain('40 accounts from 2 of 2 domains; 1,200 computers (35 new targets)')
  })
})
