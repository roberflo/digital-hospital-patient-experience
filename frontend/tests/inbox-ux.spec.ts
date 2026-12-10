import { test, expect, type Page, type Request } from '@playwright/test';
import { login } from './login';
// Lote F (docs/mejoras-revision-2026-10.md, MR-46…MR-58): the WhatsApp inbox, reviewed in the browser
// on 2026-10-25. The API is simulated with page.route in the shapes GET /api/conversations sends
// (`InboxRow`: sendBlock, agentBlock and handoff are always present, null when they do not apply);
// the session is the real Keycloak login.
test.afterEach(async ({ page }) => {
  await page.unrouteAll({ behavior: 'wait' });
});
const channel = {
  id: 'b3c1d2e4-0000-4000-8000-000000000046',
  name: 'WhatsApp principal',
  phoneNumberId: '1234567890',
  coexistence: false,
  enabled: true,
};
type Block = { code: 'channel' | 'window' | 'paused'; reason: string } | null;
function chat(
  name: string,
  conversation: Record<string, unknown> = {},
  row: { sendBlock?: Block; agentBlock?: Block; handoff?: { reason: string; at: string } } = {},
) {
  const contact = {
    id: crypto.randomUUID(),
    name,
    phone: '5037' + Math.floor(1000000 + Math.random() * 8999999),
    email: '',
    tags: '',
    lifecycleStage: 'lead',
  };
  return {
    unreadCount: 0,
    contact,
    channel,
    sendBlock: null as Block,
    agentBlock: null as Block,
    handoff: null as { reason: string; at: string } | null,
    ...row,
    conversation: {
      id: crypto.randomUUID(),
      contactId: contact.id,
      channelId: channel.id,
      status: 'human',
      state: 'open',
      priority: 'normal',
      labels: '',
      revision: 1,
      summary: '',
      lastMessage: 'Hola',
      updatedAt: '2026-10-25T15:00:00Z',
      lastInboundAt: new Date().toISOString(),
      ...conversation,
    },
  };
}
type Row = ReturnType<typeof chat>;
const isList = (r: Request) => new URL(r.url()).pathname === '/api/crm/conversations';
/** Serves the inbox page from `rows(params)`, as the API would answer those filters, and records every list request. */
async function serveInbox(
  page: Page,
  rows: (params: URLSearchParams) => Row[],
  labels: string[] = [],
) {
  const seen: Request[] = [];
  await page.route('**/api/crm/conversations?*', (route) => {
    seen.push(route.request());
    const params = new URL(route.request().url()).searchParams;
    const id = params.get('conversationId');
    const all = rows(params);
    return route.fulfill({ json: id ? all.filter((c) => c.conversation.id === id) : all });
  });
  await page.route('**/api/crm/conversations/labels', (route) => route.fulfill({ json: labels }));
  await page.route('**/api/crm/conversations/*/messages', (route) =>
    route.request().method() === 'GET' ? route.fulfill({ json: [] }) : route.fallback(),
  );
  await page.route('**/api/crm/activities?*', (route) => route.fulfill({ json: [] }));
  return seen;
}
async function agentSwitch(page: Page, agentEnabled: boolean) {
  await page.route('**/api/crm/me', async (route) => {
    const me = await (await route.fetch()).json();
    return route.fulfill({ json: { ...me, tenant: { ...me.tenant, agentEnabled } } });
  });
}
async function openInbox(page: Page) {
  await login(page);
  await page.goto('/?view=inbox');
}
const card = (page: Page, name: string) =>
  page.locator('.conversation-card').filter({ hasText: name });
const header = (page: Page) => page.locator('[data-chat-open] > div').first();
/** Below 1280 px the patient context is a sheet: open it. */
async function context(page: Page, control: ReturnType<Page['getByRole']>) {
  if (!(await control.isVisible()))
    await page.getByRole('button', { name: 'Ver información del paciente' }).click();
}

test('MR-46 with the agent off an agent conversation reads «Sin atender», never «Agente IA»', async ({
  page,
}) => {
  await serveInbox(page, () => [chat('Ana Sintética', { status: 'agent' })]);
  await agentSwitch(page, false);
  await openInbox(page);
  await expect(card(page, 'Ana Sintética').getByText('Sin atender', { exact: true })).toBeVisible();
  await expect(card(page, 'Ana Sintética').getByText('Agente IA')).toHaveCount(0);
  await card(page, 'Ana Sintética').click();
  // The chat header, also on a phone (MR-56): who attends is visible.
  await expect(header(page).getByText('Sin atender', { exact: true })).toBeVisible();
  await expect(header(page).getByText('Agente IA')).toHaveCount(0);
});

