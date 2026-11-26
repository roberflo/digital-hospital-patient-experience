'use client';

import {
  CalendarDays,
  Columns3,
  Inbox,
  MessageCircle,
  Sparkles,
  UserRound,
  Users,
} from 'lucide-react';
import { Button } from './ui/button';
import {
  Card,
  CardAction,
  CardContent,
  CardDescription,
  CardFooter,
  CardHeader,
  CardTitle,
} from './ui/card';

export function DashboardView({
  stats,
  onNavigate,
}: {
  stats?: Record<string, number>;
  onNavigate: (view: string, query?: string) => void;
}) {
  const metrics: {
    icon: typeof Inbox;
    label: string;
    value?: number;
    detail: string;
    view: string;
    query?: string;
  }[] = [
    {
      icon: MessageCircle,
      label: 'Sin resolver',
      value: stats?.conversations,
      detail: 'Abiertas, pendientes y pospuestas',
      view: 'inbox',
    },
    {
      icon: UserRound,
      label: 'Esperando a tu equipo',
      value: stats?.needsReply,
      detail: 'Pacientes que esperan respuesta',
      view: 'inbox',
      // RB-2e (amends R37-7): the figure is the server's «Necesitan respuesta» for this person over every state; the inbox
      // opens on that same read: all states, no own-number filter (I-1, MR-45).
      query: 'needsReply=true',
    },
    {
      icon: Sparkles,
      label: 'Con el agente',
      value: stats?.agent,
      detail: 'Atención automática',
      view: 'agent',
    },
    {
      icon: Users,
      label: 'Contactos',
      value: stats?.contacts,
      detail: 'Relaciones que importan',
      view: 'contacts',
    },
  ];

  return (
    <>
      <div className="grid grid-cols-1 gap-4 sm:grid-cols-2 xl:grid-cols-4">
        {/* Each figure leads where it is acted on. */}
        {metrics.map(({ icon: Icon, label, value, detail, view, query }) => (
          <a
            href={'/?view=' + view + (query ? '&' + query : '')}
            className="min-w-0 rounded-xl text-left"
            key={label}
            onClick={(e) => {
              // A new tab or window keeps the browser's own way.
              if (e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
              e.preventDefault();
              onNavigate(view, query);
            }}
          >
            <Card className="h-full">
              <CardHeader>
                <CardDescription>{label}</CardDescription>
                <CardTitle className="text-2xl tabular-nums">{value ?? '—'}</CardTitle>
                <CardAction>
                  <Icon className="size-4 text-muted-foreground" />
                </CardAction>
              </CardHeader>
              <CardFooter className="text-sm text-muted-foreground">{detail}</CardFooter>
            </Card>
          </a>
        ))}
      </div>
      <Card>
        <CardHeader>
          <CardTitle>
            <h2>Continúa la atención</h2>
          </CardTitle>
        </CardHeader>
        <CardContent className="flex flex-wrap gap-2">
          <Button onClick={() => onNavigate('inbox')}>
            <Inbox />
            Abrir bandeja
          </Button>
          <Button variant="outline" onClick={() => onNavigate('calendar')}>
            <CalendarDays />
            Ver agenda
          </Button>
          <Button variant="outline" onClick={() => onNavigate('opportunities')}>
            <Columns3 />
            Ver seguimientos
          </Button>
        </CardContent>
      </Card>
    </>
  );
}
