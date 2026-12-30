<script setup lang="ts">
import SiteFooter from '../components/SiteFooter.vue';
import { COFFEE, GITHUB, MAIL, OWNER, PROJECTS, WEBSITE, ich } from '../programm';
import { session } from '../session';
import license from '../../../LICENSE?raw';

/** "MIT License", then who, then the terms */
const [, holder, ...terms] = license.trim().split(/\n\s*\n/);
</script>

<template>
    <main class="page about">
        <div class="page-title">
            <div>
                <h1>Über die App</h1>
                <p class="sub">{{ ich.name }}, Version {{ session.version }}</p>
            </div>
            <RouterLink to="/changelog" class="btn">Changelog ansehen</RouterLink>
        </div>

        <section class="card list">
            <h2 class="list-head">Projekt und Kontakt</h2>
            <dl class="contact">
                <div><dt>Autor</dt><dd>{{ OWNER }}</dd></div>
                <div><dt>Website</dt><dd><a :href="WEBSITE" target="_blank" rel="noopener noreferrer">open-drone-tools.de</a></dd></div>
                <div><dt>E-Mail</dt><dd><a :href="`mailto:${MAIL}`">{{ MAIL }}</a></dd></div>
                <div><dt>GitHub</dt><dd><a :href="GITHUB" target="_blank" rel="noopener noreferrer">@denni95112</a></dd></div>
                <div><dt>Fehler melden</dt><dd><a :href="`${GITHUB}/${ich.repo}/issues`" target="_blank" rel="noopener noreferrer">auf GitHub, bitte ohne Einsatzdaten</a></dd></div>
                <div><dt>Spende</dt><dd><a :href="COFFEE" target="_blank" rel="noopener noreferrer">Projekt unterstützen</a></dd></div>
            </dl>
        </section>

        <section class="card list">
            <h2 class="list-head">Verwandte Projekte</h2>
            <div v-for="project in PROJECTS" :key="project.repo" class="row">
                <div>
                    <strong>{{ project.name }}</strong>
                    <p class="sub">{{ project.repo === ich.repo ? 'Diese App: ' : '' }}{{ project.text }}</p>
                </div>
                <a :href="`${GITHUB}/${project.repo}`" target="_blank" rel="noopener noreferrer" class="btn btn-small" :aria-label="`${project.name} auf GitHub`">Auf GitHub</a>
            </div>
        </section>

        <section class="card pad stack">
            <h2>Daten und Quellen</h2>
            <p class="sub">{{ ich.credits }}</p>
        </section>

        <section class="card pad">
            <details>
                <summary>Lizenz: MIT License</summary>
                <div class="prose" lang="en"><p>{{ holder }}</p><p v-for="part in terms" :key="part">{{ part }}</p></div>
                <p class="hint">Software und Schriften anderer stehen in der Datei LIZENZEN.txt im Ordner des Programms.</p>
            </details>
        </section>
    </main>
    <SiteFooter />
</template>