test('MR-46 with the agent on the same conversation still reads «Agente IA»', async ({ page }) => {
  await serveInbox(page, () => [chat('Ana Sintética', { status: 'agent' })]);
  await agentSwitch(page, true);
  await openInbox(page);
  await expect(card(page, 'Ana Sintética').getByText('Agente IA', { exact: true })).toBeVisible();
  await expect(card(page, 'Ana Sintética').getByText('Sin atender')).toHaveCount(0);
});

test('MR-47 a handoff shows «Transferida» and its reason on the card and in the chat', async ({
  page,
}) => {
  const reason = 'Pregunta por un cambio de dosis';
  await serveInbox(page, () => [
    chat(
      'Ana Sintética',
      { priority: 'urgent', lastMessage: 'Último mensaje sintético', summary: reason },
      { handoff: { reason, at: '2026-10-25T15:00:00Z' } },
    ),
  ]);
  await openInbox(page);
  const ana = card(page, 'Ana Sintética');
  await expect(ana.getByText('Transferida', { exact: true })).toBeVisible();
  await expect(ana.getByText('Motivo: ' + reason, { exact: true })).toBeVisible();
  await expect(ana.getByText('Urgente', { exact: true })).toBeVisible();
  await ana.click();
  await expect(page.getByText('Transferida por el agente', { exact: true })).toBeVisible();
  await expect(page.locator('[data-chat-open]').getByText(reason, { exact: true })).toBeVisible();
});

