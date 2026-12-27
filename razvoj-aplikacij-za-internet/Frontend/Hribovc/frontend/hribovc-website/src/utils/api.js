// Isti naslov backenda kot na strani za prijavo.
const configuredUrl = import.meta.env.VITE_API_BASE_URL

export const apiBaseUrl = configuredUrl
  ? configuredUrl.replace(/\/+$/, '')
  : `http://${window.location.hostname || 'localhost'}:3000`

export const apiUrl = (path) => `${apiBaseUrl}${path}`
