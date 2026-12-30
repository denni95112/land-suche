<script setup lang="ts">
import { ref, watchEffect } from 'vue';
import { useRoute } from 'vue-router';
import AppNav from './components/AppNav.vue';
import { notice } from './router';
import { session } from './session';

const route = useRoute();
const failed = ref(false);
window.addEventListener('display-failed', () => { failed.value = true; });
const reload = () => window.location.reload();
watchEffect(() => { document.title = failed.value ? 'Anzeige ausgefallen' : `${route.meta.title ?? 'Suche'} – Land-Suche`; });
</script>

<template>
    <main v-if="failed" class="page">
        <div class="note note-stop stack" role="alert">
            <p>Anzeige ausgefallen. Was hier stand, gilt nicht mehr.</p>
            <div><button type="button" class="btn" @click="reload">Seite neu laden</button></div>
        </div>
    </main>
    <template v-else>
        <AppNav v-if="session.loggedIn" />
        <p v-if="session.demo" class="demo-note"><strong>Vorführung</strong> mit erfundener Drohne, ohne UAV-BOS</p>
        <div v-if="notice" class="page-notes"><p class="note note-stop" role="alert">{{ notice }}</p></div>
        <RouterView />
    </template>
</template>