test('MR-48 a closed window is said before typing and «Enviar» stays disabled', async ({
  page,
}) => {
  const reason =
    'Ventana de 24 horas cerrada: WhatsApp solo permite enviar plantillas aprobadas hasta que el paciente vuelva a escribir.';
  const ana = chat('Ana Sintética', {}, { sendBlock: { code: 'window', reason } });
  await serveInbox(page, () => [ana]);
  const sends: unknown[] = [];
  await page.route(`**/api/crm/conversations/${ana.conversation.id}/messages`, (route) => {
    if (route.request().method() === 'POST') sends.push(route.request().postData());
    return route.fallback();
  });
  await openInbox(page);
  await card(page, 'Ana Sintética').click();
  // Ola 37 (R37-3): the notice names the closed window and offers what exists, not templates.
  await expect(
    page.getByText('La ventana de WhatsApp está cerrada', { exact: true }),
  ).toBeVisible();
  await expect(page.getByText(reason, { exact: true })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Llamar' })).toHaveAttribute('href', /^tel:\+/);
  await page.getByLabel('Mensaje al paciente').fill('Hola');
  const send = page.getByRole('button', { name: 'Enviar', exact: true });
  await expect(send).toBeDisabled();
  await expect(send).toHaveAccessibleDescription(/Ventana de 24 horas cerrada/);
  await expect(page.locator('label[title="Adjuntar archivo"] input')).toBeDisabled();
  await expect(page.getByText(/Kapso/)).toHaveCount(0);
  expect(sends).toHaveLength(0);
});

test('MR-49 «Activar agente» says nobody will be responsible, and is off when the agent cannot send', async ({
  page,
  isMobile,
}) => {
  const reason = 'Este número está desactivado. Un administrador puede activarlo en WhatsApp.';
  const free = chat('Ana Sintética');
  const blocked = chat('Bruno Sintético', {}, { agentBlock: { code: 'channel', reason } });
  await serveInbox(page, () => [free, blocked]);
  await agentSwitch(page, true);
  const patches: unknown[] = [];
  await page.route('**/api/crm/conversations/*', (route) => {
    if (route.request().method() !== 'PATCH') return route.fallback();
    patches.push(route.request().postDataJSON());
    return route.fulfill({ json: free.conversation });
  });
  await openInbox(page);
  await card(page, 'Ana Sintética').click();
  await page.getByRole('button', { name: 'Activar agente' }).click();
  await expect(page.getByRole('alertdialog')).toContainText(
    'La conversación quedará sin responsable',
  );
  await page.getByRole('alertdialog').getByRole('button', { name: 'Cancelar' }).click();
  expect(patches).toHaveLength(0);
  await expect(page.getByRole('alertdialog')).toHaveCount(0);
  if (isMobile) await page.getByRole('button', { name: 'Volver a conversaciones' }).click();
  await card(page, 'Bruno Sintético').click();
  await expect(page.getByRole('button', { name: 'Activar agente' })).toBeDisabled();
  await expect(page.getByText('El agente no podría responder: ' + reason)).toBeVisible();
});

test('MR-50 a conversation whose state leaves the filter stays open', async ({ page }) => {
  const ana = chat('Ana Sintética');
  let state = 'open';
  // The list follows the state filter; asked for by id the API answers in any state.
  await serveInbox(page, (params) => {
    const row = { ...ana, conversation: { ...ana.conversation, state } };
    const filter = params.get('state');
    return params.get('conversationId') || !filter || filter === state ? [row] : [];
  });
  await page.route('**/api/crm/conversations/*/workflow', (route) => {
    state = route.request().postDataJSON().state;
    return route.fulfill({ json: { ...ana.conversation, state } });
  });
  await openInbox(page);
  await card(page, 'Ana Sintética').click();
  const select = page.getByLabel('Estado de conversación', { exact: true });
  await context(page, select);
  await select.selectOption('pending');
  await expect.poll(() => state).toBe('pending');
  await expect(select).toHaveValue('pending');
  await expect(page.locator('[data-chat-open] h2')).toHaveText('Ana Sintética');
});

test('MR-51 postponing sets state and time together, and another delay reschedules', async ({
  page,
}) => {
  const ana = chat('Ana Sintética');
  await serveInbox(page, () => [ana]);
  const sent: { state: string; snoozedUntil: string }[] = [];
  await page.route('**/api/crm/conversations/*/workflow', (route) => {
    sent.push(route.request().postDataJSON());
    return route.fulfill({ json: ana.conversation });
  });
  await openInbox(page);
  await card(page, 'Ana Sintética').click();
  const day = page.getByRole('button', { name: 'Posponer 1 día' });
  await context(page, day);
  await expect(
    page.getByLabel('Estado de conversación', { exact: true }).locator('option[value=snoozed]'),
  ).toBeDisabled();
  await day.click();
  await expect.poll(() => sent.length).toBe(1);
  await page.getByRole('button', { name: 'Posponer 1 semana' }).click();
  await expect.poll(() => sent.length).toBe(2);
  const hours = sent.map((b) => (Date.parse(b.snoozedUntil) - Date.now()) / 3600000);
  expect(sent.map((b) => b.state)).toEqual(['snoozed', 'snoozed']);
  expect(hours[0]).toBeGreaterThan(23);
  expect(hours[0]).toBeLessThanOrEqual(24);
  expect(hours[1]).toBeGreaterThan(167);
  expect(hours[1]).toBeLessThanOrEqual(168);
});

test('MR-52 cards show two labels and «+N»; the label filter lists the hospital’s labels', async ({
  page,
}) => {
  await serveInbox(page, () => [chat('Ana Sintética', { labels: 'cita, receta, urgente' })], [
    'cita',
    'receta',
    'urgente',
  ]);
  await openInbox(page);
  const ana = card(page, 'Ana Sintética');
  await expect(ana.getByText('cita', { exact: true })).toBeVisible();
  await expect(ana.getByText('receta', { exact: true })).toBeVisible();
  await expect(ana.getByText('+1', { exact: true })).toBeVisible();
  await expect(ana.getByText('urgente', { exact: true })).toHaveCount(0);
  await page.getByRole('button', { name: /^Más filtros/ }).click();
  const filter = page.getByLabel('Filtrar por etiqueta');
  await expect(filter.locator('option')).toHaveText([
    'Todas las etiquetas',
    'cita',
    'receta',
    'urgente',
  ]);
  const labelled = page.waitForRequest(
    (r) => isList(r) && new URL(r.url()).searchParams.get('label') === 'receta',
  );
  await filter.selectOption('receta');
  await labelled;
});

test('MR-53 the inbox search is sent to the server as q=', async ({ page }) => {
  await serveInbox(page, () => [chat('Ana Sintética')]);
  await openInbox(page);
  const searched = page.waitForRequest(
    (r) => isList(r) && new URL(r.url()).searchParams.get('q') === 'receta',
  );
  await page.getByLabel('Buscar', { exact: true }).fill('receta');
  await searched;
  await expect(page.getByText(/solo revisa las 100 conversaciones/)).toHaveCount(0);
});

test('MR-54 the open conversation is in the address and a reload opens it again', async ({
  page,
}) => {
  const ana = chat('Ana Sintética');
  await serveInbox(page, () => [ana, chat('Bruno Sintético')]);
  await openInbox(page);
  await card(page, 'Ana Sintética').click();
  await expect(page).toHaveURL(new RegExp('conversationId=' + ana.conversation.id));
  await page.reload();
  await expect(page.locator('[data-chat-open] h2')).toHaveText('Ana Sintética');
});

test('MR-55 MR-58 nothing covers «Agente»; the context button only exists without a third column', async ({
  page,
  isMobile,
}) => {
  await serveInbox(page, () => [chat('Ana Sintética')]);
  await openInbox(page);
  const agent = await page.getByRole('button', { name: 'Agente', exact: true }).boundingBox();
  const more = await page.getByRole('button', { name: /^Más filtros/ }).boundingBox();
  expect(agent && more).toBeTruthy();
  const overlap =
    agent!.x < more!.x + more!.width &&
    more!.x < agent!.x + agent!.width &&
    agent!.y < more!.y + more!.height &&
    more!.y < agent!.y + agent!.height;
  expect(overlap).toBe(false);
  await card(page, 'Ana Sintética').click();
  // 1440 px (desktop project): the third column is there and the button would only duplicate it.
  await expect(page.getByRole('button', { name: 'Ver información del paciente' })).toHaveCount(
    isMobile ? 1 : 0,
  );
  await expect(page.getByRole('heading', { name: 'Expediente del hospital' }))[
    isMobile ? 'toBeHidden' : 'toBeVisible'
  ]();
});

test('MR-56 an open chat shows who attends; the inbox keeps an accessible page title and a visible breadcrumb on every width', async ({
  page,
  isMobile,
}) => {
  await serveInbox(page, () => [chat('Ana Sintética')]);
  await openInbox(page);
  // MR-56 enmendado por la ola 37 (R37-1): the inbox's h1 is in the accessibility tree on every width
  // (getByRole skips what is display:none or aria-hidden), shown only to screen readers; the breadcrumb
  // shows where the person is, and the search lives in the list column.
  const title = page.getByRole('heading', { name: 'Bandeja de entrada', level: 1 });
  const crumb = page
    .getByRole('navigation', { name: 'Ruta de navegación' })
    .getByText('Bandeja de entrada');
  await expect(title).toHaveCount(1);
  await expect(crumb).toBeVisible();
  await card(page, 'Ana Sintética').click();
  await expect(header(page).getByText('Atención humana', { exact: true })).toBeVisible();
  // With a chat open, a phone too: the title is still there for screen readers.
  await expect(title).toHaveCount(1);
  await expect(crumb).toBeVisible();
  // A phone gives the chat the whole page (the list and its search go); a desktop keeps both beside it.
  await expect(page.getByLabel('Buscar', { exact: true }))[
    isMobile ? 'toBeHidden' : 'toBeVisible'
  ]();
  if (isMobile) {
    await page.getByRole('button', { name: 'Volver a conversaciones' }).click();
    await expect(page.getByLabel('Buscar', { exact: true })).toBeVisible();
  }
});

// docs/agent-trail.md S1: what the agent did in this conversation, inside the attention notice.
// The feed is simulated with page.route in the shape of GET /api/activity-feed.
const trailStep = (n: number) => ({
  id: crypto.randomUUID(),
  kind: 'agent_tool',
  category: 'ai_action',
  actor: 'Agente',
  actorRole: 'agent_ai',
  careType: 'ai',
  body: `Consulta de disponibilidad: completado. (${n})`,
  createdAt: '2026-10-25T16:30:00Z',
});
const trailButton = (page: Page) => page.getByRole('button', { name: 'Qué hizo el agente aquí' });
async function serveTrail(
  page: Page,
  answer: (params: URLSearchParams) => { status?: number; json: object },
) {
  const seen: URLSearchParams[] = [];
  await page.route('**/api/crm/activity-feed?*', (route) => {
    const params = new URL(route.request().url()).searchParams;
    seen.push(params);
    const { status = 200, json } = answer(params);
    return route.fulfill({ status, json });
  });
  return seen;
}
const feedPage = (items: object[], total = items.length, pageNumber = 1) => ({
  json: { items, total, page: pageNumber, pageSize: 30, careCounts: {} },
});
async function openConversation(page: Page, row: Row) {
  await serveInbox(page, () => [row]);
  await openInbox(page);
  await card(page, row.contact.name).click();
}

test('AT-1 the trail asks for this conversation, never the contact, and only once opened', async ({
  page,
}) => {
  const row = chat('Ana Sintética', { status: 'agent' });
  const seen = await serveTrail(page, () => feedPage([trailStep(1)]));
  await openConversation(page, row);
  await expect(trailButton(page)).toHaveAttribute('aria-expanded', 'false');
  expect(seen).toHaveLength(0);
  await trailButton(page).click();
  await expect(page.getByText('Consulta de disponibilidad: completado. (1)')).toBeVisible();
  expect(seen[0].get('conversationId')).toBe(row.conversation.id);
  expect(seen[0].has('contactId')).toBe(false);
});

test('AT-7 a failing trail shows «Reintentar» and the patient can still be answered', async ({
  page,
  isMobile,
}) => {
  let failing = true;
  await serveTrail(page, () =>
    failing ? { status: 500, json: { error: 'x' } } : feedPage([trailStep(1)]),
  );
  await openConversation(page, chat('Ana Sintética', { status: 'human', assignedTo: null }));
  await trailButton(page).click();
  const retry = page.getByRole('button', { name: 'Reintentar' });
  await expect(retry).toBeVisible();
  const draft = page.getByLabel('Mensaje al paciente');
  if (!isMobile) {
    // From 1280 px the trail is not modal: the team writes to the patient with it open.
    await draft.click();
    await draft.pressSequentially('Le escribo con el rastro abierto');
    await expect(draft).toHaveValue('Le escribo con el rastro abierto');
    await expect(retry).toBeVisible();
  }
  failing = false;
  await retry.click();
  await expect(page.getByText('Consulta de disponibilidad: completado. (1)')).toBeVisible();
  if (isMobile) {
    // Below 1280 px the trail is modal (it would cover the composer): close it, then write.
    await page.keyboard.press('Escape');
    await expect(trailButton(page)).toHaveAttribute('aria-expanded', 'false');
    await draft.click();
    await draft.pressSequentially('Le escribo tras cerrar el rastro');
    await expect(draft).toHaveValue('Le escribo tras cerrar el rastro');
  }
});

test('AT-8 with more than 30 steps the previous ones are one click away', async ({ page }) => {
  const seen = await serveTrail(page, (p) =>
    feedPage([trailStep(Number(p.get('page')))], 31, Number(p.get('page'))),
  );
  const row = chat('Ana Sintética', { status: 'agent' });
  await openConversation(page, row);
  await trailButton(page).click();
  await page
    .getByRole('navigation', { name: 'Páginas del rastro' })
    .getByRole('button', { name: 'Siguiente' })
    .click();
  await expect(page.getByText('Consulta de disponibilidad: completado. (2)')).toBeVisible();
  expect(seen.at(-1)?.get('page')).toBe('2');
  expect(seen.at(-1)?.get('conversationId')).toBe(row.conversation.id);
});

test('AT-9 the trail refreshes within 10 s only when open and on page 1', async ({ page }) => {
  // runFor, not fastForward: with fastForward the second poll never fires (measured), so the refresh was untestable.
  await page.clock.install();
  const seen = await serveTrail(page, (p) => feedPage([trailStep(1)], 31, Number(p.get('page'))));
  await openConversation(page, chat('Ana Sintética', { status: 'agent' }));
  await page.clock.runFor(11000);
  expect(seen).toHaveLength(0); // closed: nothing is read
  await trailButton(page).click();
  await expect.poll(() => seen.length).toBe(1);
  await page.clock.runFor(11000);
  await expect.poll(() => seen.length).toBe(2); // open on page 1: it refreshes by itself
  await page
    .getByRole('navigation', { name: 'Páginas del rastro' })
    .getByRole('button', { name: 'Siguiente' })
    .click();
  await expect.poll(() => seen.length).toBe(3);
  await page.clock.runFor(11000);
  await page.waitForTimeout(500);
  expect(seen).toHaveLength(3); // page 2: no polling
});

test('AT-10 the trail opens by keyboard, announces its state and fits 360 px', async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 800 });
  await serveTrail(page, () => feedPage([trailStep(1)]));
  await openConversation(page, chat('Ana Sintética', { status: 'agent' }));
  await trailButton(page).focus();
  await page.keyboard.press('Enter');
  // Ola 37 (segunda revisión I-A): below 1280 px the trail is a modal sheet. It announces itself as a
  // dialog with its name and takes the focus; the page behind (its trigger too) is hidden from AT.
  const sheet = page.getByRole('dialog', { name: 'Qué hizo el agente aquí' });
  await expect(sheet).toBeVisible();
  await expect.poll(() => sheet.evaluate((d) => d.contains(document.activeElement))).toBe(true);
  await expect(page.getByText('Consulta de disponibilidad: completado. (1)')).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  await page.keyboard.press('Escape');
  await expect(sheet).toHaveCount(0);
  await expect(trailButton(page)).toHaveAttribute('aria-expanded', 'false');
  await expect(trailButton(page)).toBeFocused();
  // Reduced motion: ui-tests/chat-panel.test.ts AT_10 (spinner motion-reduce:animate-none).
});

