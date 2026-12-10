// D2-13 (decidida por el consejo … por delegación del dueño 2026-12-08) — «Resolver N» en lote sobre la selección de la
// bandeja: la llamada de estado EXISTENTE, una por conversación y en serie, sin diálogo. Lo que la persona no ha leído
// no se resuelve (un mensaje entrante sin leer, o uno posterior a la carga que vio), y el aviso dice cuántas quedaron.
// Puro y sin alias de módulo: lo prueba `server-tests/inbox-batch.test.ts`.

export type BatchRow = {
  id: string;
  revision: number;
  unreadCount: number;
  /** The newest inbound message of the conversation as the list read it NOW. */
  lastInboundAt?: string | null;
  /** The newest inbound the person saw when they ticked the row. */
  seenInboundAt?: string | null;
};

/** Split the selection: what can be resolved, and what holds an inbound message nobody has read. */
export function splitResolvable<T extends BatchRow>(rows: readonly T[]): { resolvable: T[]; held: T[] } {
  const resolvable: T[] = [];
  const held: T[] = [];
  for (const row of rows) {
    const arrivedAfterTheLoad = (row.lastInboundAt ?? null) !== (row.seenInboundAt ?? null);
    (row.unreadCount > 0 || arrivedAfterTheLoad ? held : resolvable).push(row);
  }
  return { resolvable, held };
}

export type StatePatch = (id: string, state: 'resolved' | 'open', expectedRevision: number) => Promise<{ revision?: number } | void>;

export type BatchOutcome = {
  /** Resolved: id and the revision to reopen it with. */
  done: { id: string; revision: number }[];
  failed: string[];
};

/** One call per conversation, in series; a failure does not stop the rest and is reported by id. */
export async function applyState(
  rows: readonly { id: string; revision: number }[],
  state: 'resolved' | 'open',
  patch: StatePatch,
): Promise<BatchOutcome> {
  const outcome: BatchOutcome = { done: [], failed: [] };
  for (const row of rows) {
    try {
      const answered = await patch(row.id, state, row.revision);
      outcome.done.push({ id: row.id, revision: answered?.revision ?? row.revision + 1 });
    } catch {
      outcome.failed.push(row.id);
    }
  }
  return outcome;
}

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;

/** «3 resueltas» + what stayed and why — the one sentence the notice shows. */
export function resolvedLine(done: number, held: number, failed: number): string {
  const parts = [plural(done, 'conversación resuelta', 'conversaciones resueltas')];
  if (held > 0)
    parts.push(
      `${plural(held, 'quedó abierta', 'quedaron abiertas')} porque ${held === 1 ? 'tiene' : 'tienen'} mensajes sin leer`,
    );
  if (failed > 0) parts.push(`${plural(failed, 'no se pudo resolver', 'no se pudieron resolver')}`);
  return parts.join(' · ');
}
