'use client';
import { useState, useRef } from 'react';
import useSWR from 'swr';
import {
  ArrowUpRight,
  CalendarDays,
  CheckCheck,
  Plus,
  ChevronLeft,
  ChevronRight,
  Stethoscope,
} from 'lucide-react';
import { toast } from 'sonner';
import { Badge } from './ui/badge';
import { Button } from './ui/button';
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from './ui/card';
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from './ui/dialog';
import { Field as UiField, FieldDescription, FieldGroup, FieldLabel } from './ui/field';
import { Input } from './ui/input';
import { Item, ItemActions, ItemContent, ItemDescription, ItemMedia, ItemTitle } from './ui/item';
import { NativeSelect, NativeSelectOption } from './ui/native-select';
import { Spinner } from './ui/spinner';
import { api, fetcher, type Me, type Contact } from '@/lib/api';
import { dayInZone, zoneName } from '@/lib/format';
import { hospitalAppointment, hospitalOrigin, hospitalPatient } from '@/lib/hospital-links';
import { TomorrowReminders } from './appointment-reminders';
import { time, PersonAvatar, EmptyState, ErrorBox, Loading } from './workspace-shared';
import { ContactPicker } from './form-dialog';
type AgendaRow = {
  appointmentId: string;
  patientId: string;
  displayName: string;
  scheduledStart: string;
  durationMinutes: number;
  status: string;
  clinicianName: string;
  placeName: string;
  overlaps: boolean;
};
type Slot = {
  startsAt: string;
  durationMinutes: number;
  offered: boolean;
  takenBy: number;
  reason?: string | null;
};
type Availability = {
  professionals: {
    clinicianId: string;
    clinicianName: string;
    defaultDurationMinutes: number;
    days: {
      nextOpenDay?: string | null;
      slots: Slot[];
    }[];
  }[];
  /** D5 (SRV-1): Hospital's booking configuration of the service the slots were read for; null without one. */
  bookingConfiguration?: {
    configurationVersion: number;
    suggestedDurationMinutes: number | null;
    resources: unknown[];
  } | null;
};
/** D5 (SRV-10): a service of Hospital's catalogue, as the commercial read lists it. */
export type CatalogueService = {
  id: string;
  code: string;
  name: string;
  kind: string;
  version: number;
  active: boolean;
};
/**
 * SRV-3: the hours a service of `minutes` can start at. Hospital offers the first slot free; when it is shorter, the
 * doctor's next slots of the day follow it without a gap, free, each offered or reserved only for its own interval.
 */
export function serviceSlots(slots: Slot[], minutes: number) {
  const at = (s: Slot) => Date.parse(s.startsAt);
  const sorted = [...slots].sort((a, b) => at(a) - at(b));
  return sorted.filter((first, i) => {
    if (!first.offered || first.takenBy !== 0) return false;
    const end = at(first) + minutes * 60000;
    let covered = at(first) + first.durationMinutes * 60000;
    for (const next of sorted.slice(i + 1)) {
      if (covered >= end) break;
      if (
        at(next) !== covered ||
        next.takenBy !== 0 ||
        !(next.offered || next.reason === 'resource-reserved')
      )
        return false;
      covered = at(next) + next.durationMinutes * 60000;
    }
    return covered >= end;
  });
}
/** SRV-5: what the desk sends; with a service, the versions of the read that offered the slot (INV-SRV-1). */
export function appointmentBody(
  base: Record<string, unknown>,
  service: { id: string; version: number } | null,
  availability: Availability | undefined,
) {
  if (!service) return base;
  const configuration = availability?.bookingConfiguration;
  return {
    ...base,
    serviceId: service.id,
    serviceVersion: service.version,
    ...(configuration ? { configurationVersion: configuration.configurationVersion } : {}),
  };
}
/** The visit kinds Hospital publishes for a new appointment (MR-42). */
const VISIT_KINDS = [
  ['first-visit', 'Primera vez'],
  ['follow-up', 'Subsecuente'],
  ['procedure', 'Procedimiento'],
  ['results', 'Entrega de resultados'],
  ['paperwork', 'Trámite'],
  ['same-day-urgent', 'Urgencia del día'],
] as const;
/** A doctor whose printed name Hospital has not captured yet still has to be choosable. */
const doctorName = (name: string) => name.trim() || 'Profesional sin nombre';
const freeSlots = (p: Availability['professionals'][number]) =>
  p.days.flatMap((d) => d.slots).filter((s) => s.offered && s.takenBy === 0);
