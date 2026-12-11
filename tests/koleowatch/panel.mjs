import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { resolve } from 'node:path'

const url = new URL(process.env.GATEWAY_TEST_URL)
assert.ok(url.protocol === 'https:' && url.hostname === '127.0.0.1')
const require = createRequire(resolve(process.env.KOLEOWATCH_ROOT, 'web/package.json'))
const { chromium } = require('playwright')
const browser = await chromium.launch()
try {
  const page = await browser.newPage({ ignoreHTTPSErrors: true })
  const errors = []
  page.on('pageerror', error => errors.push(error.name))
  page.on('response', response => {
    if (response.status() >= 500) errors.push(String(response.status()))
  })
  await page.goto(new URL('/admin/login', url).href)
  await page.locator('input[name="username"]').fill(process.env.GATEWAY_TEST_ADMIN)
  await page.locator('input[name="password"]').fill(process.env.GATEWAY_TEST_PASSWORD)
  await page.getByRole('button', { name: 'Zaloguj' }).click()
  await page.waitForURL('**/admin')
  for (const [width, height] of [[1440, 880], [393, 852], [852, 393]]) {
    await page.setViewportSize({ width, height })
    for (const section of ['Przegląd', 'Historia SMS', 'Aplikacje', 'Dostawcy', 'Ustawienia', 'Dziennik audytowy']) {
      const link = page.getByRole('navigation').getByRole('link', { name: section })
      await link.click()
      await page.locator('main h1').waitFor()
      assert.equal(await link.getAttribute('aria-current'), 'page')
      assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth),
        section + ' exceeds viewport ' + width)
      if (section === 'Aplikacje') {
        await page.locator('summary').getByText('Klucze API', { exact: true }).first().click()
      }
      if (section === 'Historia SMS' || section === 'Aplikacje') {
        const fields = page.locator('input[type="date"]:visible')
        assert.equal(await fields.count(), section === 'Historia SMS' ? 2 : 1)
        const overflowing = await fields.evaluateAll(inputs => inputs.filter(input => {
          const field = input.getBoundingClientRect()
          const label = input.closest('label').getBoundingClientRect()
          return field.left < label.left - 1 || field.right > label.right + 1
        }).map(input => input.name))
        assert.deepEqual(overflowing, [], section + ' date fields overflow at ' + width + '×' + height)
      }
    }
  }

  const theme = page.getByRole('combobox', { name: 'Motyw kolorystyczny' })
  for (const choice of ['dark', 'light']) {
    await theme.selectOption(choice)
    await page.waitForFunction(value => document.documentElement.dataset.theme === value, choice)
    await page.reload()
    await page.waitForFunction(value => document.documentElement.dataset.theme === value, choice)
  }
  await page.getByRole('button', { name: 'Wyloguj' }).click()
  await page.waitForURL('**/admin/login')
  assert.deepEqual(errors, [])
  console.log('Chromium panel passed: desktop and phone layouts in both orientations, date fields, theme and logout.')
} finally {
  await browser.close()
}