test('AT-10b at 1440 px the trail is not modal: focus stays on its trigger, and Escape from the composer leaves it there', async ({
  page,
  isMobile,
}) => {
  test.skip(isMobile, 'the non-modal trail exists only with the context column (≥1280 px)');
  await page.setViewportSize({ width: 1440, height: 1000 });
  await serveTrail(page, () => feedPage([trailStep(1)]));
  await openConversation(page, chat('Ana Sintética', { status: 'agent' }));
  await trailButton(page).focus();
  await page.keyboard.press('Enter');
  await expect(trailButton(page)).toHaveAttribute('aria-expanded', 'true');
  await expect(trailButton(page)).toBeFocused();
  await expect(page.getByText('Consulta de disponibilidad: completado. (1)')).toBeVisible();
  const draft = page.getByLabel('Mensaje al paciente');
  await draft.click();
  await draft.pressSequentially('Hola');
  await page.keyboard.press('Escape');
  await expect(trailButton(page)).toHaveAttribute('aria-expanded', 'false');
  await expect(draft).toBeFocused();
  await expect(draft).toHaveValue('Hola');
});

test('AT-5 a conversation of the agent whose number is off can be taken', async ({ page }) => {
  await agentSwitch(page, true); // MR-49: else «apagado» wins as the reason
  await serveTrail(page, () => feedPage([]));
  await openConversation(
    page,
    chat(
      'Ana Sintética',
      { status: 'agent' },
      { agentBlock: { code: 'channel', reason: 'El número está desactivado.' } },
    ),
  );
  await expect(
    page.getByText('El agente no podría responder: El número está desactivado.'),
  ).toBeVisible();
  await expect(page.getByText('El agente está atendiendo')).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Tomar conversación' })).toBeEnabled();
  await expect(header(page).getByText('Sin atender', { exact: true })).toBeVisible();
});

