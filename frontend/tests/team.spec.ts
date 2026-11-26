import { test, expect, type Browser, type Page } from '@playwright/test';
import { login, users, type User, openMenu } from './login';
test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: 'wait' });
});
// A teammate exists in Recepción only after their first sign-in, so register them through it.
async function register(browser: Browser, user: User) {
  const context = await browser.newContext();
  await login(await context.newPage(), user);
  await context.close();
}
// Subjects are Keycloak user ids: read the teammate's from the directory by name.
async function subject(page: Page, user: User): Promise<string> {
  const { members } = await (await page.request.get('/api/crm/members/workload')).json();
  return members.find((m: { name: string }) => m.name === users[user].name).subject;
}
async function nav(page: Page, name: string) {
  await openMenu(page);
  await page.getByRole('button', { name, exact: true }).click();
}
test('team assigns multiple conversations, filters workload and transfers one with CRM history', async ({
  page,
  browser,
}, info) => {
  // Register the shared synthetic identity through its normal login, not a fake local member.
  await register(browser, 'agent');
  await login(page);
  const agent = await subject(page, 'agent');
  const admin = await subject(page, 'admin');
  await nav(page, 'Bandeja de entrada');
  await page.getByLabel('Filtrar por estado', { exact: true }).selectOption('');
  // Ola 37 (R37-12): an internal link carries no ↗.
  await expect(page.getByRole('link', { name: 'Números', exact: true })).toHaveAttribute(
    'href',
    '/whatsapp',
  );
  for (const name of ['Ana Martínez', 'Carlos Rivera']) {
    await page.getByLabel('Seleccionar conversación de ' + name, { exact: true }).check();
  }
  await page.getByLabel('Responsable de la selección').selectOption(agent);
  await page.getByRole('button', { name: 'Asignar selección', exact: true }).click();
  await expect(page.getByText('Conversaciones asignadas', { exact: true })).toBeVisible();
  await nav(page, 'Equipo');
  const member = page
    .getByRole('row')
    .filter({ has: page.getByText(users.agent.name, { exact: true }) });
  await expect(member).toBeVisible();
  await page.screenshot({ path: `../artifacts/team-${info.project.name}.png`, fullPage: true });
  await member.getByRole('button', { name: 'Ver conversaciones', exact: true }).click();
  await expect(page.getByLabel('Filtrar por responsable')).toHaveValue('member:' + agent);
  await page.locator('.conversation-card').filter({ hasText: 'Ana Martínez' }).click();
  // Assignment is visible without opening the patient context panel, including on mobile.
  await expect(page.getByLabel('Asignar conversación', { exact: true })).toBeVisible();
  expect((await page.locator('.assignment-bar').boundingBox())!.height).toBeLessThan(100);
  await expect(page.getByLabel('Asignar conversación', { exact: true })).toHaveValue(agent);
  await page.screenshot({
    path: `../artifacts/team-inbox-${info.project.name}.png`,
    fullPage: true,
  });
  await page.getByLabel('Asignar conversación', { exact: true }).selectOption(admin);
  await expect(page.getByText('Responsable actualizado', { exact: true })).toBeVisible();
  // Reassigned work leaves the teammate's queue rather than remaining falsely assigned.
  await expect(page.locator('.conversation-card').filter({ hasText: 'Ana Martínez' })).toHaveCount(
    0,
  );
  await nav(page, 'Actividad');
  await expect(
    page
      .getByText(`Responsable: ${users.agent.name} → ${users.admin.name}.`, { exact: true })
      .first(),
  ).toBeVisible();
  await nav(page, 'Equipo');
  await page.getByRole('button', { name: 'Incorporar compañero', exact: true }).click();
  await expect(
    page.getByRole('heading', { name: 'Incorporar a una persona del hospital' }),
  ).toBeVisible();
  await expect(
    page.getByText('La persona inicia sesión en Recepción con esa cuenta.'),
  ).toBeVisible();
  await page.keyboard.press('Escape');
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  // Leave shared demo conversations ready for subsequent tests/users.
  await nav(page, 'Bandeja de entrada');
  await page.getByLabel('Filtrar por responsable').selectOption('all');
  await page.getByLabel('Filtrar por estado').selectOption('');
  // These filters were cached at the start of the test: select only once the list shows Ana's
  // current owner, or the selection carries revisions from before the reassignments (409). The
  // revalidation of this page has taken more than 5 s on the shared stack under load.
  await expect(
    page.locator('.conversation-card').filter({ hasText: 'Ana Martínez' }),
  ).toContainText(users.admin.name, { timeout: 15000 });
  for (const name of ['Ana Martínez', 'Carlos Rivera']) {
    await page.getByLabel('Seleccionar conversación de ' + name, { exact: true }).check();
  }
  await page.getByLabel('Responsable de la selección').selectOption('none');
  await page.getByRole('button', { name: 'Asignar selección', exact: true }).click();
  await page.getByRole('button', { name: 'Quitar responsable', exact: true }).click();
  await expect(page.getByText('Responsable quitado', { exact: true })).toBeVisible();
});
test('attendant sees team but cannot bulk assign, disable coworkers or edit another owner', async ({
  page,
  browser,
}) => {
  await register(browser, 'admin');
  await login(page, 'agent');
  const admin = await subject(page, 'admin');
  await nav(page, 'Equipo');
  await expect(
    page.getByRole('heading', { name: 'Equipo de atención', exact: true }),
  ).toBeVisible();
  await expect(page.getByRole('button', { name: 'Desactivar acceso', exact: true })).toHaveCount(0);
  // Read the fixture once: a polling response must not outlive the page's test context.
  const response = await page.request.get('/api/crm/conversations');
  expect(response.ok()).toBe(true);
  const rows = await response.json();
  await page.route('**/api/crm/conversations?*', (route) =>
    route.fulfill({
      json: rows.map((row: { conversation: object }) => ({
        ...row,
        conversation: { ...row.conversation, assignedTo: admin },
      })),
    }),
  );
  await nav(page, 'Bandeja de entrada');
  await page.getByLabel('Filtrar por estado').selectOption('');
  await expect(page.getByLabel('Seleccionar conversaciones visibles')).toHaveCount(0);
  await page.locator('.conversation-card').filter({ hasText: 'Ana Martínez' }).click();
  await expect(page.getByLabel('Asignar conversación', { exact: true })).toBeDisabled();
  await expect(
    page.getByText('El responsable o un administrador puede transferirla.'),
  ).toBeVisible();
});
test('MR-20 disabling a teammate asks first: cancel sends nothing, confirm sends one', async ({
  page,
}) => {
  await page.route('**/api/crm/members/workload', (route) =>
    route.fulfill({
      json: {
        unassigned: 0,
        members: [
          {
            subject: 'm-sintetico',
            name: 'Rosa Sintética',
            role: 'agent',
            disabled: false,
            open: 0,
            pending: 0,
            snoozed: 0,
          },
        ],
      },
    }),
  );
  const patches: unknown[] = [];
  await page.route('**/api/crm/members/m-sintetico', (route) => {
    if (route.request().method() !== 'PATCH') return route.fallback();
    patches.push(route.request().postDataJSON());
    return route.fulfill({ json: {} });
  });
  await login(page);
  await nav(page, 'Equipo');
  const disable = page.getByRole('button', { name: 'Desactivar acceso', exact: true });
  await disable.click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cancelar' }).click();
  expect(patches).toHaveLength(0);
  await disable.click();
  await page.getByRole('alertdialog').getByRole('button', { name: 'Desactivar acceso' }).click();
  await expect.poll(() => patches.length).toBe(1);
  expect(patches[0]).toEqual({ disabled: true });
});
