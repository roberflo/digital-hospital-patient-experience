'use client';
import {
  useEffect,
  useId,
  useState,
  useRef,
  useSyncExternalStore,
  type FormEvent,
  type UIEvent,
} from 'react';
import useSWR from 'swr';
import {
  Search,
  Plus,
  Send,
  Paperclip,
  Sparkles,
  UserRound,
  Check,
  CheckCheck,
  CircleCheck,
  Clock,
  Ellipsis,
  History,
  Link2,
  X,
  FileText,
  ArrowLeft,
  ExternalLink,
  Forward,
  MessageSquareOff,
  MessageSquareText,
  NotebookPen,
  Phone,
  RotateCcw,
} from 'lucide-react';
import { toast } from 'sonner';
import { Alert, AlertDescription, AlertTitle } from './ui/alert';
import {
  DropdownMenu,
  DropdownMenuCheckboxItem,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
} from './ui/dropdown-menu';
import { Badge } from './ui/badge';
import { Button } from './ui/button';
import { InputGroup, InputGroupAddon, InputGroupInput } from './ui/input-group';
import { Separator } from './ui/separator';
import { Sheet, SheetClose, SheetContent, SheetHeader, SheetTitle, SheetTrigger } from './ui/sheet';
import { Spinner } from './ui/spinner';
import { Textarea } from './ui/textarea';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from './ui/dialog';
import { NativeSelect, NativeSelectOption } from './ui/native-select';
import { api, fetcher, type Me, type Chat, type Message, type Activity } from '@/lib/api';
import { cn } from '@/lib/utils';
import { canSaveToRecord, recordBody, recordCategories } from '@/lib/record-file';
import { dayInZone, inZone, whatsAppPhone } from '@/lib/format';
import { hospitalOrigin } from '@/lib/hospital-links';
import { AddWhatsappToRecord } from './add-whatsapp-to-record';
import { agentNotice } from '@/lib/agent-notice';
import { ConfirmAction } from './confirm-action';
import { ReminderConsent } from './appointment-reminders';
import { PatientAppointments } from './patient-appointments';
import { PatientLink } from './hospital-connection';
import { PatientClinical } from './patient-clinical';
import { ConversationMacros } from './inbox-productivity';
import { AssignmentControl, managesTeam } from './team-workspace';
import { WorkflowControls, CustomerCrm, SavedReplies } from './conversation-workspace';
import {
  labels,
  time,
  dayLabel,
  notSent,
  PersonAvatar,
  StatusBadge,
  ErrorBox,
  ActivityTimeline,
} from './workspace-shared';
import { FormDialog } from './form-dialog';
import { EventCard, type Event, type Feed } from './activity-workspace';
/** Tracks a CSS media query; reads the real value on the first client render. */
function useMediaQuery(query: string) {
  return useSyncExternalStore(
    (notify) => {
      const list = window.matchMedia(query);
      list.addEventListener('change', notify);
      return () => list.removeEventListener('change', notify);
    },
    () => window.matchMedia(query).matches,
    () => false,
  );
}
/**
 * docs/agent-trail.md S1: what happened in this conversation, newest first. Closed by default; open, it asks the
 * server for this conversation only (never the contact: that mixes numbers) and polls only on page 1.
 * Ola 37 (R37-1): it opens as a side sheet from the conversation bar, so the thread keeps its height.
 */
/** The SWR key of the trail: null while closed, so a closed trail reads nothing. */
export const trailKey = (open: boolean, conversationId: string, page: number) =>
  open ? `/activity-feed?${new URLSearchParams({ conversationId, page: String(page) })}` : null;