// Ola 37, revisión M-4: the wiring the node tests cannot click (docs/ux-ola37.md).
test('R37-2 a send that comes back failed keeps the text in the box, and its retry empties it once sent', async ({
  page,
}) => {
  const ana = chat('Ana Sintética');
  await serveInbox(page, () => [ana]);
  let status = 'failed';
  const sent: string[] = [];
  await page.route(`**/api/crm/conversations/${ana.conversation.id}/messages`, (route) => {
    if (route.request().method() !== 'POST') return route.fallback();
    sent.push(route.request().headers()['idempotency-key']);
    const at = new Date().toISOString();
    return route.fulfill({
      json: {
        id: crypto.randomUUID(),
        sender: 'human',
        body: 'Le confirmo',
        type: 'text',
        status,
        createdAt: at,
        receivedAt: at,
      },
    });
  });
  await openInbox(page);
  await card(page, 'Ana Sintética').click();
  const draft = page.getByLabel('Mensaje al paciente');
  await draft.fill('Le confirmo');
  await draft.press('ControlOrMeta+Enter');
  await expect.poll(() => sent.length).toBe(1);
  // The answer arrived (its notice is on screen) and the text is still there.
  await expect(page.getByText('El mensaje no se envió. Inténtalo de nuevo.')).toBeVisible();
  await expect(draft).toHaveValue('Le confirmo');
  status = 'sent';
  await page.route(`**/api/crm/conversations/${ana.conversation.id}/messages`, (route) =>
    route.request().method() === 'GET'
      ? route.fulfill({
          json: [
            {
              id: 'f',
              sender: 'human',
              body: 'Le confirmo',
              type: 'text',
              status: 'failed',
              createdAt: new Date().toISOString(),
              receivedAt: new Date().toISOString(),
            },
          ],
        })
      : route.fallback(),
  );
  await page.getByRole('button', { name: 'Reintentar', exact: true }).click();
  await expect.poll(() => sent.length).toBe(2);
  expect(new Set(sent).size).toBe(2);
  // The retry's key is the failed message's own (segunda revisión M-a).
  expect(sent[1]).toBe('retry:f');
  await expect(draft).toHaveValue('');
  // Used once, it is not offered again for that message.
  await expect(page.getByRole('button', { name: 'Reintentar', exact: true })).toHaveCount(0);
});

