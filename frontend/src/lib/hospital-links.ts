// E-8 / E-9 (K-4, K-1) — Hospital's pages, linked from where the desk works in Recepción. `hospitalUrl` is Hospital's sign-in
// entry (`…/api/auth/idp?returnTo=/es`); its origin is enough, since Hospital sends whoever is not signed in to its own login
// and back to the page asked for. Never the home page: the patient, the appointment's day, or the registration prefilled.
export function hospitalOrigin(hospitalUrl?: string | null): string | null {
  if (!hospitalUrl) return null;
  try {
    const url = new URL(hospitalUrl);
    return url.protocol === 'https:' || url.protocol === 'http:' ? url.origin : null;
  } catch {
    return null;
  }
}
export const hospitalPatient = (origin: string, patientId: string) =>
  `${origin}/es/patients/${encodeURIComponent(patientId)}`;
/** K-4: Hospital's agenda on that day with the appointment highlighted. */
export const hospitalAppointment = (origin: string, day: string, appointmentId: string) =>
  `${origin}/es/agenda?${new URLSearchParams({ day, appointment: appointmentId })}`;
/** K-1: Hospital's registration, prefilled with the contact's name and WhatsApp number (E.164). */
export const hospitalRegister = (origin: string, name: string, phone: string) =>
  `${origin}/es/patients/new?${new URLSearchParams({
    shape: 'name-tokens',
    q: name,
    name,
    phone: phone.startsWith('+') ? phone : `+${phone.replace(/\D/g, '')}`,
  })}`;
