// Data of the server. Times in seconds since 1970, places as [latitude, longitude]

export type Point = [number, number];
export interface Session { version: string; demo: boolean; setUp: boolean; loggedIn: boolean; hasUpdate: boolean }
export interface Choice { id: string; name: string }
export interface Options { now: number; people: (Choice & { hasSurroundings: boolean })[]; travels: Choice[]; canReopen: boolean; home: Point | null }
export interface SearchInput {
    place: Point; radius: number; earliest: number; latest: number; what: string; surroundings: 'unknown' | 'town' | 'country'; travel: string;
    /** Entered while nobody had compared the clock of the server */
    notCompared?: object | null;
}
/** What stands in UAV-BOS. mission is empty if none is chosen any more */
export interface Drawing { mission: string; name: string; text: string; failed: boolean; isDrawn: boolean }
/** What the form sends */
export type Sent = Pick<SearchInput, 'place' | 'radius' | 'latest' | 'earliest' | 'what' | 'surroundings' | 'travel'>;
export interface Area { zone: 'first' | 'then' | 'rest'; distance: number; size: number; rings: Point[][] }
export interface Search {
    id: number; version: number; input: SearchInput; now: number; calculatedAt: number; nextAt: number; until: number; kind: 'land' | 'none'; report: { title: string; value: string; details: string[]; hints: string[]; basis: string[]; warnings: string[] };
    areas: Area[]; maxDistance: number; drawing: Drawing | null; handover: string;
}
export type Vehicle = 'bus' | 'tram' | 'underground' | 'train' | 'longDistance' | 'ferry' | 'other';
/** way: number of its way in the line. start: departure at the first stop of this way. leaves: at the nearest stop, which is "from" if it is not the one of the line. between: where it is now according to the timetable */
export interface Ride { id: number; way: number; start: number; leaves: number; ends: number; state: 'running' | 'next' | 'over'; from: string | null; changeFrom: string | null; between: Point | null; nextStop: string | null; nextAt: number | null; onDemand: boolean }
/** minute: after the start of the ride */
export interface WayStop { name: string; place: Point; minute: number }
/** The first way is the longest. reached: last stop of it that the person can have reached by now, 0: none */
export interface Line { id: string; name: string; vehicle: Vehicle; to: string; via: string | null; from: string; place: Point; metres: number; walk: number; changeFrom: string | null; onDemand: boolean; rides: Ride[]; ways: WayStop[][]; reached: number; isRunning: boolean }
export interface NearStop { id: number; name: string; place: Point; metres: number; walk: number; lines: string[] }
export interface Timetable { state: 'none' | 'loading' | 'ready' | 'old'; text: string; progress: number | null; firstDay: string | null; lastDay: string | null; problem: string | null }
export interface Rides { now: number; timetable: Timetable; problem: string | null; notes: string[]; result: { stops: NearStop[]; lines: Line[]; changes: Line[]; left: number; runningChanges: number; isCovered: boolean } | null; text: string }
export interface Place { name: string; place: Point }
export interface Mission { id: string; name: string }
export interface Drone { id: string; name: string; place: Point | null; battery: number | null; height: number | null; age: number | null }
export interface Settings { uavBosUrl: string; hasUavBosKey: boolean; maxDistance: number; stopDistance: number; loadsTimetable: boolean; unitName: string; timetable: Timetable }

/** Somebody else has changed or ended the search in the meantime */
export class Conflict extends Error {}

let onLogout = () => {};
export function setLogoutHandler(handler: () => void) { onLogout = handler; }

/** Throws an Error with a text for the user */
export async function request<T = void>(method: 'GET' | 'POST' | 'PUT' | 'DELETE', path: string, body?: unknown): Promise<T> {
    const abort = new AbortController();
    const timer = setTimeout(() => abort.abort(), 20000);
    let response: Response;
    let text: string;
    try {
        response = await fetch(`/api${path}`, {
            method, signal: abort.signal, cache: 'no-store', headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'landsuche' },
            ...(body === undefined ? {} : { body: JSON.stringify(body) })
        });
        text = await response.text();
    } catch {
        throw new Error('Keine Verbindung zum Server.');
    } finally {
        clearTimeout(timer);
    }
    let data: unknown = null;
    try { data = text ? JSON.parse(text) : null; } catch { /* handled below */ }
    if (response.ok) return data as T;
    if (response.status === 401) onLogout();
    if (response.status === 409) throw new Conflict((data as { error?: string } | null)?.error ?? 'Jemand anderes war schneller.');
    throw new Error((data as { error?: string } | null)?.error ?? `Der Server meldet einen Fehler (${response.status}).`);
}
export const get = <T>(path: string) => request<T>('GET', path);
export const post = <T = void>(path: string, body: unknown = {}) => request<T>('POST', path, body);
export const put = <T = void>(path: string, body: unknown = {}) => request<T>('PUT', path, body);
export const remove = (path: string) => request('DELETE', path);
