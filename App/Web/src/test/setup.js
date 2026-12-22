// D-227: Vitest setup (vitest.config.js setupFiles). Every mount() gets the
// app's i18n plugin, and every test starts in English with the browser's
// number/date format -- see src/test/i18n.js.
import { beforeEach } from 'vitest'
import { config } from '@vue/test-utils'
import { i18n, resetI18n } from './i18n'

config.global.plugins = [...(config.global.plugins ?? []), i18n]

// D-440: the list pages' saved views load on their own (GET /api/saved-views) and add a select; a page's tests
// stub them, and SavedViews.test.js mounts the component itself.
config.global.stubs = { ...(config.global.stubs ?? {}), SavedViews: true }

// D-444: likewise Schedule... beside the export buttons (rules from GET /api/report-subscriptions/rules); its own
// tests are ScheduleReport.test.js.
config.global.stubs.ScheduleReport = true

beforeEach(() => resetI18n())