type LastRequest = { body: string; key: string } | null;
/** The idempotency key of an appointment request: the same body retried keeps it, a new one gets another. */
export const nextRequest = (last: LastRequest, input: unknown) => {
  const body = JSON.stringify(input);
  return last?.body === body ? last : { body, key: crypto.randomUUID() };
};
export type AppointmentRequest = {
  save: (input: unknown) => Promise<{ overlaps?: boolean }>;
  done: () => void;
};
/**
 * Owned by the view that opens the dialog (revisión M-2): closing and reopening it to retry the same
 * appointment keeps the key, as it did before the dialog was shared.
 */
export function useAppointmentRequest(): AppointmentRequest {
  const last = useRef<LastRequest>(null);
  return {
    save(input) {
      last.current = nextRequest(last.current, input);
      return api('/hospital/appointments', 'POST', input, last.current.key);
    },
    done() {
      last.current = null;
    },
  };
}
type AppointmentProps = {
  me: Me;
  day: string;
  /** SRV-7: an appointment with a service is moved over that service's slots, at its own duration. */
  modify?: {
    appointmentId: string;
    patientId: string;
    service?: { id: string; version: number; name: string } | null;
    durationMinutes?: number;
  } | null;
  patient?: { contactId: string; patientId: string };
  request: AppointmentRequest;
  onClose: () => void;
  onSaved?: () => void;
};
/**
 * «Nueva cita» / «Reprogramar cita», the one form for both, in the Agenda and in a conversation (R37-4).
 * Mounted only while open, so each opening starts clean. `patient` preselects the conversation's contact.
 */
