<script setup lang="ts">
import { ref } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { post } from '../api';
import { loadSession, session } from '../session';
import { message } from '../text';

const route = useRoute();
const router = useRouter();
const password = ref('');
const again = ref('');
const problem = ref('');
const busy = ref(false);

async function submit() {
    if (!session.setUp && password.value !== again.value) {
        problem.value = 'Die beiden Passwörter sind verschieden.';
        return;
    }
    busy.value = true;
    try {
        const first = !session.setUp;
        await post(first ? '/setup' : '/login', { password: password.value });
        await loadSession();
        const target = typeof route.query.nach === 'string' && route.query.nach.startsWith('/') && !route.query.nach.startsWith('//') ? route.query.nach : '/';
        await router.push(first ? '/einstellungen' : target);
    } catch (error) {
        problem.value = message(error);
        await loadSession().catch(() => {});
    } finally {
        busy.value = false;
    }
}
</script>

<template>
    <main class="solo">
        <section class="solo-box">
            <h1>Land-Suche</h1>
            <p v-if="!session.setUp">Willkommen. Lege zuerst das Passwort für eure Einheit fest. Alle Arbeitsplätze melden sich damit an.</p>
            <form class="stack" @submit.prevent="submit">
                <input type="text" name="username" value="Einheit" autocomplete="username" hidden>
                <div class="field">
                    <label for="password">{{ session.setUp ? 'Passwort' : 'Neues Passwort (mindestens 8 Zeichen)' }}</label>
                    <input id="password" v-model="password" type="password" :autocomplete="session.setUp ? 'current-password' : 'new-password'" :minlength="session.setUp ? undefined : 8" required autofocus>
                </div>
                <div v-if="!session.setUp" class="field">
                    <label for="again">Passwort wiederholen</label>
                    <input id="again" v-model="again" type="password" autocomplete="new-password" required>
                </div>
                <p v-if="problem" class="note note-stop" role="alert">{{ problem }}</p>
                <button type="submit" class="btn btn-primary btn-big" :disabled="busy">{{ session.setUp ? 'Anmelden' : 'Passwort festlegen' }}</button>
            </form>
        </section>
    </main>
</template>
