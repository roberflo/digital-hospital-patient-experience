// Dates and times are the hospital's: its zone and es-SV, never the browser's (MR-23).
// D2-7 (decidida por el consejo … por delegación del dueño 2026-12-08): the hour is 24 h, «21:30», never «9:30 p. m.»
// — `hourCycle: 'h23'` and not `hour12: false`, which on some engines paints midnight as «24:05».
const hospitalLocale = 'es-SV';
export const fallbackZone = 'America/El_Salvador';
export const inZone = (
  value: string | number | Date,
  timeZone: string,
  options: Intl.DateTimeFormatOptions,
) => new Date(value).toLocaleString(hospitalLocale, { hourCycle: 'h23', ...options, timeZone });
/** The zone as staff say it («Hora de El Salvador»), never its IANA id. */
export const zoneName = (timeZone: string) => {
  if (timeZone === fallbackZone) return 'Hora de El Salvador';
  try {
    const name = new Intl.DateTimeFormat(hospitalLocale, { timeZone, timeZoneName: 'longGeneric' })
      .formatToParts()
      .find((p) => p.type === 'timeZoneName')?.value;
    return name ? name[0].toLocaleUpperCase(hospitalLocale) + name.slice(1) : timeZone;
  } catch {
    return timeZone;
  }
};
/** The hospital's calendar day as YYYY-MM-DD, to group or compare days. */
export const dayInZone = (value: string | number | Date, timeZone: string) =>
  new Intl.DateTimeFormat('en-CA', { timeZone }).format(new Date(value));
/** MR-44: Hospital's count of the patient's no-shows, as the profile says it; nothing when there are none. */
export const noShowLine = ({
  noShows,
  consecutiveNoShows,
}: {
  noShows: number;
  consecutiveNoShows: number;
}) =>
  noShows > 0
    ? `No asistió ${noShows} ${noShows === 1 ? 'vez' : 'veces'}` +
      (consecutiveNoShows >= 1
        ? ` · ${consecutiveNoShows} ${consecutiveNoShows === 1 ? 'seguida' : 'seguidas'}`
        : '')
    : null;

/** The contact phone as WhatsApp receives it (Rules.WhatsAppTo, criterio 27): stored digits, 8 of them read as a Salvadoran number. */
export const whatsAppPhone = (phone: string) => '+' + (phone.length === 8 ? '503' + phone : phone);
/** R37-11: /llamar completes a Salvadoran number (8 digits, or 503 and 8); anything else (911, +1…, 00…) goes as it came. */
export const callNumber = (numero: string) =>
  /^\d{8}$/.test(numero) || /^503\d{8}$/.test(numero) ? whatsAppPhone(numero) : numero;