export function AppointmentDialog(props: AppointmentProps) {
  return (
    <Dialog
      open
      onOpenChange={(v) => {
        if (!v) props.onClose();
      }}
    >
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{props.modify ? 'Reprogramar cita' : 'Nueva cita'}</DialogTitle>
          <DialogDescription>Se registrará en la agenda del hospital.</DialogDescription>
        </DialogHeader>
        <AppointmentForm {...props} />
      </DialogContent>
    </Dialog>
  );
}
/** The dialog's form, on its own so its choices can be read without opening a portal. */
export function AppointmentForm({
  me,
  day,
  modify,
  patient,
  request: appointment,
  onClose,
  onSaved,
}: AppointmentProps) {
  // The dialog picks its own day; the agenda behind it stays on the one being viewed (MR-27).
  const [dialogDay, setDialogDay] = useState(day);
  const [doctor, setDoctor] = useState('');
  const [contactId, setContactId] = useState(patient?.contactId ?? '');
  const [slotStart, setSlotStart] = useState('');
  // What the team picked; null until they touch the select, so the suggestion only preselects.
  const [visitKind, setVisitKind] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  // SRV-10: optional; chosen, the hours are the service's and its duration Hospital's suggestion (editable on the grid).
  const [serviceId, setServiceId] = useState('');
  const [duration, setDuration] = useState<number | null>(modify?.durationMinutes ?? null);
  const busy = useRef(false);
  const { data: catalogue } = useSWR<{ items: CatalogueService[] }>(
    modify ? null : '/commercial/services?q=&page=1',
    fetcher,
    { shouldRetryOnError: false },
  );
  const chosen = modify?.service
    ? { id: modify.service.id, version: modify.service.version, name: modify.service.name }
    : (catalogue?.items.find((s) => s.id === serviceId) ?? null);
  const {
    data: availability,
    error: availabilityError,
    isLoading: availabilityLoading,
  } = useSWR<Availability>(
    `/hospital/availability?date=${dialogDay}` +
      (chosen
        ? `&serviceId=${chosen.id}&serviceVersion=${chosen.version}` +
          (duration ? `&durationMinutes=${duration}` : '')
        : ''),
    fetcher,
    { shouldRetryOnError: false },
  );
  const suggestedMinutes = availability?.bookingConfiguration?.suggestedDurationMinutes ?? null;
  const minutes = chosen ? (duration ?? suggestedMinutes) : null;
  // First visit or follow-up by whether the patient came to an earlier appointment in Hospital (MR-43); the team may choose another kind.
  const { data: suggested } = useSWR<{ visitKind: string }>(
    !modify && contactId
      ? `/hospital/contacts/${contactId}/visit-kind` +
          (slotStart ? `?before=${encodeURIComponent(slotStart)}` : '')
      : null,
    fetcher,
    { shouldRetryOnError: false },
  );
  const options = availability?.professionals.find((p) => p.clinicianId === doctor);
  const slots = !options
    ? []
    : minutes
      ? options.days
          .flatMap((d) => serviceSlots(d.slots, minutes))
          .map((s) => ({ ...s, durationMinutes: minutes }))
      : freeSlots(options);
  // A day nobody attends (a Sunday) used to look like a broken form: every doctor listed, no hour to pick.
  const closedDay =
    !!availability?.professionals.length &&
    !availability.professionals.some((p) => freeSlots(p).length);
  const nextOpenDay = closedDay
    ? availability?.professionals
        .flatMap((p) => p.days.map((d) => d.nextOpenDay))
        .filter((d): d is string => !!d)
        .sort()[0]
    : undefined;
  return (
    <form
      onSubmit={async (e) => {
        e.preventDefault();
        const f = new FormData(e.currentTarget);
        const slot = slots.find((s) => s.startsAt === f.get('startsAt'));
        if (!slot || busy.current) return;
        busy.current = true;
        setSaving(true);
        try {
          const result = await appointment.save(
            appointmentBody(
              {
                action: modify ? 'reschedule' : 'create',
                appointmentId: modify?.appointmentId,
                contactId: f.get('contactId'),
                doctorId: doctor,
                startsAt: slot.startsAt,
                durationMinutes: slot.durationMinutes,
                visitKind: modify ? undefined : f.get('visitKind') || undefined,
              },
              chosen,
              modify ? undefined : availability,
            ),
          );
          toast[result.overlaps ? 'warning' : 'success'](
            result.overlaps
              ? 'Cita registrada con solapamiento: verifica la agenda.'
              : 'Agenda actualizada',
          );
          appointment.done();
          onSaved?.();
          onClose();
        } catch (err) {
          toast.error((err as Error).message);
        } finally {
          busy.current = false;
          setSaving(false);
        }
      }}
    >
      <FieldGroup>
        <UiField>
          <FieldLabel htmlFor="appointment-contact">Paciente vinculado</FieldLabel>
          <ContactPicker
            id="appointment-contact"
            label="Paciente vinculado"
            patientId={modify?.patientId ?? patient?.patientId}
            contactId={patient?.contactId}
            linkedOnly
            empty="Selecciona un paciente"
            required
            onChange={setContactId}
          />
          <FieldDescription>
            Si no aparece, vincúlalo desde{' '}
            <a className="underline underline-offset-4" href="/?view=contacts">
              Contactos
            </a>{' '}
            → Vincular paciente.
          </FieldDescription>
        </UiField>
        {!modify && !!catalogue?.items.some((s) => s.active) && (
          <UiField>
            <FieldLabel htmlFor="appointment-service">Servicio</FieldLabel>
            <NativeSelect
              id="appointment-service"
              value={serviceId}
              onChange={(e) => {
                setServiceId(e.target.value);
                setDuration(null);
              }}
            >
              <NativeSelectOption value="">Sin servicio</NativeSelectOption>
              {catalogue.items
                .filter((s) => s.active)
                .map((s) => (
                  <NativeSelectOption key={s.id} value={s.id}>
                    {s.name}
                  </NativeSelectOption>
                ))}
            </NativeSelect>
            <FieldDescription>
              Opcional. Con servicio, los horarios y la duración son los que Hospital da para ese
              servicio.
            </FieldDescription>
          </UiField>
        )}
        {chosen && (
          <UiField>
            <FieldLabel htmlFor="appointment-duration">Duración (minutos)</FieldLabel>
            <Input
              id="appointment-duration"
              type="number"
              min={5}
              max={240}
              step={5}
              value={minutes ?? ''}
              onChange={(e) => {
                const value = Number(e.target.value);
                setDuration(value >= 5 && value <= 240 && value % 5 === 0 ? value : null);
              }}
            />
            {!!availability?.bookingConfiguration?.resources.length && (
              <Badge variant="secondary" className="self-start">
                Reserva sillón
              </Badge>
            )}
          </UiField>
        )}
        <UiField>
          <FieldLabel htmlFor="appointment-date">Fecha</FieldLabel>
          <Input
            id="appointment-date"
            type="date"
            value={dialogDay}
            onChange={(e) => setDialogDay(e.target.value)}
            required
          />
        </UiField>
        <ErrorBox error={availabilityError} />
        {availabilityLoading && (
          <p className="flex items-center gap-2 text-sm text-muted-foreground">
            <Spinner /> Consultando horarios del hospital…
          </p>
        )}
        {availability && !availability.professionals.length && (
          <p className="text-sm text-muted-foreground">
            No hay doctores con horario ese día. Elige otra fecha o pide al administrador que cargue
            los horarios en Hospital.
          </p>
        )}
        {closedDay && (
          <div
            className="flex flex-col items-start gap-2 text-sm text-muted-foreground"
            role="status"
          >
            Ningún doctor tiene horario disponible en esta fecha. Elige otro día.{' '}
            {nextOpenDay && (
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={() => setDialogDay(nextOpenDay)}
              >
                Ir al próximo día con horario
              </Button>
            )}
          </div>
        )}
        <UiField>
          <FieldLabel htmlFor="appointment-doctor">Doctor</FieldLabel>
          <NativeSelect
            id="appointment-doctor"
            value={doctor}
            onChange={(e) => setDoctor(e.target.value)}
            required
          >
            <NativeSelectOption value="">Selecciona un doctor</NativeSelectOption>
            {availability?.professionals.map((p) => (
              <NativeSelectOption value={p.clinicianId} key={p.clinicianId}>
                {doctorName(p.clinicianName)}
                {freeSlots(p).length ? '' : ' · sin cupo este día'}
              </NativeSelectOption>
            ))}
          </NativeSelect>
        </UiField>
        <UiField>
          <FieldLabel htmlFor="appointment-slot">Horario disponible</FieldLabel>
          <NativeSelect
            id="appointment-slot"
            name="startsAt"
            required
            onChange={(e) => setSlotStart(e.target.value)}
          >
            <NativeSelectOption value="">Selecciona un horario</NativeSelectOption>
            {slots.map((s) => (
              <NativeSelectOption key={s.startsAt} value={s.startsAt}>
                {time(s.startsAt, me.tenant.timeZone)} · {s.durationMinutes} min
              </NativeSelectOption>
            ))}
          </NativeSelect>
          {doctor && availability && !slots.length && (
            <FieldDescription>
              No hay cupos disponibles para este doctor en la fecha seleccionada. Cambia el día o el
              doctor.
            </FieldDescription>
          )}
        </UiField>
        {!modify && (
          <UiField>
            <FieldLabel htmlFor="appointment-visit-kind">Tipo de visita</FieldLabel>
            <NativeSelect
              id="appointment-visit-kind"
              name="visitKind"
              value={visitKind ?? suggested?.visitKind ?? ''}
              onChange={(e) => setVisitKind(e.target.value)}
            >
              <NativeSelectOption value="">Según su historial en el hospital</NativeSelectOption>
              {VISIT_KINDS.map(([value, label]) => (
                <NativeSelectOption key={value} value={value}>
                  {label}
                </NativeSelectOption>
              ))}
            </NativeSelect>
            <FieldDescription>
              Primera vez si el paciente no ha llegado a ninguna cita anterior en el hospital.
            </FieldDescription>
          </UiField>
        )}
        <DialogFooter>
          <Button type="submit" disabled={!slots.length || saving}>
            Confirmar cita
          </Button>
        </DialogFooter>
      </FieldGroup>
    </form>
  );
}
/** E-7 (FM-11): Hospital's appointment states in the desk's words; «in-progress» is «En consulta», never the raw code. */
export const agendaStatusLabels: Record<string, string> = {
  booked: 'Programada',
  'cancelled-by-patient': 'Cancelada por paciente',
  'cancelled-by-clinic': 'Cancelada por hospital',
  arrived: 'Presente',
  'in-progress': 'En consulta',
  fulfilled: 'Atendida',
  'no-show': 'No asistió',
  'not-recorded': 'Sin registrar',
  'entered-in-error': 'Registrada por error',
};
type TomorrowRow = { appointmentId?: string; startsAt: string; status: string };
/** E-10: «Confirmó por WhatsApp» only for the same appointment at the same instant and still booked. A rescheduled
 *  appointment keeps its id and its old confirmed reminder (only pending ones are cancelled), so the id alone would
 *  claim a confirmation of an hour the patient never saw. */
