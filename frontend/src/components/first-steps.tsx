'use client';
import { useState, type ReactNode } from 'react';
import useSWR, { useSWRConfig } from 'swr';
import { AlertTriangle, CheckCircle2, Circle, RefreshCw, Wrench } from 'lucide-react';
import { toast } from 'sonner';
import { api, fetcher, type Me } from '@/lib/api';
import { platformSubject } from '@/lib/session-client';
import {
  firstSteps,
  receptionProbe,
  type Installation,
  type Reception,
  type Step,
  type StepChannel,
  type StepId,
  type StepState,
} from '@/lib/first-steps';
import { zoneName } from '@/lib/format';
import { refreshHospitalIdentity } from '@/lib/hospital-identity';
import { Badge } from './ui/badge';
import { Button } from './ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from './ui/card';
import {
  Item,
  ItemContent,
  ItemDescription,
  ItemGroup,
  ItemMedia,
  ItemSeparator,
  ItemTitle,
} from './ui/item';
import { Progress } from './ui/progress';
import { Spinner } from './ui/spinner';
import { ConfirmAction } from './confirm-action';
import { CopyAccessLink, type Workload } from './team-workspace';
import { useWhatsAppConnect, WhatsAppLinkFlow } from './whatsapp-link-flow';

type Connection = { configured: boolean; hospital: Me['tenant'] };
type Settings = {
  name: string;
  timeZone: string;
  guide: string;
  emergencyPhone?: string | null;
  emergencyWhatsApp?: boolean;
};

const copy: Record<StepId, { title: string; detail: string }> = {
  hospital: {
    title: 'Conecte su hospital',
    detail: 'Recepción lee la agenda y los pacientes de su hospital.',
  },
  whatsapp: {
    title: 'Conecte WhatsApp',
    detail: 'Vincule el número donde escriben sus pacientes y actívelo para recibir mensajes.',
  },
  team: {
    title: 'Incorpore a su equipo',
    detail: 'Al menos otra persona, además de usted, que atienda conversaciones.',
  },
  agent: {
    title: 'Active el agente de recepción',
    detail: 'Responde a sus pacientes y entrega la conversación a su equipo cuando hace falta.',
  },
};
const status: Record<StepState, string> = {
  done: 'Listo',
  pending: 'Pendiente',
  failed: 'No pudimos comunicarnos con Hospital',
  loading: 'Comprobando…',
  unknown: 'No pudimos comprobarlo',
  blocked: 'Falta configurar la instalación',
};
const icons = {
  done: CheckCircle2,
  pending: Circle,
  failed: AlertTriangle,
  loading: Spinner,
  unknown: AlertTriangle,
  blocked: Wrench,
};
const tone: Record<StepState, string> = {
  done: 'text-primary',
  pending: 'text-muted-foreground',
  failed: 'text-destructive',
  loading: 'text-muted-foreground',
  unknown: 'text-destructive',
  blocked: 'text-destructive',
};
const badge: Record<StepState, 'secondary' | 'outline' | 'destructive'> = {
  done: 'secondary',
  pending: 'outline',
  failed: 'destructive',
  loading: 'outline',
  unknown: 'destructive',
  blocked: 'destructive',
};
const note = 'text-sm text-muted-foreground';
// One Kapso/Hospital round trip per visit, never on focus or on a timer.
const once = { revalidateOnFocus: false, shouldRetryOnError: false, dedupingInterval: 30000 };
const post = <T,>([path]: [string, string]) => api<T>(path, 'POST', {});

