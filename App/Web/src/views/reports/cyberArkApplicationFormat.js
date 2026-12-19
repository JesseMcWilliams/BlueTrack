// D-282/D-412: how the CyberArk Applications report and an application's page show its allowed hours and its
// authentication methods (a hash shows only its type: its value isn't stored).
export function allowedHours(app, t) {
  if (app.accessPermittedFrom == null || app.accessPermittedTo == null) return ''
  if (app.accessPermittedFrom === 0 && app.accessPermittedTo === 24) return t('reports.cyberArkApplications.anyTime')
  return t('reports.cyberArkApplications.hours', { from: app.accessPermittedFrom, to: app.accessPermittedTo })
}

export function authMethod(a) {
  const value = a.authValue ?? [a.subject, a.issuer, a.subjectAlternativeName].filter(Boolean).join('; ')
  return value ? `${a.authType}: ${value}` : a.authType
}
