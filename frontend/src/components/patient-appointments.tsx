'use client';
import { useState } from 'react';
import useSWR from 'swr';
import { AlertCircle, CalendarPlus, RefreshCw } from 'lucide-react';
import { fetcher, type Contact, type Me } from '@/lib/api';
import { dayInZone, inZone, noShowLine, zoneName } from '@/lib/format';
import { Alert, AlertDescription } from './ui/alert';
import { Badge } from './ui/badge';
import { Button } from './ui/button';
import { Item, ItemActions, ItemContent, ItemTitle } from './ui/item';
import { Spinner } from './ui/spinner';
import { AppointmentDialog, useAppointmentRequest } from './calendar-view';

type Appointment = {
  appointmentId: string;
  clinicianName: string;
  scheduledStart: string;
  durationMinutes: number;
  status: string;
  /** SRV-11: the service Hospital booked it with; its resources (the chair) are not shown here. */
  service?: { serviceId: string; serviceVersion: number; name: string } | null;
};
export function PatientAppointments({ contact, me }: { contact: Contact; me: Me }) {
  const [expanded, setExpanded] = useState(false);
  // R37-4: «Nueva cita» (no row) or «Reprogramar» (its row), in the Agenda's own dialog, without leaving the inbox.
  const [booking, setBooking] = useState<{ modify: Appointment | null } | null>(null);
  // Revisión M-2: the key outlives the dialog, so reopening it to retry the same booking reuses it.
  const appointment = useAppointmentRequest();
  const today = dayInZone(new Date(), me.tenant.timeZone);
  const end = new Date(today + 'T12:00:00Z');
  end.setUTCDate(end.getUTCDate() + 30);
  const { data, error, isLoading, mutate } = useSWR<{ rows: Appointment[] }>(
    expanded && contact.patientId
      ? `/hospital/contacts/${contact.id}/appointments?from=${today}&to=${end.toISOString().slice(0, 10)}`
      : null,
    fetcher,
    { shouldRetryOnError: false, revalidateOnFocus: false },
  );
  // MR-44: a failed read (Hospital down, 403) leaves the profile as it was, without the line and without a toast.
  const { data: attendance } = useSWR<{ noShows: number; consecutiveNoShows: number }>(
    contact.patientId ? `/hospital/contacts/${contact.id}/attendance` : null,
    fetcher,
    { shouldRetryOnError: false, revalidateOnFocus: false },
  );
  const noShows = attendance && noShowLine(attendance);
  return (
    <section className="flex flex-col gap-3">
      <div className="flex items-center justify-between gap-2">
        <h4 className="text-sm font-medium">Citas en Hospital</h4>
        {contact.patientId && (
          <Button variant="ghost" size="sm" onClick={() => setBooking({ modify: null })}>
            <CalendarPlus />
            Nueva cita
          </Button>
        )}
      </div>
      {!contact.patientId ? (
        <p className="text-xs text-muted-foreground">
          Vincula el expediente para consultar las citas del paciente.
        </p>
      ) : (
        <>
          {noShows && <p className="text-xs text-muted-foreground">{noShows}</p>}
          <Button
            variant="outline"
            size="sm"
            className="w-full"
            onClick={() => setExpanded(!expanded)}
          >
            {expanded ? 'Ocultar citas' : 'Consultar próximas citas'}
          </Button>
          {expanded && (
            <>
              <p className="text-xs text-muted-foreground">
                Próximos 31 días · {zoneName(me.tenant.timeZone)}
              </p>
              {isLoading && (
                <p className="flex items-center gap-2 text-xs text-muted-foreground">
                  <Spinner role={undefined} aria-label={undefined} aria-hidden />
                  Consultando Hospital…
                </p>
              )}
              {error && (
                <Alert variant="destructive">
                  <AlertCircle />
                  <AlertDescription>{error.message}</AlertDescription>
                </Alert>
              )}
              {data?.rows.length === 0 && (
                <p className="text-xs text-muted-foreground">No hay citas en este período.</p>
              )}
              {data?.rows.map((a) => (
                <Item variant="outline" size="sm" key={a.appointmentId}>
                  <ItemContent className="min-w-0">
                    <ItemTitle>{a.clinicianName}</ItemTitle>
                    <p className="text-xs text-muted-foreground">
                      {inZone(a.scheduledStart, me.tenant.timeZone, {
                        dateStyle: 'short',
                        timeStyle: 'short',
                      })}{' '}
                      · {a.durationMinutes} min
                      {a.service ? ` · ${a.service.name}` : ''}
                    </p>
                    {(a.status === 'booked' || a.status === 'not-recorded') && (
                      <Button
                        variant="link"
                        size="sm"
                        className="h-auto self-start p-0"
                        aria-label={`Reprogramar la cita con ${a.clinicianName}`}
                        onClick={() => setBooking({ modify: a })}
                      >
                        Reprogramar
                      </Button>
                    )}
                  </ItemContent>
                  <ItemActions>
                    <Badge variant="secondary">
                      {(
                        {
                          booked: 'Programada',
                          'cancelled-by-patient': 'Cancelada por paciente',
                          'cancelled-by-clinic': 'Cancelada por hospital',
                          arrived: 'Presente',
                          fulfilled: 'Atendida',
                          'no-show': 'No asistió',
                          'not-recorded': 'Sin registrar',
                          'entered-in-error': 'Registrada por error',
                        } as Record<string, string>
                      )[a.status] ?? a.status}
                    </Badge>
                  </ItemActions>
                </Item>
              ))}
              <div className="flex flex-wrap items-center justify-between gap-2">
                <Button variant="ghost" size="sm" onClick={() => mutate()}>
                  <RefreshCw />
                  Actualizar citas
                </Button>
                <Button asChild variant="link" size="sm">
                  <a href="/?view=calendar">Gestionar en Agenda</a>
                </Button>
              </div>
            </>
          )}
        </>
      )}
      {booking && contact.patientId && (
        <AppointmentDialog
          me={me}
          day={today}
          patient={{ contactId: contact.id, patientId: contact.patientId }}
          modify={
            booking.modify && {
              appointmentId: booking.modify.appointmentId,
              patientId: contact.patientId,
              // SRV-7: moved over its service's hours, at its own duration.
              service: booking.modify.service
                ? {
                    id: booking.modify.service.serviceId,
                    version: booking.modify.service.serviceVersion,
                    name: booking.modify.service.name,
                  }
                : null,
              durationMinutes: booking.modify.service ? booking.modify.durationMinutes : undefined,
            }
          }
          request={appointment}
          onClose={() => setBooking(null)}
          onSaved={() => (expanded ? mutate() : setExpanded(true))}
        />
      )}
    </section>
  );
}