export function FirstSteps({ me, onNavigate }: { me: Me; onNavigate: (view: string) => void }) {
  const admin = me.role === 'admin';
  const { mutate: globalMutate } = useSWRConfig();
  // Same keys as the views these steps belong to, so the cache and the verdict are shared with them.
  const connection = useSWR<Connection>(admin ? '/hospital/connection' : null, fetcher);
  const check = useSWR<{ connected: boolean }>(
    connection.data?.configured ? ['/hospital/connection/check', me.tenant.id] : null,
    post<{ connected: boolean }>,
    // The check syncs name and zone from Hospital: repaint every read that shows them, once.
    { ...once, onSuccess: refreshHospitalIdentity },
  );
  const installation = useSWR<Installation>(admin ? '/platform/installation' : null, fetcher);
  const channels = useSWR<StepChannel[]>(admin ? '/channels' : null, fetcher);
  const i = installation.data;
  // Kapso is only asked when the installation can receive and no signed event has proven it yet.
  const probe =
    i?.kapsoKey && i.webhookUrl && i.webhookSecret ? receptionProbe(channels.data) : null;
  const reception = useSWR<Reception>(
    probe ? [`/channels/${probe.id}/diagnostics`, probe.id] : null,
    post<Reception>,
    once,
  );
  const workload = useSWR<Workload>(admin ? '/members/workload' : null, fetcher);
  // R37-14: setting names are for the platform owner (acting for this hospital); the clinic's admin reads who fixes it.
  const { data: owner } = useSWR('platform-subject', platformSubject, once);
  const flow = useWhatsAppConnect(admin, () =>
    Promise.all([channels.mutate(), reception.mutate()]),
  );
  const [busy, setBusy] = useState(false);

  const steps = firstSteps({
    me,
    connection,
    check: { data: check.data, error: check.error, validating: check.isValidating },
    installation,
    channels,
    reception: { data: reception.data, error: reception.error, validating: reception.isValidating },
    workload,
  });
  if (!steps) return null;
  // The agent answers through the hospital and a number that receives: without them it would answer nobody.
  const agentReady = steps
    .filter((s) => s.id === 'hospital' || s.id === 'whatsapp')
    .every((s) => s.state === 'done');

  async function act(run: () => Promise<unknown>, done: string) {
    setBusy(true);
    try {
      await run();
      toast.success(done);
    } catch (e) {
      toast.error((e as Error).message);
    } finally {
      setBusy(false);
    }
  }
  const activateChannel = (channel: StepChannel) =>
    act(async () => {
      await api('/channels/' + channel.id, 'PATCH', { enabled: true });
      await channels.mutate();
    }, 'Número activado');
  const activateAgent = () =>
    act(async () => {
      // Same PUT as Configuración, with what is stored right now: only the switch changes.
      const s = await api<Settings>('/settings');
      await api('/settings', 'PUT', {
        name: s.name,
        timeZone: s.timeZone,
        guide: s.guide,
        emergencyPhone: s.emergencyPhone,
        emergencyWhatsApp: s.emergencyWhatsApp ?? false,
        agentEnabled: true,
      });
      await Promise.all([globalMutate('/me'), globalMutate('/settings')]);
    }, 'Agente activado');
  const retry: Record<StepId, () => unknown> = {
    hospital: () => (connection.error ? connection.mutate() : check.mutate()),
    whatsapp: () => Promise.all([installation.mutate(), channels.mutate(), reception.mutate()]),
    team: () => workload.mutate(),
    agent: () => installation.mutate(),
  };

  const body: Record<StepId, (step: Step) => ReactNode> = {
    hospital: ({ state }) => {
      const hospital = connection.data?.hospital;
      if (state === 'done')
        return (
          hospital && (
            <p className={note}>
              <span className="font-medium text-foreground">{hospital.name}</span> ·{' '}
              {zoneName(hospital.timeZone)}
            </p>
          )
        );
      return (
        (state === 'pending' || state === 'failed') && (
          <Button size="sm" onClick={() => onNavigate('hospital')}>
            Abrir Mi hospital
          </Button>
        )
      );
    },
    whatsapp: ({ state, need, channel }) => {
      if (state === 'done')
        return channel?.name && <p className={note}>{channel.name} · recibe mensajes</p>;
      if (state !== 'pending') return null;
      return (
        <>
          {need === 'activate' && channel && (
            <>
              <p className={note}>
                {channel.name ?? 'Su número'} está vinculado pero inactivo: todavía no entra ningún
                mensaje.
              </p>
              <Button size="sm" disabled={busy} onClick={() => activateChannel(channel)}>
                Activar número
              </Button>
            </>
          )}
          {need === 'reception' && (
            <p className="text-sm text-destructive">
              {channel?.name ?? 'Su número'} está activo, pero todavía no recibimos mensajes de este
              número. Pulse Verificar conexión.
            </p>
          )}
          <WhatsAppLinkFlow flow={flow} />
        </>
      );
    },
    team: ({ state }) =>
      state === 'pending' && (
        <>
          <p className={note}>
            Las cuentas se crean en Hospital; aquí no hay alta. Comparta el enlace: cada persona
            aparece en su equipo al iniciar sesión con su cuenta del hospital.
          </p>
          <div className="flex flex-wrap gap-2">
            <CopyAccessLink size="sm" />
            <Button size="sm" variant="outline" onClick={() => onNavigate('team')}>
              Ir a Equipo
            </Button>
          </div>
        </>
      ),
    agent: ({ state }) =>
      state === 'pending' && (
        <>
          <p className={note}>
            {agentReady
              ? 'Al activarlo, el agente atiende las conversaciones nuevas de sus números activos.'
              : 'Primero conecte su hospital y un número de WhatsApp que reciba mensajes: sin ellos el agente no puede responder.'}
          </p>
          <ConfirmAction
            title="¿Activar el agente?"
            description="Responderá a todos los pacientes que escriban a sus números activos."
            action="Activar agente"
            onConfirm={activateAgent}
          >
            <Button size="sm" disabled={busy || !agentReady}>
              Activar agente
            </Button>
          </ConfirmAction>
        </>
      ),
  };

  const ready = steps.filter((s) => s.state === 'done').length;

  return (
    <section aria-labelledby="first-steps-title">
      <Card>
        <CardHeader>
          <CardTitle>
            <h2 id="first-steps-title">Primeros pasos</h2>
          </CardTitle>
          <CardDescription>
            {ready} de {steps.length} listos
          </CardDescription>
        </CardHeader>
        <CardContent className="flex flex-col gap-4">
          <Progress value={(ready / steps.length) * 100} aria-label="Avance de primeros pasos" />
          <ItemGroup>
            {steps.map((step, index) => {
              const { id, state, missing } = step;
              const { title, detail } = copy[id];
              const Icon = icons[state];
              return (
                <div key={id} role="listitem" data-state={state} className="flex flex-col">
                  {index > 0 && <ItemSeparator />}
                  <Item className="px-0">
                    <ItemMedia className="self-start">
                      <Icon aria-hidden="true" className={`size-5 ${tone[state]}`} />
                    </ItemMedia>
                    <ItemContent className="min-w-0 items-start gap-2">
                      <ItemTitle>{title}</ItemTitle>
                      <ItemDescription className="line-clamp-none">{detail}</ItemDescription>
                      <Badge variant={badge[state]} className="max-w-full">
                        <span className="truncate">{status[state]}</span>
                      </Badge>
                      {state === 'blocked' && (
                        <p className="text-sm text-destructive">
                          {`Falta que el operador de la plataforma termine la instalación ${id === 'whatsapp' ? 'de WhatsApp' : 'del agente'}.`}
                          {owner && (
                            <>
                              {' Falta: '}
                              {missing?.map((name, n) => (
                                <span key={name}>
                                  {n > 0 && ', '}
                                  <code>{name}</code>
                                </span>
                              ))}
                              .
                            </>
                          )}
                        </p>
                      )}
                      {body[id](step)}
                      {(state === 'unknown' || state === 'failed') && (
                        <Button
                          variant="outline"
                          size="sm"
                          aria-label={`Reintentar: ${title}`}
                          onClick={() => retry[id]()}
                        >
                          <RefreshCw /> Reintentar
                        </Button>
                      )}
                    </ItemContent>
                  </Item>
                </div>
              );
            })}
          </ItemGroup>
        </CardContent>
      </Card>
    </section>
  );
}
