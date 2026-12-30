// Numbers and dates in German

export function number(value: number | null | undefined, digits = 0): string {
    return value === null || value === undefined ? '–' : value.toLocaleString('de-DE', { minimumFractionDigits: digits, maximumFractionDigits: digits });
}
const date = (seconds: number) => new Date(seconds * 1000);
/** Always German time, whatever the device is set to: the text for the control centre has it, too */
const timeZone = 'Europe/Berlin';
// Made once: to make one takes longer than to use it a hundred times
const format = (options: Intl.DateTimeFormatOptions) => { const made = new Intl.DateTimeFormat('de-DE', { timeZone, ...options }); return (seconds: number) => made.format(date(seconds)); };
const dayOf = format({ year: 'numeric', month: '2-digit', day: '2-digit' });
export const day = format({ day: '2-digit', month: '2-digit', year: '2-digit' });
export const clock = format({ hour: '2-digit', minute: '2-digit' });
const shortDay = format({ day: '2-digit', month: '2-digit' });
const weekday = format({ weekday: 'short', day: '2-digit', month: '2-digit' });
const parts = new Intl.DateTimeFormat('en-GB', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' });
/** "2026-12-30T14:05" for the form */
export function toForm(seconds: number): string {
    const part = Object.fromEntries(parts.formatToParts(date(seconds)).map(item => [item.type, item.value]));
    return `${part.year!.padStart(4, '0')}-${part.month}-${part.day}T${part.hour}:${part.minute}`;
}
/** NaN: not a time that can be meant, for example while somebody is still typing the year */
export function fromForm(text: string): number {
    const wanted = Date.parse(`${text}:00Z`) / 1000;
    if (!Number.isFinite(wanted) || wanted < 946684800 || wanted > 7258118400) return NaN;
    // The difference to UTC at this moment. Twice, for the hours around the change of the clock
    let seconds = wanted;
    for (let i = 0; i < 2; i++) seconds += wanted - Date.parse(`${toForm(seconds)}:00Z`) / 1000;
    // In autumn an hour comes twice. The earlier one: it makes the area larger, never smaller
    return toForm(seconds - 3600) === text ? seconds - 3600 : seconds;
}
export const distance = (metres: number | null) => (metres === null ? '–' : metres < 1000 ? `${number(Math.round(metres / 10) * 10)} m` : `${number(metres / 1000, 1)} km`);
export const message = (error: unknown) => (error instanceof Error ? error.message : String(error));
/** "14:05", with the day as soon as it is not today */
export function when(seconds: number): string {
    const now = Date.now() / 1000;
    const then = dayOf(seconds);
    return then === dayOf(now) ? clock(seconds) : `${then === dayOf(now - 86400) ? 'gestern' : shortDay(seconds)} ${clock(seconds)}`;
}
/** The first departures are the most likely ones, the last ones can still run. The day only where it changes */
export function times(list: number[]): string {
    const some = 3;
    const text = (part: number[]) => part.map((time, i) => (i > 0 && dayOf(time) === dayOf(part[i - 1]!) ? clock(time) : when(time))).join(', ');
    return list.length <= 2 * some ? `${text(list)} Uhr` : `${text(list.slice(0, some))} … ${text(list.slice(-some))} Uhr (${list.length} Fahrten)`;
}
/** "heute, 14:05 Uhr", with the date as soon as it is not today */
export const moment = (seconds: number) => `${dayOf(seconds) === dayOf(Date.now() / 1000) ? 'heute' : weekday(seconds)}, ${clock(seconds)} Uhr`;
