// E-8 / E-9 (K-4, K-1) — Hospital's pages, linked from where the desk works in Recepción. Every link enters through
// Hospital's identity provider (`/api/auth/idp?returnTo=<page>`), exactly as `HospitalClient.EntryUrl` does: Hospital
// keeps its own session cookie, and a browser still signed in there as ANOTHER hospital would otherwise open that
// hospital's page — and, from the registration, write this hospital's contact into it.
export function hospitalOrigin(hospitalUrl?: string | null): string | null {
  if (!hospitalUrl) return null;
  try {
    const url = new URL(hospitalUrl);
    return url.protocol === 'https:' || url.protocol === 'http:' ? url.origin : null;
  } catch {
    return null;
  }
}
const entry = (origin: string, path: string) =>
  `${origin}/api/auth/idp?returnTo=${encodeURIComponent(path)}`;
export const hospitalPatient = (origin: string, patientId: string) =>
  entry(origin, `/es/patients/${encodeURIComponent(patientId)}`);
/** K-4: Hospital's agenda on that day with the appointment highlighted. */
export const hospitalAppointment = (origin: string, day: string, appointmentId: string) =>
  entry(origin, `/es/agenda?${new URLSearchParams({ day, appointment: appointmentId })}`);
export const hospitalAgenda = (origin: string) => entry(origin, '/es/agenda');
/** K-1: the plain registration (the palette), never prefilled through the URL — name and phone are PHI and would stay
 *  in the browser's history and in access logs. With a contact at hand, see `hospitalRegistrationHandoff`. */
export const hospitalRegister = (origin: string) => entry(origin, '/es/patients/new');
/** D2-6 (option A, the owner 2026-12-09): the door a form POSTs to, so the contact's phone travels in the BODY and never in a
 *  URL. Hospital seals it, signs the person in through its own IdP and opens «Editar datos» with the number in place;
 *  the person saves there (their permission, their audit). Recepción writes nothing into the record. */
export const hospitalContactHandoff = (origin: string) => `${origin}/api/patients/contact-handoff`;
/** Defecto 20 (K-1 for a NEW patient): the same POST door as D2-6, for «Registrar en Hospital» — the contact's name and
 *  WhatsApp travel in the BODY; Hospital seals them for one use, signs the person in and opens the registration with
 *  both fields filled. The person reviews and registers there. */
export const hospitalRegistrationHandoff = (origin: string) =>
  `${origin}/api/patients/registration-handoff`;