test('R37-4 «Nueva cita» in the conversation opens the Agenda form with that contact chosen', async ({
  page,
}) => {
  const ana = chat('Ana Sintética');
  ana.contact = { ...ana.contact, patientId: 'p-ana' } as typeof ana.contact;
  await serveInbox(page, () => [ana]);
  await page.route('**/api/crm/contacts?patientId=*', (route) =>
    route.fulfill({
      json: [{ ...ana.contact, id: crypto.randomUUID(), name: 'Otro contacto' }, ana.contact],
    }),
  );
  await openInbox(page);
  await card(page, 'Ana Sintética').click();
  const book = page.getByRole('button', { name: 'Nueva cita', exact: true });
  await context(page, book);
  await book.click();
  await expect(page.getByRole('dialog', { name: 'Nueva cita' })).toBeVisible();
  await expect(page.locator('#appointment-contact')).toHaveValue(ana.contact.id);
  expect(new URL(page.url()).searchParams.get('view')).toBe('inbox');
});

// RB-2e (docs/backend-ola37.md) amends R37-7: the card opens «Necesitan respuesta», which the server filters.
// R37-7, kept (I-2 of the review): an address with status=human still opens on people; the card moved to RB-2.
test('R37-7 an inbox address with status=human opens on people, and a manual change drops status=', async ({
  page,
}) => {
  const seen = await serveInbox(page, () => [chat('Ana Sintética')]);
  await login(page);
  await page.goto('/?view=inbox&status=human');
  await expect(page.getByRole('button', { name: 'Personas', exact: true })).toHaveAttribute(
    'aria-pressed',
    'true',
  );
  await expect.poll(() => new URL(seen.at(-1)!.url()).searchParams.get('status')).toBe('human');
  await page.getByRole('button', { name: 'Todas', exact: true }).click();
  await expect.poll(() => new URL(page.url()).searchParams.has('status')).toBe(false);
});
test('RB-2 «Esperando a su equipo» opens «Necesitan respuesta», and turning it off drops needsReply=', async ({
  page,
}) => {
  const seen = await serveInbox(page, () => [chat('Ana Sintética')]);
  await login(page);
  await page.goto('/');
  await page.getByRole('link', { name: /Esperando a su equipo/ }).click();
  const toggle = page.getByRole('button', { name: 'Necesitan respuesta', exact: true });
  await expect(toggle).toHaveAttribute('aria-pressed', 'true');
  await expect.poll(() => new URL(seen.at(-1)!.url()).searchParams.get('needsReply')).toBe('true');
  // I-1: what travels is what /overview counts: every state, no own-number channel.
  const sent = new URL(seen.at(-1)!.url()).searchParams;
  expect([sent.has('state'), sent.has('channelId'), sent.get('assignment')]).toEqual([
    false,
    false,
    'all',
  ]);
  await toggle.click();
  await expect(toggle).toHaveAttribute('aria-pressed', 'false');
  await expect.poll(() => new URL(page.url()).searchParams.has('needsReply')).toBe(false);
  await expect.poll(() => new URL(seen.at(-1)!.url()).searchParams.has('needsReply')).toBe(false);
});
// RB-3 (docs/backend-ola37.md): «Ver mensaje» in a step of the trail leads to that bubble and gives it the focus.
test("RB-3 «Ver mensaje» brings the step's bubble into view with the focus", async ({ page }) => {
  const row = chat('Ana Sintética', { status: 'agent' });
  const messageId = crypto.randomUUID();
  const messages = Array.from({ length: 30 }, (_, i) => ({
    id: i === 0 ? messageId : crypto.randomUUID(),
    sender: i === 0 ? 'agent' : 'patient',
    body: i === 0 ? 'Le comparto los horarios de mañana.' : `Mensaje sintético ${i}`,
    type: 'text',
    status: i === 0 ? 'sent' : 'received',
    createdAt: new Date(Date.UTC(2026, 9, 25, 15, i)).toISOString(),
    receivedAt: new Date(Date.UTC(2026, 9, 25, 15, i)).toISOString(),
  }));
  await serveTrail(page, () =>
    feedPage([
      {
        ...trailStep(1),
        kind: 'response',
        category: 'response',
        body: 'Respuesta al paciente por WhatsApp.',
        deliveryStatus: 'sent',
        messageId,
      },
    ]),
  );
  await serveInbox(page, () => [row]);
  await page.route('**/api/crm/conversations/*/messages', (route) =>
    route.request().method() === 'GET' ? route.fulfill({ json: messages }) : route.fallback(),
  );
  await openInbox(page);
  await card(page, row.contact.name).click();
  await trailButton(page).click();
  await page.getByRole('button', { name: 'Ver mensaje' }).click();
  const bubble = page.locator(`[id="mensaje-${messageId}"]`);
  await expect(bubble).toBeFocused();
  await expect(bubble).toBeInViewport();
  await expect(bubble).toHaveAttribute('data-highlight', '');
});

