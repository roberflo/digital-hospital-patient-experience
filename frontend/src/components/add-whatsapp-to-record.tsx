import { MessageCirclePlus } from 'lucide-react';
import { Button } from './ui/button';
import { hospitalContactHandoff } from '@/lib/hospital-links';
import { whatsAppPhone } from '@/lib/format';

/**
 * D2-6 (option A, the owner 2026-12-09) — «Añadir este WhatsApp al expediente».
 *
 * A form POST in a new tab (not a link): the phone is in the request BODY, so it never reaches a URL, the history or an
 * access log of a shared desk. Hospital opens «Editar datos» with the number in the phone field and says it replaces what
 * is on file; the person saves there. Recepción does not write the record, and no service credential can reach this.
 */
export function AddWhatsappToRecord({
  hospital,
  patientId,
  phone,
}: {
  hospital: string;
  patientId: string;
  phone: string;
}) {
  return (
    <form
      method="post"
      action={hospitalContactHandoff(hospital)}
      target="_blank"
      className="flex flex-col gap-1"
      data-add-whatsapp-to-record
    >
      <input type="hidden" name="patientId" value={patientId} />
      <input type="hidden" name="phone" value={whatsAppPhone(phone)} />
      <Button type="submit" variant="outline" size="sm" className="w-full">
        <MessageCirclePlus data-icon="inline-start" />
        Añadir este WhatsApp al expediente
      </Button>
      <p className="text-xs text-muted-foreground">
        Se abre «Editar datos» en Hospital con este número; usted lo revisa y guarda allí.
      </p>
    </form>
  );
}
