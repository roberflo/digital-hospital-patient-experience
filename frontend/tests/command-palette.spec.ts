import { test, expect } from '@playwright/test';
import { login } from './login';
// G-1 / G-3 (oficio UX, ola 3, equipo N; consejo JKN): ⌘K y atajos de Recepción en el navegador.
// N-1, N-3, N-6 y N-22; la lógica de cada tecla y comando está en ui-tests/commands.test.ts.
const mod = process.platform === 'darwin' ? 'Meta' : 'Control';

test('N-1 / N-3: ⌘K abre, lleva a una vista por la misma navegación y Atrás vuelve', async ({
  page,
}, info) => {
  test.skip(info.project.name !== 'desktop', 'md+ only');
  await login(page, 'agent');
  await page.keyboard.press(`${mod}+k`);
  const palette = page.getByRole('dialog', { name: 'Ir a' });
  await expect(palette).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(palette).toBeHidden();
  await page.keyboard.press(`${mod}+k`);
  await page.keyboard.type('agenda');
  await page.getByRole('option', { name: 'Agenda', exact: true }).click();
  await expect(page).toHaveURL(/\/\?view=calendar$/);
  await page.goBack();
  await expect(page.getByRole('heading', { name: 'Inicio', exact: true })).toBeVisible();
});

test('N-22: «?» abre la hoja de atajos; nada se guarda salvo el interruptor', async ({
  page,
}, info) => {
  test.skip(info.project.name !== 'desktop', 'md+ only');
  await login(page, 'agent');
  await page.locator('body').press('?');
  await expect(page.getByRole('dialog', { name: 'Atajos de teclado' })).toBeVisible();
  expect(await page.evaluate(() => ({ l: localStorage.length, s: sessionStorage.length }))).toEqual(
    {
      l: 0,
      s: 0,
    },
  );
});

test('defecto 23: a 360 px el disparador se ve y abre; ⌘K y «?» también', async ({
  page,
}, info) => {
  test.skip(info.project.name !== 'mobile', 'phone only');
  await login(page, 'agent');
  await page.getByRole('button', { name: 'Buscar' }).click();
  const palette = page.getByRole('dialog', { name: 'Ir a' });
  await expect(palette).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(palette).toBeHidden();
  await page.keyboard.press(`${mod}+k`);
  await expect(palette).toBeVisible();
  await page.keyboard.press('Escape');
  await page.locator('body').press('?');
  await expect(page.getByRole('dialog', { name: 'Atajos de teclado' })).toBeVisible();
});