// D5 · RCT-14 (docs/recontacto-con-plantilla.md, owner 2026-12-08): from the closed-window notice a template goes out in two
// actions at most, with the literal preview between them. The catalogue and the send are simulated with page.route.
test('RCT-14 a template goes out in two clicks, with the literal preview and the next booked appointment chosen', async ({
  page,
}, info) => {
  const reason =
    'Ventana de 24 horas cerrada: WhatsApp solo permite enviar plantillas aprobadas hasta que el paciente vuelva a escribir.';
  const ana = chat('Ana Sintética', {}, { sendBlock: { code: 'window', reason } });
  await serveInbox(page, () => [ana]);
  const footer = 'Si no deseas recibir estos mensajes, responde BAJA.';
  const outreach = {
    enabled: true,
    consent: true,
    waiting: false,
    templates: [
      {
        name: 'recepcion_seguimiento_v1',
        purpose: 'Retomar conversación',
        status: 'APPROVED',
        ready: true,
        needsAppointment: false,
        preview: 'Hola, te escribimos de *Hospital Sintético* para dar seguimiento a tu mensaje.',
        footer,
      },
      {
        name: 'recepcion_cita_novedad_v1',
        purpose: 'Novedad de cita',
        status: 'APPROVED',
        ready: true,
        needsAppointment: true,
        preview:
          'Hola, hay una novedad sobre tu cita en *Hospital Sintético* del {{fecha}} a las {{hora}}.',
        footer,
      },
    ],
    appointments: [
      {
        appointmentId: 'c-1',
        startsAt: '2026-12-14T16:30:00Z',
        fecha: '14/12/2026',
        hora: '10:30',
        status: 'cancelled-by-clinic',
        service: 'Limpieza',
      },
      {
        appointmentId: 'b-1',
        startsAt: '2026-12-17T16:30:00Z',
        fecha: '17/12/2026',
        hora: '10:30',
        status: 'booked',
        service: 'Limpieza',
      },
    ],
  };
  const posts: { name: string; appointmentId: string | null }[] = [];
  await page.route(`**/api/crm/conversations/${ana.conversation.id}/templates`, (route) => {
    if (route.request().method() === 'GET') return route.fulfill({ json: outreach });
    posts.push(route.request().postDataJSON());
    return route.fulfill({
      json: {
        id: crypto.randomUUID(),
        sender: 'human',
        type: 'template',
        body: '',
        status: 'sent',
        createdAt: new Date().toISOString(),
      },
    });
  });
  await openInbox(page);
  await card(page, 'Ana Sintética').click();
  for (const [purpose, appointmentId, said] of [
    ['Retomar conversación', null, 'para dar seguimiento a tu mensaje'],
    ['Novedad de cita', 'b-1', 'del 17/12/2026 a las 10:30'],
  ] as const) {
    let clicks = 0;
    await page.getByRole('button', { name: new RegExp(purpose) }).click();
    clicks++;
    const preview = page.getByTestId('template-preview');
    await expect(preview).toContainText(said);
    await expect(preview.locator('strong')).toHaveText('Hospital Sintético');
    await expect(preview).toContainText(footer);
    if (appointmentId)
      await expect(page.getByRole('combobox', { name: 'Cita' })).toHaveValue(appointmentId);
    await preview.screenshot({
      path: `../artifacts/rct14-${posts.length}-${info.project.name}.png`,
    });
    await page.getByRole('dialog').getByRole('button', { name: 'Enviar' }).click();
    clicks++;
    await expect.poll(() => posts.length).toBe(appointmentId ? 2 : 1);
    expect(clicks).toBeLessThanOrEqual(2);
    expect(posts.at(-1)).toMatchObject({ appointmentId });
    await expect(page.getByRole('dialog')).toHaveCount(0);
    // The window did not reopen: the notice is still there.
    await expect(
      page.getByText('La ventana de WhatsApp está cerrada', { exact: true }),
    ).toBeVisible();
  }
});