/** M-d: what the trail's live region says. */
export const trailAnnouncement = (open: boolean) => (open ? 'Rastro del agente abierto.' : '');
export function AgentTrail({
  conversationId,
  zone,
  modal = true,
}: {
  conversationId: string;
  zone: string;
  /** Revisión I-A: not modal only where it sits over the context column (≥1280 px), never over the composer. */
  modal?: boolean;
}) {
  const [open, setOpen] = useState(false);
  // RB-3: a modal sheet covers the thread, so «Ver mensaje» closes it and jumps once it has closed.
  const jumping = useRef<string | null>(null);
  const onMessage = (id: string) => {
    if (!modal) return showMessage(id);
    jumping.current = id;
    setOpen(false);
  };
  // Tercera revisión M-4: crossing 1280 px with the trail open closes it, so a sheet that turns modal
  // never takes the focus from the composer mid-word.
  useEffect(() => setOpen(false), [modal]);
  // Revisión M-d: opening is announced; focus stays where the person was when it is not modal.
  const keepFocus = (e: globalThis.Event) => {
    if (!modal) e.preventDefault();
  };
  return (
    // AT-7: from 1280 px the team reads the trail and answers the patient at once; it sits over the
    // context column (320 px) and leaves the thread and «Enviar» usable. Below, it is modal, as before.
    <Sheet modal={modal} open={open} onOpenChange={setOpen}>
      <span role="status" aria-live="polite" className="sr-only">
        {trailAnnouncement(open)}
      </span>
      <SheetTrigger asChild>
        <Button variant="ghost" size="icon-sm" title="Qué hizo el agente aquí">
          <History />
          <span className="sr-only">Qué hizo el agente aquí</span>
        </Button>
      </SheetTrigger>
      <SheetContent
        aria-describedby={undefined}
        className="gap-0 shadow-xl sm:max-w-xs"
        // Not modal: focus stays where the person was and writing elsewhere does not close it.
        onOpenAutoFocus={keepFocus}
        onInteractOutside={keepFocus}
        // Revisión M-c: closing (Escape) while writing in the composer leaves the focus there.
        onCloseAutoFocus={(e) => {
          if (jumping.current) {
            e.preventDefault();
            showMessage(jumping.current);
            jumping.current = null;
            return;
          }
          if (!modal && document.activeElement && document.activeElement !== document.body)
            e.preventDefault();
        }}
      >
        <SheetHeader>
          <SheetTitle>Qué hizo el agente aquí</SheetTitle>
        </SheetHeader>
        <div className="min-h-0 flex-1 overflow-y-auto px-4 pb-4">
          <TrailSteps conversationId={conversationId} zone={zone} onMessage={onMessage} />
        </div>
      </SheetContent>
    </Sheet>
  );
}
/** The trail's steps; mounted only while its sheet is open, so a closed trail reads nothing. */
export function TrailSteps({
  conversationId,
  zone,
  onMessage,
}: {
  conversationId: string;
  zone: string;
  onMessage?: (id: string) => void;
}) {
  const [page, setPage] = useState(1);
  const { data, error, isValidating, mutate } = useSWR<Feed>(
    trailKey(true, conversationId, page),
    fetcher,
    { refreshInterval: page === 1 ? 10000 : 0, revalidateOnFocus: page === 1 },
  );
  // One heading per day, as in /?view=activity: a step from twelve days ago must not read as today's.
  const days = new Map<string, Event[]>();
  for (const event of data?.items ?? [])
    days.set(dayInZone(event.createdAt, zone), [
      ...(days.get(dayInZone(event.createdAt, zone)) ?? []),
      event,
    ]);
  return (
    <div className="flex flex-col gap-2">
      {error && (
        <Alert variant="destructive">
          <AlertDescription className="flex flex-wrap items-center gap-2">
            No se pudo cargar lo que hizo el agente.
            <Button variant="outline" size="sm" onClick={() => mutate()}>
              Reintentar
            </Button>
          </AlertDescription>
        </Alert>
      )}
      {!error && !data && <Spinner />}
      {data?.items.length === 0 && (
        <p className="text-sm text-muted-foreground">
          El agente no hizo nada en esta conversación.
        </p>
      )}
      {[...days.entries()].map(([day, events]) => (
        <section className="flex flex-col gap-2" key={day} aria-label={`Pasos del ${day}`}>
          <h4 className="text-xs font-medium text-muted-foreground first-letter:uppercase">
            {new Date(day + 'T12:00:00Z').toLocaleDateString('es-SV', {
              timeZone: 'UTC',
              weekday: 'long',
              day: 'numeric',
              month: 'long',
              year: 'numeric',
            })}
          </h4>
          {events.map((event) => (
            <EventCard key={event.id} event={event} zone={zone} onMessage={onMessage} />
          ))}
        </section>
      ))}
      {data && data.total > data.pageSize && (
        <nav className="flex items-center justify-center gap-3" aria-label="Páginas del rastro">
          <Button
            variant="outline"
            size="sm"
            disabled={page <= 1 || isValidating}
            onClick={() => setPage(page - 1)}
          >
            Anterior
          </Button>
          <span className="text-xs text-muted-foreground">
            Página {page} de {Math.ceil(data.total / data.pageSize)}
          </span>
          <Button
            variant="outline"
            size="sm"
            disabled={page * data.pageSize >= data.total || isValidating}
            onClick={() => setPage(page + 1)}
          >
            Siguiente
          </Button>
        </nav>
      )}
    </div>
  );
}
/** RB-3: the id of a message's bubble in the thread, what «Ver mensaje» leads to. */
export const messageAnchor = (id: string) => 'mensaje-' + id;
/** RB-3: with reduced motion the thread jumps instead of scrolling smoothly. */
export const jumpBehavior = (reduced: boolean): ScrollBehavior => (reduced ? 'auto' : 'smooth');
/** RB-3: brings a bubble into view, gives it the focus and highlights it for 2 s; says so when it is not in the thread. */
// Nit: a second «Ver mensaje» cancels the first highlight instead of letting its timer cut the new one short.
let highlighted: { el: HTMLElement; timer: ReturnType<typeof setTimeout> } | undefined;
export function showMessage(id: string) {
  const el = document.getElementById(messageAnchor(id));
  if (!el) {
    toast.info('Ese mensaje no está entre los que se muestran en el hilo.');
    return;
  }
  el.scrollIntoView({
    block: 'center',
    behavior: jumpBehavior(matchMedia('(prefers-reduced-motion: reduce)').matches),
  });
  el.focus({ preventScroll: true });
  if (highlighted) {
    clearTimeout(highlighted.timer);
    delete highlighted.el.dataset.highlight;
  }
  el.dataset.highlight = '';
  highlighted = { el, timer: setTimeout(() => delete el.dataset.highlight, 2000) };
}
/** R37-2: a draft is emptied only once its message went out; anything else keeps it to send again. */
export const draftAfterSend = (body: string, status: string) => (status === 'sent' ? '' : body);
/**
 * R37-2 (revisión I-2): a failed text is offered again only while it is the team's last message, and once:
 * an old failure under newer replies, or one already retried, must not send the patient the same text twice.
 */
export function retryTarget(messages: Message[], used: Set<string>) {
  const last = messages.filter((m) => m.sender === 'human').at(-1);
  return last && last.status === 'failed' && last.type === 'text' && last.body && !used.has(last.id)
    ? last.id
    : null;
}
/** Segunda revisión M-a: one key per failed message, so two tabs or a retry in flight send it once. */
export const retryKey = (id: string) => 'retry:' + id;
/** M-e: the team's failed texts a message that just went out with the same text settles. */
export const settledBy = (messages: Message[], body: string) =>
  messages
    .filter((m) => m.sender === 'human' && m.status === 'failed' && m.body.trim() === body.trim())
    .map((m) => m.id);
/** A retry that went out empties the draft that still held the same text, so «Enviar» cannot send it again. */
export const draftAfterRetry = (draft: string, body: string, status: string) =>
  status === 'sent' && draft.trim() === body.trim() ? '' : draft;
/** R37-9: ⌘+Enter or Ctrl+Enter sends; Enter alone is a new line. */
export const sendsOnKey = (e: { key: string; metaKey: boolean; ctrlKey: boolean }) =>
  e.key === 'Enter' && (e.metaKey || e.ctrlKey);
