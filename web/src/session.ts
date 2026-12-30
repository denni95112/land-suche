import { reactive } from 'vue';
import { get, type Session } from './api';

/** Who is here? Loaded before the first page is shown */
export const session = reactive<Session>({ version: '', demo: false, setUp: true, loggedIn: false, hasUpdate: false });

export async function loadSession() {
    Object.assign(session, await get<Session>('/session'));
}
