import assert from 'node:assert/strict'
import { randomUUID } from 'node:crypto'
import { registerHooks } from 'node:module'
import { resolve } from 'node:path'
import { setTimeout as delay } from 'node:timers/promises'
import { pathToFileURL } from 'node:url'

const checkout = process.env.KOLEOWATCH_ROOT
const base = new URL(process.env.GATEWAY_TEST_URL)
const login = process.env.GATEWAY_TEST_ADMIN
const password = process.env.GATEWAY_TEST_PASSWORD
assert.ok(checkout && login && password)
assert.ok(base.protocol === 'https:' && ['localhost', '127.0.0.1', '[::1]'].includes(base.hostname),
  'Use a loopback HTTPS fixture.')

const cookies = new Map()
async function adminRequest(path, fields) {
  const headers = { cookie: Array.from(cookies.values()).join('; ') }
  const response = await fetch(new URL(path, base), {
    method: fields ? 'POST' : 'GET', headers, body: fields && new URLSearchParams(fields),
    redirect: 'manual', signal: AbortSignal.timeout(10000)
  })
  for (const header of response.headers.getSetCookie()) {
    const pair = header.split(';')[0]
    cookies.set(pair.split('=')[0], pair)
  }
  return response
}

function formToken(html) {
  const value = html.match(/name="__RequestVerificationToken"[^>]*value="([^"]+)"/)?.[1]
  assert.ok(value, 'The fixture did not provide an antiforgery token.')
  return value
}

const loginPage = await adminRequest('/admin/login')
assert.equal(loginPage.status, 200)
const signedIn = await adminRequest('/admin/sign-in', {
  username: login, password, __RequestVerificationToken: formToken(await loginPage.text())
})
assert.equal(signedIn.status, 302)
assert.equal(signedIn.headers.get('location'), '/admin')
const dashboardResponse = await adminRequest('/admin')
assert.equal(dashboardResponse.status, 200)
const dashboard = await dashboardResponse.text()
assert.ok(dashboard.includes('Tryb symulacji'), 'The fixture must use Mock.')
assert.ok(dashboard.includes('Wysyłka włączona') || dashboard.includes('Wysy&#x142;ka w&#x142;&#x105;czona'),
  'Enable sending in the mock fixture.')

const name = 'KoleoWatch QA ' + randomUUID()
const apps = await (await adminRequest('/admin/applications')).text()
const created = await adminRequest('/admin/action/application',
  { name, enabled: 'true', __RequestVerificationToken: formToken(apps) })
assert.equal(created.status, 302)
const appPage = await (await adminRequest('/admin/applications')).text()
const newApp = appPage.slice(appPage.indexOf('<h2>' + name + '</h2>'))
assert.ok(newApp.startsWith('<h2>' + name + '</h2>'), 'The fixture application was not created.')
const appId = newApp.match(/name="applicationId" value="([^"]+)"/)?.[1]
assert.ok(appId)
const keyPage = await adminRequest('/admin/action/api-key',
  { applicationId: appId, name: 'KoleoWatch', __RequestVerificationToken: formToken(appPage) })
assert.equal(keyPage.status, 200)
const key = (await keyPage.text()).match(/<textarea[^>]*>\s*([a-f0-9.]{81})\s*<\/textarea>/)?.[1]
assert.ok(key, 'The fixture API key could not be read.')

const messagesPath = '/3rdparty/v1/messages'
const endpoint = new URL(messagesPath, base)
const configuration = {
  SMS_ENABLED: true,
  SMS_PROVIDER: 'android',
  SMS_GATEWAY_MESSAGES_URL: endpoint.href,
  SMS_GATEWAY_USERNAME: key.split('.')[0],
  SMS_GATEWAY_PASSWORD: { release: () => key },
  SMS_MESSAGE_TTL_SECONDS: 120
}
const sourcePath = 'web/app/services'
const envSymbol = Symbol.for('sms-gateway.test.koleowatch.env')
globalThis[envSymbol] = { get: (name) => configuration[name] }
const envModule = 'data:text/javascript,' + encodeURIComponent(
  'export default globalThis[Symbol.for("sms-gateway.test.koleowatch.env")]')
const hook = registerHooks({
  resolve(specifier, context, next) {
    if (specifier === '#start/env') return { url: envModule, shortCircuit: true }
    if (specifier === '#services/smsapi_service') {
      return { url: pathToFileURL(resolve(checkout, sourcePath, 'smsapi_service.ts')).href, shortCircuit: true }
    }
    return next(specifier, context)
  }
})
const fetchOriginal = globalThis.fetch
const requests = []
globalThis.fetch = async (target, options) => {
  const response = await fetchOriginal(target, options)
  requests.push([options?.method ?? 'GET', response.status])
  return response
}

const id = randomUUID()
try {
  const { default: SmsGatewayService } = await import(
    pathToFileURL(resolve(checkout, sourcePath, 'sms_gateway_service.ts')).href)
  assert.ok(SmsGatewayService.configured())
  const sms = new SmsGatewayService()
  await sms.send('+48500000000', 'KoleoWatch mock test', id)
  await sms.send('+48500000000', 'KoleoWatch mock test', id)
  assert.deepEqual(requests, [['POST', 202], ['POST', 409], ['GET', 200]])
} finally {
  globalThis.fetch = fetchOriginal
  hook.deregister()
  delete globalThis[envSymbol]
}

const request = () => fetch(new URL('/api/v1/messages', base), {
  headers: { 'X-API-Key': key }, signal: AbortSignal.timeout(10000)
})
for (let index = 0; index <= 25; index++) {
  const response = await request()
  assert.equal(response.status, 200)
  const { total, items } = await response.json()
  assert.equal(total, 1)
  assert.equal(items[0].idempotencyKey, id)
  assert.equal(items[0].isSimulated, true)
  if (items[0].status === 'Delivered') {
    assert.equal(items[0].attemptCount, 1)
    assert.ok(items[0].acceptedAt && items[0].deliveredAt)
    console.log('KoleoWatch HTTPS smoke passed: 202, 409, GET 200, one mock delivery.')
    process.exitCode = 0
    break
  }
  assert.ok(index < 25, 'Expected one simulated delivery within the fixture timeout.')
  await delay(500)
}