export function ChatPanel({
  chat,
  me,
  onClose,
  refresh,
}: {
  chat: Chat;
  me: Me;
  onClose: () => void;
  refresh: () => void;
}) {
  const c = chat.conversation;
  const canReply = managesTeam(me) || !c.assignedTo || c.assignedTo === me.subject;
  const {
    data: messages,
    error,
    mutate,
  } = useSWR<Message[]>(`/conversations/${c.id}/messages`, fetcher, { refreshInterval: 4000 });
  // D2-6: Hospital's origin, to hand the contact's WhatsApp over to «Editar datos» (a POST, never a URL).
  const { data: hospitalConnection } = useSWR<{ hospitalUrl?: string }>('/hospital/connection', fetcher);
  const hospital = hospitalOrigin(hospitalConnection?.hospitalUrl);
  const { data: activities, mutate: refreshActivities } = useSWR<Activity[]>(
    `/activities?contactId=${chat.contact.id}`,
    fetcher,
    { refreshInterval: 8000 },
  );
  const [body, setBody] = useState('');
  const [busy, setBusy] = useState(false);
  const [note, setNote] = useState(false);
  const [patient, setPatient] = useState(false);
  const [details, setDetails] = useState(false);
  // R37-1: saved replies wait behind a toggle of the composer.
  const [replies, setReplies] = useState(false);
  // Revisión I-2: the failed messages already retried from their bubble.
  const [retried, setRetried] = useState<Set<string>>(new Set());
  // Revisión M-6: the handoff reason, clamped to a line, unfolds by keyboard or touch.
  const [whyOpen, setWhyOpen] = useState(false);
  // RXE-C: the patient's file a clinician is filing in the Hospital record.
  const [record, setRecord] = useState<Message | null>(null);
  // A chosen file waits for the person to confirm whom it goes to.
  // One key per chosen file: retrying after a lost answer never sends it twice.
  const [file, setFile] = useState<{ file: File; key: string } | null>(null);
  const notice = agentNotice({
    status: c.status,
    agentEnabled: me.tenant.agentEnabled,
    agentBlock: chat.agentBlock,
    role: me.role,
  });
  // MR-48/49: what the server would refuse, said before anyone types or confirms.
  const blocked = chat.sendBlock;
  const blockId = useId();
  const draft = useRef<HTMLTextAreaElement>(null);
  /** MR-59: a saved reply goes where the cursor is; what was written stays. */
  function insert(text: string) {
    const el = draft.current;
    const start = el?.selectionStart ?? body.length;
    const end = el?.selectionEnd ?? body.length;
    setBody(body.slice(0, start) + text + body.slice(end));
    requestAnimationFrame(() => {
      el?.focus();
      el?.setSelectionRange(start + text.length, start + text.length);
    });
  }
  // Wide screens keep the patient context as a third column; narrower ones open it on demand.
  const wide = useMediaQuery('(min-width: 1280px)');
  const [findMessages, setFindMessages] = useState(false);
  const [messageSearch, setMessageSearch] = useState('');
  const [onlyFiles, setOnlyFiles] = useState(false);
  const visibleMessages = messages?.filter(
    (m) =>
      (!onlyFiles || !!m.mediaId) &&
      (!findMessages ||
        (m.body + ' ' + (m.type === 'template' ? '' : (m.mediaName ?? '')))
          .toLocaleLowerCase('es')
          .includes(messageSearch.toLocaleLowerCase('es'))),
  );
  const bottom = useRef<HTMLDivElement>(null);
  // Follow new messages only while the person is at the end; reading further up stays put (MR-26).
  const following = useRef(true);
  const follow = (e: UIEvent<HTMLElement>) => {
    const el = e.currentTarget;
    following.current = el.scrollHeight - el.scrollTop - el.clientHeight <= 80;
  };
  useEffect(() => {
    if (following.current) bottom.current?.scrollIntoView({ block: 'nearest' });
  }, [messages?.length, c.id]);
  useEffect(() => setBody(''), [c.id]);
  const lastRead = useRef('');
  const newest = messages?.reduce<Message | undefined>(
    (latest, m) => (!latest || m.receivedAt > latest.receivedAt ? m : latest),
    undefined,
  );
  useEffect(() => {
    if (!newest || lastRead.current === newest.id || document.visibilityState !== 'visible') return;
    lastRead.current = newest.id;
    api(`/conversations/${c.id}/read`, 'POST', { throughMessageId: newest.id })
      .then(refresh)
      .catch(() => {
        lastRead.current = '';
      });
  }, [c.id, newest?.id]);
  const changed = () => {
    refresh();
    refreshActivities();
  };
  async function action(status: string, assignedTo?: string) {
    try {
      await api(`/conversations/${c.id}`, 'PATCH', {
        status,
        assignedTo: assignedTo ?? null,
        expectedRevision: c.revision,
      });
      changed();
      toast.success('Atención actualizada');
    } catch (e) {
      toast.error((e as Error).message);
    }
  }
  /** R37-3/R37-8: the same PATCH /workflow as «Gestión de la conversación». */
  async function workflow(values: Record<string, unknown>, done: string) {
    try {
      await api(`/conversations/${c.id}/workflow`, 'PATCH', {
        ...values,
        expectedRevision: c.revision,
      });
      toast.success(done);
    } catch (e) {
      toast.error((e as Error).message);
    } finally {
      changed();
    }
  }
  const resolve = () =>
    workflow({ state: 'resolved', snoozedUntil: null }, 'Conversación resuelta');
  /** Sends a text; a new idempotency key each time, so a retry is a new attempt. Returns the outcome. */
  async function post(text: string, key?: string) {
    setBusy(true);
    try {
      const sent = await api<Message>(
        `/conversations/${c.id}/messages`,
        'POST',
        { body: text },
        key,
      );
      // M-e: what went out stops offering a retry now, not at the next refresh.
      if (sent.status === 'sent' && messages)
        setRetried((previous) => new Set([...previous, ...settledBy(messages, text)]));
      mutate();
      refresh();
      if (sent.status !== 'sent') toast.error(notSent(sent.status));
      return sent.status;
    } catch (e) {
      toast.error((e as Error).message);
    } finally {
      setBusy(false);
    }
  }
  const cannotSend = busy || !canReply || !!blocked;
  const retryId = messages ? retryTarget(messages, retried) : null;
  async function retry(m: Message) {
    // A thrown error (401, 409, network) leaves the button: only an answer marks it used.
    const status = await post(m.body, retryKey(m.id));
    if (!status) return;
    setRetried((previous) => new Set(previous).add(m.id));
    setBody((current) => draftAfterRetry(current, m.body, status));
  }
  async function send(e: FormEvent) {
    e.preventDefault();
    if (!body.trim() || cannotSend) return;
    const status = await post(body);
    if (status) setBody((current) => draftAfterSend(current, status));
  }
  async function sendFile() {
    if (!file) return;
    const form = new FormData();
    form.append('file', file.file);
    setBusy(true);
    try {
      const sent = await api<Message>(`/conversations/${c.id}/media`, 'POST', form, file.key);
      setFile(null);
      mutate();
      refresh();
      if (sent.status === 'sent') toast.success('Archivo enviado');
      else toast.error(notSent(sent.status));
    } catch (err) {
      toast.error((err as Error).message);
    } finally {
      setBusy(false);
    }
  }
  const context = (
    <div className="flex flex-col gap-6">
      <div className="flex flex-col items-center gap-2 text-center">
        <PersonAvatar name={chat.contact.name} large />
        <h3 className="font-semibold">{chat.contact.name}</h3>
        <p className="text-sm text-muted-foreground">{whatsAppPhone(chat.contact.phone)}</p>
        {chat.contact.tags && <Badge variant="secondary">{chat.contact.tags}</Badge>}
      </div>
      <Separator />
      <div className="flex flex-col gap-2">
        <div className="flex items-center justify-between gap-2">
          <h4 className="text-sm font-medium">Expediente del hospital</h4>
          <Link2 className="size-4 text-muted-foreground" />
        </div>
        <p className="text-sm text-muted-foreground">
          {chat.contact.patientId
            ? 'Paciente vinculado. El teléfono se verifica en cada consulta.'
            : 'Vincule el expediente para consultar agenda y recetas.'}
        </p>
        <Button variant="outline" size="sm" className="w-full" onClick={() => setPatient(true)}>
          {chat.contact.patientId ? 'Ver paciente vinculado' : 'Vincular paciente'}
        </Button>
        {hospital && chat.contact.patientId && chat.contact.phone && (
          <AddWhatsappToRecord
            hospital={hospital}
            patientId={chat.contact.patientId}
            phone={chat.contact.phone}
          />
        )}
      </div>
      <WorkflowControls chat={chat} onChange={changed} />
      <PatientAppointments contact={chat.contact} me={me} />
      <ReminderConsent contactId={chat.contact.id} />
      <CustomerCrm chat={chat} onChange={changed} />
      <div className="flex flex-col gap-2">
        <div className="flex items-center justify-between gap-2">
          <h4 className="text-sm font-medium">Historial del cliente</h4>
          <Button
            variant="ghost"
            size="icon-sm"
            aria-label="Agregar nota"
            onClick={() => setNote(true)}
          >
            <Plus />
          </Button>
        </div>
        <ActivityTimeline
          items={activities?.slice(0, 16)}
          proposal="Propuesta de agenda registrada"
          zone={me.tenant.timeZone}
        />
      </div>
    </div>
  );
  const resolved = c.state === 'resolved';
  return (
    <>
      <section data-chat-open className="flex min-w-0 flex-1 flex-col overflow-hidden">
        <div className="flex items-center gap-2 border-b p-3 sm:gap-3">
          <Button
            variant="ghost"
            size="icon-sm"
            className="lg:hidden"
            onClick={onClose}
            aria-label="Volver a conversaciones"
          >
            <ArrowLeft />
          </Button>
          {/* R37-13: on a phone the name takes the avatar's room. */}
          <span className="hidden sm:contents">
            <PersonAvatar name={chat.contact.name} />
          </span>
          <div className="flex min-w-0 flex-col gap-0.5">
            <h2 className="truncate text-sm font-semibold">{chat.contact.name}</h2>
            {/* MR-56: who attends stays visible on a phone too. */}
            <div className="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-0.5">
              <small className="text-xs whitespace-nowrap text-muted-foreground">
                {whatsAppPhone(chat.contact.phone)}
              </small>
              <StatusBadge value={notice.badge} />
            </div>
          </div>
          <div className="ml-auto flex shrink-0 items-center gap-1">
            {!resolved && (
              // Revisión: icon below 1440 px so the contact's name is read whole beside it.
              <Button
                variant="outline"
                size="sm"
                className="hidden sm:inline-flex"
                title="Resolver"
                onClick={resolve}
              >
                <CircleCheck />
                <span className="sr-only min-[1440px]:not-sr-only">Resolver</span>
              </Button>
            )}
            <Button
              variant={findMessages ? 'secondary' : 'ghost'}
              size="icon-sm"
              className="hidden sm:inline-flex"
              aria-label="Buscar mensajes"
              aria-pressed={findMessages}
              onClick={() => setFindMessages(!findMessages)}
            >
              <Search />
            </Button>
            <Button
              variant={onlyFiles ? 'secondary' : 'ghost'}
              size="icon-sm"
              className="hidden sm:inline-flex"
              aria-label="Mostrar archivos"
              aria-pressed={onlyFiles}
              onClick={() => setOnlyFiles(!onlyFiles)}
            >
              <Paperclip />
            </Button>
            {/* R37-13: on a phone search, files and resolve wait behind «…», so the name is read whole. */}
            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <Button
                  variant="ghost"
                  size="icon-sm"
                  className="sm:hidden"
                  aria-label="Más opciones"
                >
                  <Ellipsis />
                </Button>
              </DropdownMenuTrigger>
              <DropdownMenuContent align="end">
                <DropdownMenuCheckboxItem checked={findMessages} onCheckedChange={setFindMessages}>
                  Buscar mensajes
                </DropdownMenuCheckboxItem>
                <DropdownMenuCheckboxItem checked={onlyFiles} onCheckedChange={setOnlyFiles}>
                  Mostrar archivos
                </DropdownMenuCheckboxItem>
                {!resolved && (
                  <DropdownMenuItem inset onSelect={resolve}>
                    Resolver
                  </DropdownMenuItem>
                )}
              </DropdownMenuContent>
            </DropdownMenu>
            {/* MR-58: from 1280 px the patient context is the third column, always in view. */}
            {!wide && (
              <Button
                variant="ghost"
                size="icon-sm"
                aria-label="Ver información del paciente"
                onClick={() => setDetails(!details)}
              >
                <UserRound />
              </Button>
            )}
          </div>
        </div>
        {/* A phone scrolls the bar and the thread as one; the reply box stays below. */}
        <div
          className="flex min-h-0 flex-1 flex-col overflow-y-auto md:overflow-hidden"
          onScroll={follow}
        >
          {chat.handoff && (
            <div className="flex shrink-0 items-start gap-2 border-b px-3 py-2 text-xs">
              <Badge variant="warning" className="shrink-0">
                <Forward />
                Transferida<span className="sr-only"> por el agente</span>
              </Badge>
              <button
                type="button"
                aria-expanded={whyOpen}
                className={cn(
                  'min-w-0 cursor-pointer rounded-sm text-left text-muted-foreground outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50',
                  !whyOpen && 'line-clamp-2 lg:line-clamp-1',
                )}
                title={whyOpen ? undefined : 'Ver el motivo completo'}
                onClick={() => setWhyOpen(!whyOpen)}
              >
                {/* Its own element: the reason reads (and is found) whole, apart from the hour. */}
                <span>{chat.handoff.reason}</span> ·{' '}
                <time dateTime={chat.handoff.at}>
                  {inZone(chat.handoff.at, me.tenant.timeZone, {
                    day: 'numeric',
                    month: 'short',
                    hour: '2-digit',
                    minute: '2-digit',
                  })}
                </time>
              </button>
            </div>
          )}
          {/* R37-1: who answers, who attends and what to do, in one bar above the thread. */}
          <div className="flex shrink-0 flex-wrap items-center gap-x-2 gap-y-1 border-b px-3 py-2">
            <AssignmentControl conversation={c} me={me} onChange={changed} />
            <p className="flex min-w-0 flex-1 basis-32 items-center gap-1.5 text-xs text-muted-foreground">
              <Sparkles className="size-3.5 shrink-0" />
              <span>{notice.text}</span>
            </p>
            <div className="flex items-center gap-1">
              <ConfirmAction
                ask={c.status !== 'agent'}
                title="¿Activar el agente en esta conversación?"
                description="La conversación quedará sin responsable y el agente responderá los próximos mensajes del paciente por WhatsApp. Su equipo puede retomarla en cualquier momento."
                action="Activar agente"
                onConfirm={() =>
                  action(
                    c.status === 'agent' ? 'human' : 'agent',
                    c.status === 'agent' ? me.subject : undefined,
                  )
                }
              >
                <Button
                  variant="outline"
                  size="sm"
                  disabled={
                    (!managesTeam(me) && !!c.assignedTo && c.assignedTo !== me.subject) ||
                    !notice.canActivate
                  }
                >
                  {c.status === 'agent' ? 'Tomar conversación' : 'Activar agente'}
                </Button>
              </ConfirmAction>
              <AgentTrail conversationId={c.id} zone={me.tenant.timeZone} modal={!wide} />
              <PatientClinical
                key={`${c.id}:${c.assignedTo}:${c.status}:${chat.contact.patientId}`}
                chat={chat}
                me={me}
              />
              <ConversationMacros chat={chat} me={me} onChange={changed} />
            </div>
          </div>
          <div className="flex shrink-0 flex-col gap-2 border-b p-3 empty:hidden">
            {(findMessages || onlyFiles) && (
              <span className="text-xs text-muted-foreground">
                {visibleMessages?.length ?? 0} resultados · últimos 200 mensajes
              </span>
            )}
            {findMessages && (
              <InputGroup>
                <InputGroupInput
                  aria-label="Buscar en esta conversación"
                  placeholder="Buscar texto o nombre de archivo…"
                  value={messageSearch}
                  onChange={(e) => setMessageSearch(e.target.value)}
                />
                <InputGroupAddon>
                  <Search />
                </InputGroupAddon>
              </InputGroup>
            )}
            <ErrorBox error={error} />
          </div>
          <div
            className="message-list flex flex-col gap-3 p-4 md:min-h-0 md:flex-1 md:overflow-y-auto"
            onScroll={follow}
          >
            {(messages?.length ?? 0) >= 200 && (
              <p className="text-center text-xs text-muted-foreground" role="status">
                Se muestran los últimos 200 mensajes.
              </p>
            )}
            {visibleMessages?.length === 0 && (
              <p className="text-center text-sm text-muted-foreground">
                {onlyFiles
                  ? 'No hay archivos en los mensajes cargados.'
                  : 'No hay mensajes que coincidan.'}
              </p>
            )}
            {visibleMessages?.map((m, i) => (
              <div className="flex flex-col gap-3" key={m.id}>
                {(i === 0 ||
                  dayInZone(visibleMessages[i - 1].createdAt, me.tenant.timeZone) !==
                    dayInZone(m.createdAt, me.tenant.timeZone)) && (
                  <div className="flex items-center gap-3 text-xs text-muted-foreground">
                    <Separator className="flex-1" />
                    <span>{dayLabel(m.createdAt, me.tenant.timeZone)}</span>
                    <Separator className="flex-1" />
                  </div>
                )}
                <div
                  className={cn('flex items-end gap-2', m.sender !== 'patient' && 'justify-end')}
                >
                  {m.sender === 'patient' && <PersonAvatar name={chat.contact.name} />}
                  <div
                    id={messageAnchor(m.id)}
                    tabIndex={-1}
                    className={cn(
                      'bubble flex max-w-4/5 min-w-0 flex-col gap-1 rounded-lg border px-3 py-1.5 text-sm outline-none focus-visible:ring-2 focus-visible:ring-ring data-highlight:ring-2 data-highlight:ring-ring motion-safe:transition-shadow',
                      m.sender !== 'patient' && 'bg-muted',
                    )}
                  >
                    {/* R37-1: who and when share one line, so the thread shows more messages. */}
                    <div className="flex items-center gap-1 text-xs text-muted-foreground">
                      <span className="flex min-w-0 items-center gap-1 font-medium">
                        {m.sender === 'agent' ? (
                          <>
                            <Sparkles className="size-3" />
                            Agente de atención
                          </>
                        ) : m.sender === 'human' ? (
                          'Equipo de recepción'
                        ) : m.sender === 'system' ? (
                          'Avisos automáticos'
                        ) : (
                          chat.contact.name
                        )}
                        {/* RCT-15: a template says so; its request (MediaName) is never shown. */}
                        {m.type === 'template' && (
                          <Badge variant="outline" className="h-4 px-1 text-[10px]">
                            Plantilla
                          </Badge>
                        )}
                      </span>
                      <span className="ml-auto flex shrink-0 items-center gap-1 pl-2">
                        <time>{time(m.createdAt, me.tenant.timeZone)}</time>
                        {m.sender !== 'patient' && (
                          <span title={labels[m.status]}>
                            {m.status === 'read' ? (
                              <CheckCheck className="size-3" />
                            ) : m.status === 'sent' || m.status === 'delivered' ? (
                              <Check className="size-3" />
                            ) : (
                              labels[m.status]
                            )}
                          </span>
                        )}
                      </span>
                    </div>
                    {m.body && <p className="break-words whitespace-pre-wrap">{m.body}</p>}
                    {m.mediaId && (
                      <Button asChild variant="outline" size="sm" className="max-w-full self-start">
                        <a
                          href={`/api/crm/messages/${m.id}/media`}
                          target="_blank"
                          rel="noreferrer"
                          title={m.mediaName}
                        >
                          <Paperclip />
                          {/* R37-5: the file says its name, so «Guardar en el expediente» says what it saves. */}
                          <span className="truncate">
                            {m.type === 'audio'
                              ? 'Escuchar / descargar audio'
                              : m.mediaName || 'Abrir archivo'}
                          </span>
                          <ExternalLink />
                        </a>
                      </Button>
                    )}
                    {m.hospitalAttachmentId ? (
                      <Badge variant="secondary" className="self-start">
                        <Check /> Guardado en el expediente
                      </Badge>
                    ) : (
                      canSaveToRecord(m, chat.contact, me.role) && (
                        <Button
                          variant="outline"
                          size="sm"
                          className="self-start"
                          onClick={() => setRecord(m)}
                        >
                          <FileText /> Guardar en el expediente
                        </Button>
                      )
                    )}
                    {/* R37-2: a text that did not go out is sent again from where it is read. */}
                    {m.id === retryId && (
                      <Button
                        variant="outline"
                        size="sm"
                        className="self-start"
                        disabled={cannotSend}
                        onClick={() => retry(m)}
                      >
                        <RotateCcw /> Reintentar
                      </Button>
                    )}
                  </div>
                </div>
              </div>
            ))}
            <div ref={bottom} />
          </div>
        </div>
        <form className="flex flex-col gap-2 border-t p-3" onSubmit={send}>
          {blocked && (
            <Alert id={blockId} role="status">
              <MessageSquareOff />
              <AlertTitle>
                {blocked.code === 'window'
                  ? 'La ventana de WhatsApp está cerrada'
                  : 'No se pueden enviar mensajes'}
              </AlertTitle>
              <AlertDescription className="flex flex-col gap-2">
                <span>{blocked.reason}</span>
                {/* R37-3, amended by RCT-14: the catalogue's templates, then what else can be done. */}
                {blocked.code === 'window' && canReply && (
                  <WindowTemplates
                    conversationId={c.id}
                    onSent={() => {
                      mutate();
                      refresh();
                    }}
                  />
                )}
                {blocked.code === 'window' && (
                  <span className="flex flex-wrap gap-2">
                    <Button asChild variant="outline" size="sm">
                      <a href={'tel:' + whatsAppPhone(chat.contact.phone)}>
                        <Phone /> Llamar
                      </a>
                    </Button>
                    <Button
                      type="button"
                      variant="outline"
                      size="sm"
                      aria-label="Nota interna: ventana de WhatsApp cerrada"
                      onClick={() => setNote(true)}
                    >
                      <NotebookPen /> Nota interna
                    </Button>
                    {!resolved && (
                      <Button
                        type="button"
                        variant="outline"
                        size="sm"
                        aria-label="Posponer 1 día: ventana de WhatsApp cerrada"
                        onClick={() =>
                          workflow(
                            {
                              state: 'snoozed',
                              snoozedUntil: new Date(Date.now() + 1440 * 60000).toISOString(),
                            },
                            'Conversación pospuesta 1 día',
                          )
                        }
                      >
                        <Clock /> Posponer 1 día
                      </Button>
                    )}
                  </span>
                )}
              </AlertDescription>
            </Alert>
          )}
          {replies && <SavedReplies me={me} onInsert={insert} />}
          {file && (
            <div className="flex flex-wrap items-center gap-2 rounded-md border p-2 text-sm">
              <Paperclip className="size-4 shrink-0 text-muted-foreground" />
              <span className="min-w-0 flex-1 truncate" title={file.file.name}>
                {file.file.name}
              </span>
              <Button
                type="button"
                variant="ghost"
                size="sm"
                disabled={busy}
                onClick={() => setFile(null)}
              >
                Quitar
              </Button>
              <Button
                type="button"
                size="sm"
                className="max-w-full"
                disabled={cannotSend}
                aria-describedby={blocked ? blockId : undefined}
                onClick={sendFile}
              >
                {busy ? <Spinner /> : <Send />}
                <span className="truncate">Enviar archivo a {chat.contact.name}</span>
              </Button>
            </div>
          )}
          <Textarea
            ref={draft}
            aria-label="Mensaje al paciente"
            aria-keyshortcuts="Control+Enter Meta+Enter"
            rows={2}
            className="min-h-14"
            placeholder="Escriba un mensaje para el paciente…"
            value={body}
            onChange={(e) => setBody(e.target.value)}
            onKeyDown={(e) => {
              if (!sendsOnKey(e)) return;
              e.preventDefault();
              e.currentTarget.form?.requestSubmit();
            }}
            maxLength={4000}
            disabled={!canReply}
          />
          <div className="flex flex-wrap items-center gap-1">
            <Button
              asChild
              variant="ghost"
              size="icon-sm"
              className={cn(cannotSend && 'pointer-events-none opacity-50')}
            >
              <label title="Adjuntar archivo" aria-disabled={cannotSend}>
                <Paperclip />
                <span className="sr-only">Adjuntar archivo</span>
                <input
                  type="file"
                  accept=".pdf,.jpg,.jpeg,.png,.ogg,.mp3,.mp4"
                  className="sr-only"
                  disabled={cannotSend}
                  onChange={(e) => {
                    const chosen = e.target.files?.[0];
                    setFile(chosen ? { file: chosen, key: crypto.randomUUID() } : null);
                    e.target.value = '';
                  }}
                />
              </label>
            </Button>
            <Button
              type="button"
              variant={replies ? 'secondary' : 'ghost'}
              size="icon-sm"
              title="Respuestas guardadas"
              aria-label="Respuestas guardadas"
              aria-pressed={replies}
              onClick={() => setReplies(!replies)}
            >
              <MessageSquareText />
            </Button>
            <Button
              type="button"
              variant="ghost"
              size="icon-sm"
              title="Nota interna"
              aria-label="Nota interna"
              onClick={() => setNote(true)}
            >
              <NotebookPen />
            </Button>
            {/* On a phone the help takes its own line under the buttons. */}
            <small className="order-last min-w-0 basis-full px-1 text-xs text-muted-foreground sm:order-none sm:flex-1 sm:basis-0">
              {!canReply
                ? 'Solicite la transferencia al responsable para responder.'
                : blocked
                  ? 'Enviar no está disponible por ahora.'
                  : 'Al responder, tomará la conversación · ⌘/Ctrl+Enter envía'}
            </small>
            <Button
              type="submit"
              size="sm"
              className="ml-auto"
              disabled={cannotSend || !body.trim()}
              aria-describedby={blocked ? blockId : undefined}
            >
              {busy ? <Spinner /> : <Send />}Enviar
            </Button>
          </div>
        </form>
      </section>
      {wide ? (
        <aside className="flex w-72 shrink-0 flex-col gap-4 overflow-y-auto border-l p-4 2xl:w-80">
          <div className="text-xs font-medium text-muted-foreground">CONTEXTO DEL PACIENTE</div>
          {context}
        </aside>
      ) : (
        <Sheet open={details} onOpenChange={setDetails}>
          <SheetContent showCloseButton={false} aria-describedby={undefined} className="gap-0">
            <SheetHeader className="flex-row items-center justify-between gap-2">
              <SheetTitle>CONTEXTO DEL PACIENTE</SheetTitle>
              <SheetClose asChild>
                <Button variant="ghost" size="icon-sm" aria-label="Cerrar detalles">
                  <X />
                </Button>
              </SheetClose>
            </SheetHeader>
            <div className="min-h-0 flex-1 overflow-y-auto px-4 pb-4">{context}</div>
          </SheetContent>
        </Sheet>
      )}
      <FormDialog
        title="Nota interna"
        description="Visible para su equipo; no se envía por WhatsApp."
        open={note}
        onClose={() => setNote(false)}
        fields={[{ name: 'body', label: 'Nota de seguimiento', type: 'textarea', required: true }]}
        onSubmit={async (v) => {
          await api('/activities', 'POST', {
            ...v,
            contactId: chat.contact.id,
            conversationId: c.id,
          });
          refreshActivities();
        }}
      />
      <FormDialog
        title="Guardar en el expediente"
        description={
          <>
            {`«${record?.mediaName || 'Archivo sin nombre'}» pasa del WhatsApp del paciente a su expediente en Hospital, a su nombre. Recepción no guarda una copia.`}
            {record?.type === 'image' && (
              <img
                src={`/api/crm/messages/${record.id}/media`}
                alt={record.mediaName || 'Imagen del paciente'}
                className="mt-2 block max-h-40 rounded-md border"
              />
            )}
          </>
        }
        success={`Guardado en el expediente de ${chat.contact.name}`}
        open={!!record}
        onClose={() => setRecord(null)}
        fields={[
          {
            name: 'categoryCode',
            label: 'Categoría',
            options: recordCategories,
            value: 'prior-study',
            required: true,
          },
          { name: 'clinicalDate', label: 'Fecha clínica (opcional)', type: 'date' },
          { name: 'description', label: 'Descripción (opcional)' },
        ]}
        onSubmit={async (v) => {
          if (!record) return;
          await api(`/messages/${record.id}/hospital-attachment`, 'POST', recordBody(v));
          await mutate();
        }}
      />
      <PatientLink
        key={chat.contact.id}
        contact={chat.contact}
        open={patient}
        onClose={() => setPatient(false)}
        onChange={refresh}
      />
    </>
  );
}