export const confirmedByWhatsApp = (r: AgendaRow, tomorrow?: TomorrowRow[]) =>
  r.status === 'booked' &&
  (tomorrow ?? []).some(
    (t) =>
      t.status === 'confirmed' &&
      t.appointmentId === r.appointmentId &&
      Date.parse(t.startsAt) === Date.parse(r.scheduledStart),
  );
/** One appointment of the day: who, when, its state, and where to work on it (here or in Hospital). */
export function AgendaRowItem({
  row: r,
  me,
  day,
  hospital,
  confirmed,
  onModify,
  onCancel,
}: {
  row: AgendaRow;
  me: Me;
  day: string;
  hospital: string | null;
  confirmed: boolean;
  onModify: () => void;
  onCancel: () => void;
}) {
  return (
    <Item variant="outline">
      <div className="flex w-16 shrink-0 flex-col">
        <strong className="font-medium">{time(r.scheduledStart, me.tenant.timeZone)}</strong>
        <span className="text-xs text-muted-foreground">{r.durationMinutes} min</span>
      </div>
      <ItemMedia>
        <PersonAvatar name={r.displayName} />
      </ItemMedia>
      <ItemContent className="min-w-40">
        <ItemTitle>
          <h3>
            {hospital ? (
              <a
                className="underline-offset-4 hover:underline"
                href={hospitalPatient(hospital, r.patientId)}
                target="_blank"
                rel="noreferrer"
              >
                {r.displayName}
              </a>
            ) : (
              r.displayName
            )}
          </h3>
        </ItemTitle>
        <ItemDescription className="flex items-center gap-1">
          <Stethoscope className="size-3.5 shrink-0" />
          {doctorName(r.clinicianName)} · {r.placeName}
        </ItemDescription>
      </ItemContent>
      <ItemActions className="flex-wrap">
        <Badge variant="secondary">{agendaStatusLabels[r.status] ?? r.status}</Badge>
        {confirmed && (
          <Badge variant="outline">
            <CheckCheck /> Confirmó por WhatsApp
          </Badge>
        )}
        {r.overlaps && <Badge variant="destructive">Solapamiento</Badge>}
        {hospital && (
          <Button variant="ghost" size="sm" asChild>
            <a
              href={hospitalAppointment(hospital, day, r.appointmentId)}
              target="_blank"
              rel="noreferrer"
              aria-label={`Ver la cita de ${r.displayName} en Hospital`}
            >
              Ver en Hospital <ArrowUpRight />
            </a>
          </Button>
        )}
        <Button
          variant="ghost"
          size="sm"
          disabled={r.status !== 'booked' && r.status !== 'not-recorded'}
          onClick={onModify}
        >
          Reprogramar
        </Button>
        <Button
          variant="ghost"
          size="sm"
          disabled={r.status !== 'booked' && r.status !== 'not-recorded'}
          onClick={onCancel}
        >
          Cancelar
        </Button>
      </ItemActions>
    </Item>
  );
}
export function CalendarView({ search, me }: { search: string; me: Me }) {
  const today = dayInZone(new Date(), me.tenant.timeZone);
  const [day, setDay] = useState(today);
  const [create, setCreate] = useState(false);
  const [modify, setModify] = useState<AgendaRow | null>(null);
  const [cancel, setCancel] = useState<AgendaRow | null>(null);
  const [cancelReason, setCancelReason] = useState('');
  const cancelBusy = useRef(false);
  const appointment = useAppointmentRequest();
  const [savingAppointment, setSavingAppointment] = useState(false);
  const { data, error, mutate } = useSWR<{ rows: AgendaRow[] }>(
    `/hospital/agenda?date=${day}`,
    fetcher,
    { shouldRetryOnError: false },
  );
  // E-8 (K-4): each row opens the patient and the appointment in Hospital, never its home page.
  const { data: connection } = useSWR<{ hospitalUrl?: string }>('/hospital/connection', fetcher);
  const hospital = hospitalOrigin(connection?.hospitalUrl);
  // E-10: who confirmed by WhatsApp is said on the appointment's own row (the desk's roles only, A11).
  const desk = me.role === 'admin' || me.role === 'agent';
  const { data: tomorrow } = useSWR<TomorrowRow[]>(
    desk ? '/appointment-reminders/tomorrow' : null,
    fetcher,
  );
  const rows = data?.rows.filter(
    (r) =>
      r.displayName.toLowerCase().includes(search.toLowerCase()) ||
      r.clinicianName.toLowerCase().includes(search.toLowerCase()),
  );
  const notConfigured =
    error instanceof Error &&
    ((error as Error & { code?: string }).code === 'hospital.not_configured' ||
      error.message.includes('hospital.not_configured'));
  const shift = (n: number) => {
    const d = new Date(day + 'T12:00:00');
    d.setDate(d.getDate() + n);
    setDay(d.toISOString().slice(0, 10));
  };
  return (
    <>
      <Card>
        <CardHeader>
          <CardTitle className="flex flex-wrap items-center gap-2">
            <CalendarDays className="size-4" /> Agenda del hospital · {zoneName(me.tenant.timeZone)}
          </CardTitle>
          <CardDescription>Todos los doctores</CardDescription>
          <CardAction>
            <Button size="sm" disabled={!data || !!error} onClick={() => setCreate(true)}>
              <Plus />
              Nueva cita
            </Button>
          </CardAction>
        </CardHeader>
        <CardContent className="flex flex-col gap-4">
          <div className="flex flex-wrap items-center gap-2">
            <Button variant="outline" size="sm" onClick={() => setDay(today)}>
              Hoy
            </Button>
            <Button
              variant="ghost"
              size="icon-sm"
              aria-label="Día anterior"
              onClick={() => shift(-1)}
            >
              <ChevronLeft />
            </Button>
            <Input
              className="w-auto"
              aria-label="Fecha de la agenda"
              type="date"
              value={day}
              onChange={(e) => setDay(e.target.value)}
            />
            <Button
              variant="ghost"
              size="icon-sm"
              aria-label="Día siguiente"
              onClick={() => shift(1)}
            >
              <ChevronRight />
            </Button>
          </div>
          <ErrorBox error={notConfigured ? null : error} />
          {!data && !error ? (
            <Loading />
          ) : !rows?.length ? (
            <EmptyState
              icon={CalendarDays}
              title={error ? 'Revisa la conexión de tu hospital' : 'Un día por organizar'}
            >
              {notConfigured ? (
                <>
                  <span>Estás en «{me.tenant.name}», que aún no tiene una agenda conectada.</span>
                  <span className="mt-2 block">
                    Revisa la conexión o entra con tu cuenta del Hospital desde «Mi hospital».
                  </span>
                  <Button className="mt-4" variant="outline" asChild>
                    <a href="/?view=hospital">Revisar conexión con Hospital</a>
                  </Button>
                </>
              ) : error ? (
                'No pudimos consultar Hospital. Revisa la conexión y vuelve a intentar.'
              ) : (
                'No hay citas para esta fecha.'
              )}
            </EmptyState>
          ) : (
            <div className="flex flex-col gap-2">
              {rows.map((r) => (
                <AgendaRowItem
                  key={r.appointmentId}
                  row={r}
                  me={me}
                  day={day}
                  hospital={hospital}
                  confirmed={confirmedByWhatsApp(r, tomorrow)}
                  onModify={() => setModify(r)}
                  onCancel={() => {
                    setCancelReason('');
                    setCancel(r);
                  }}
                />
              ))}
            </div>
          )}
        </CardContent>
      </Card>
      {(create || modify) && (
        <AppointmentDialog
          me={me}
          day={day}
          modify={modify}
          request={appointment}
          onClose={() => {
            setCreate(false);
            setModify(null);
          }}
          onSaved={() => mutate()}
        />
      )}
      <Dialog
        open={!!cancel}
        onOpenChange={(v) => {
          if (!v) setCancel(null);
        }}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>Cancelar cita</DialogTitle>
            <DialogDescription>
              Se cancelará la cita de {cancel?.displayName} en la agenda del hospital.
            </DialogDescription>
          </DialogHeader>
          {/* Hospital records who cancelled; staff say so instead of it being assumed. */}
          <UiField>
            <FieldLabel htmlFor="cancel-reason">Motivo de la cancelación</FieldLabel>
            <NativeSelect
              id="cancel-reason"
              aria-label="Motivo de la cancelación"
              value={cancelReason}
              onChange={(e) => setCancelReason(e.target.value)}
            >
              <NativeSelectOption value="">Selecciona un motivo</NativeSelectOption>
              <NativeSelectOption value="patient-requested">
                El paciente lo pidió
              </NativeSelectOption>
              <NativeSelectOption value="clinician-unavailable">
                El doctor no está disponible
              </NativeSelectOption>
              <NativeSelectOption value="clinic-closed">
                El hospital no atiende ese día
              </NativeSelectOption>
              <NativeSelectOption value="duplicate">La cita estaba duplicada</NativeSelectOption>
              <NativeSelectOption value="other">Otro motivo del hospital</NativeSelectOption>
            </NativeSelect>
          </UiField>
          {/* A destructive confirm offers its way out as a button, not only the X. */}
          <DialogFooter>
            <Button variant="outline" disabled={savingAppointment} onClick={() => setCancel(null)}>
              Conservar cita
            </Button>
            <Button
              variant="destructive"
              disabled={savingAppointment || !cancelReason}
              onClick={async () => {
                if (cancelBusy.current || !cancel) return;
                cancelBusy.current = true;
                setSavingAppointment(true);
                try {
                  // The server finds the contact linked to this patient, wherever it is listed.
                  const [c] = await api<Contact[]>(
                    '/contacts?patientId=' + encodeURIComponent(cancel.patientId),
                  );
                  if (!c) {
                    toast.error('Vincula este paciente a un contacto antes de cancelar.');
                    return;
                  }
                  await appointment.save({
                    action: 'cancel',
                    appointmentId: cancel?.appointmentId,
                    contactId: c.id,
                    doctorId: '00000000-0000-0000-0000-000000000000',
                    startsAt: cancel?.scheduledStart,
                    durationMinutes: cancel?.durationMinutes,
                    cancelReason,
                  });
                  appointment.done();
                  toast.success('Cita cancelada');
                  setCancel(null);
                  mutate();
                } catch (e) {
                  toast.error((e as Error).message);
                } finally {
                  cancelBusy.current = false;
                  setSavingAppointment(false);
                }
              }}
            >
              Confirmar cancelación
            </Button>
          </DialogFooter>
        </DialogContent>
      </Dialog>
      {/* Today's work for the desk: who confirmed tomorrow and whom to call (A11: never a doctor). */}
      {(me.role === 'admin' || me.role === 'agent') && <TomorrowReminders me={me} />}
    </>
  );
}
