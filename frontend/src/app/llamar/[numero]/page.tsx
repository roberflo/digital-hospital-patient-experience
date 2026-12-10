import type { Metadata } from 'next';
import { notFound } from 'next/navigation';
import { Phone } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { callNumber } from '@/lib/format';
// Where the agent's «Llamar al …» button lands: WhatsApp only accepts https in a button, so this
// public page opens the dialer. It reads no session and no data — the number is the whole request.
export const metadata: Metadata = { title: 'Llamar', robots: { index: false } };
export default async function Page({ params }: { params: Promise<{ numero: string }> }) {
  const numero = decodeURIComponent((await params).numero);
  if (!/^\+?\d{3,15}$/.test(numero)) notFound();
  // R37-11: the number as WhatsApp writes it (8 digits are Salvadoran), the same on screen and in the dialer.
  const phone = callNumber(numero);
  return (
    <main className="flex min-h-dvh items-center justify-center bg-background p-4">
      <Card className="w-full max-w-sm">
        <meta httpEquiv="refresh" content={`0;url=tel:${phone}`} />
        <CardHeader>
          <CardTitle>
            <h1>Llamar al {phone}</h1>
          </CardTitle>
          <CardDescription>Si la llamada no empieza sola, toque el botón.</CardDescription>
        </CardHeader>
        <CardContent>
          <Button className="w-full" asChild>
            <a href={`tel:${phone}`}>
              <Phone /> Llamar al {phone}
            </a>
          </Button>
        </CardContent>
      </Card>
    </main>
  );
}