export type OutreachTemplate = {
  name: string;
  purpose: string;
  status: string;
  ready: boolean;
  needsAppointment: boolean;
  preview: string;
  footer?: string;
};
export type OutreachAppointment = {
  appointmentId: string;
  startsAt: string;
  fecha: string;
  hora: string;
  status?: string;
  service?: string | null;
};
export type Outreach = {
  enabled: boolean;
  consent: boolean;
  templates: OutreachTemplate[];
  appointments: OutreachAppointment[];
  appointmentsError?: string | null;
  templatesError?: string | null;
  waiting?: boolean;
};
const metaStatus: Record<string, string> = {
  APPROVED: 'Aprobada',
  PENDING: 'Pendiente en Meta',
  IN_APPEAL: 'Pendiente en Meta',
  REJECTED: 'Rechazada en Meta',
  PAUSED: 'Pausada en Meta',
  DISABLED: 'Deshabilitada en Meta',
  NOT_FOUND: 'No existe en Meta',
};
/** What the badge says: an approved template whose shape is not the catalogue's cannot be sent, and says why. */
function templateState(t: OutreachTemplate) {
  if (t.status === 'APPROVED' && !t.ready) return 'Aprobada con otra forma: revísala en Meta';
  return metaStatus[t.status] ?? t.status;
}
/** RCT-14: the appointment a «novedad de cita» starts on: the patient's next booked one, else the next. */
export function nextAppointment(appointments: OutreachAppointment[]) {
  const sorted = [...appointments].sort((a, b) => Date.parse(a.startsAt) - Date.parse(b.startsAt));
  return sorted.find((a) => a.status === 'booked') ?? sorted[0];
}
/** One appointment in the list: date, time, its service and, when cancelled, that it is. */
export function appointmentLabel(a: OutreachAppointment) {
  return [
    a.fecha,
    a.hora,
    a.service,
    a.status === 'cancelled-by-clinic' ? 'Cancelada por el hospital' : null,
  ]
    .filter(Boolean)
    .join(' · ');
}
/** RCT-14: the text the patient will read, with the chosen appointment's date and time in place. */
export function templatePreview(template: OutreachTemplate, appointment?: OutreachAppointment) {
  return appointment
    ? template.preview.replace('{{fecha}}', appointment.fecha).replace('{{hora}}', appointment.hora)
    : template.preview;
}
/** The preview as WhatsApp shows it: *bold* in bold and the footer under the body, smaller. */
export function TemplatePreview({
  template,
  appointment,
}: {
  template: OutreachTemplate;
  appointment?: OutreachAppointment;
}) {
  const parts = templatePreview(template, appointment).split(/\*([^*\n]+)\*/);
  return (
    <div
      data-testid="template-preview"
      className="flex flex-col gap-1 rounded-md border bg-muted px-3 py-2 text-sm"
    >
      <p className="whitespace-pre-wrap">
        {parts.map((part, i) => (i % 2 ? <strong key={i}>{part}</strong> : part))}
      </p>
      {template.footer && <p className="text-xs text-muted-foreground">{template.footer}</p>}
    </div>
  );
}
/** RCT-14: with the window closed, the catalogue's templates inline. Tapping an approved one opens its literal preview
 * (action 1); «Enviar» sends it (action 2). The next appointment comes chosen. Sending does not reopen the window. */