// D2-13 (decidida por el consejo … por delegación del dueño 2026-12-08): «Resolver N» en lote, sin diálogo, con «Deshacer»
// y sin resolver lo que tiene un mensaje entrante sin leer. Diez conversaciones, tres acciones: seleccionar las visibles,
// «Resolver 10» y (si se arrepiente) «Deshacer». El API se simula como en el resto del archivo; la sesión es la real.
test('D2-13 resolve the visible conversations in three actions, leave the unread one open, and undo', async ({ page }) => {
  const rows = Array.from({ length: 10 }, (_, n) =>
    chat(`Paciente Sintético ${n + 1}`, { revision: 1 }, n === 9 ? {} : {}),
  );
  rows[9]!.unreadCount = 2;
  const patched: { id: string; state: string }[] = [];
  await serveInbox(page, () => rows);
  await page.route('**/api/crm/conversations/*/workflow', async (route) => {
    const id = new URL(route.request().url()).pathname.split('/').at(-2)!;
    const body = route.request().postDataJSON() as { state: string; expectedRevision: number };
    patched.push({ id, state: body.state });
    return route.fulfill({ json: { revision: body.expectedRevision + 1 } });
  });
  await openInbox(page);

  await page.getByLabel('Seleccionar conversaciones visibles').click(); // 1
  await page.getByRole('button', { name: 'Resolver 10' }).click(); // 2
  const notice = page.getByText('9 conversaciones resueltas · 1 quedó abierta porque tiene mensajes sin leer');
  await expect(notice, 'the notice says how many were resolved and how many stayed').toBeVisible();
  expect(patched.filter((p) => p.state === 'resolved')).toHaveLength(9);
  expect(patched.some((p) => p.id === rows[9]!.conversation.id), 'the unread one is never resolved').toBe(false);
  await expect(page.getByRole('alertdialog'), 'no dialog').toHaveCount(0);

  await page.getByRole('button', { name: 'Deshacer' }).click(); // 3
  await expect.poll(() => patched.filter((p) => p.state === 'open').length).toBe(9);
});

test('D2-13 the factory views «Mías abiertas» and «Sin asignar» are in the saved-views menu and filter by assignment', async ({ page }) => {
  const seen = await serveInbox(page, () => [chat('Ana Sintética')]);
  await page.route('**/api/crm/inbox-views', (route) => route.fulfill({ json: [] }));
  await openInbox(page);
  await page.getByLabel('Vistas guardadas').selectOption({ label: 'Mías abiertas' });
  await expect.poll(() => seen.at(-1)?.url() ?? '').toContain('assignment=mine');
  await page.getByLabel('Vistas guardadas').selectOption({ label: 'Sin asignar' });
  await expect.poll(() => seen.at(-1)?.url() ?? '').toContain('assignment=unassigned');
});