export function WindowTemplates({
  conversationId,
  onSent,
}: {
  conversationId: string;
  onSent: () => void;
}) {
  const { data, error, mutate } = useSWR<Outreach>(
    `/conversations/${conversationId}/templates`,
    fetcher,
  );
  const [open, setOpen] = useState<OutreachTemplate | null>(null);
  const [appointmentId, setAppointmentId] = useState<string>('');
  const [key, setKey] = useState('');
  const [busy, setBusy] = useState(false);
  const why = useId();
  if (error)
    return (
      <span className="text-sm">
        No se pudieron consultar las plantillas. Recargue la conversación.
      </span>
    );
  if (!data?.enabled) return null;
  if (!data.consent)
    return (
      <span className="text-sm">
        El paciente no ha autorizado mensajes por WhatsApp: no se le puede enviar una plantilla. Su
        autorización se registra en el panel del contacto.
      </span>
    );
  if (data.templatesError) return <span className="text-sm">{data.templatesError}</span>;
  if (data.waiting)
    return (
      <span className="text-sm font-medium">
        Enviada hoy · esperando respuesta. Podrás escribirle con otra plantilla mañana o cuando
        responda.
      </span>
    );
  const appointment =
    data.appointments.find((a) => a.appointmentId === appointmentId) ??
    nextAppointment(data.appointments);
  const noAppointment =
    data.appointmentsError ?? 'El paciente no tiene una cita próxima en Hospital.';
  function choose(template: OutreachTemplate) {
    setOpen(template);
    setAppointmentId(nextAppointment(data?.appointments ?? [])?.appointmentId ?? '');
    setKey(crypto.randomUUID()); // one key per confirmation: a repeated «Enviar» is the same send
  }
  function pick(id: string) {
    setAppointmentId(id);
    setKey(crypto.randomUUID()); // another appointment is another message: never the key of an attempt with the first one
  }
  async function send() {
    if (!open) return;
    setBusy(true);
    try {
      const sent = await api<Message>(
        `/conversations/${conversationId}/templates`,
        'POST',
        {
          name: open.name,
          appointmentId: open.needsAppointment ? appointment?.appointmentId : null,
        },
        key,
      );
      setOpen(null);
      onSent();
      if (sent.status === 'sent') toast.success('Plantilla enviada');
      else toast.error(notSent(sent.status));
    } catch (e) {
      toast.error((e as Error).message);
    } finally {
      setBusy(false);
      void mutate(); // Meta's state and «sent today» as they are now, after a send or a refusal
    }
  }
  const missing = data.templates.some((t) => t.needsAppointment) && data.appointments.length === 0;
  return (
    <>
      <span className="flex flex-col gap-1">
        <span className="text-sm font-medium">Escribirle con una plantilla aprobada</span>
        <span className="flex flex-wrap gap-2">
          {data.templates.map((t) => {
            const lacking = t.needsAppointment && data.appointments.length === 0;
            const usable = t.ready && !lacking;
            return (
              <Button
                key={t.name}
                type="button"
                variant="outline"
                size="sm"
                aria-disabled={!usable}
                aria-describedby={lacking ? why : undefined}
                className={cn(!usable && 'opacity-60')}
                onClick={() => usable && choose(t)}
              >
                <MessageSquareText />
                {t.purpose}
                <Badge variant={t.ready ? 'secondary' : 'outline'} className="ml-1">
                  {templateState(t)}
                </Badge>
              </Button>
            );
          })}
        </span>
        {missing && (
          <span id={why} className="text-xs text-muted-foreground">
            {noAppointment}
          </span>
        )}
      </span>
      <Dialog open={!!open} onOpenChange={(v) => !v && setOpen(null)}>
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Enviar «{open?.purpose}»</DialogTitle>
            <DialogDescription>
              El paciente recibirá exactamente este mensaje. La ventana seguirá cerrada hasta que
              responda.
            </DialogDescription>
          </DialogHeader>
          {open?.needsAppointment && (
            <label className="flex flex-col gap-1 text-sm">
              Cita
              <NativeSelect
                value={appointment?.appointmentId ?? ''}
                onChange={(e) => pick(e.target.value)}
              >
                {data.appointments.map((a) => (
                  <NativeSelectOption key={a.appointmentId} value={a.appointmentId}>
                    {appointmentLabel(a)}
                  </NativeSelectOption>
                ))}
              </NativeSelect>
            </label>
          )}
          {open && (
            <TemplatePreview
              template={open}
              appointment={open.needsAppointment ? appointment : undefined}
            />
          )}
          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => setOpen(null)}>
              Cancelar
            </Button>
            <Button type="button" disabled={busy} onClick={send}>
              {busy ? <Spinner /> : <Send />} Enviar
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
    </>
  );
}
