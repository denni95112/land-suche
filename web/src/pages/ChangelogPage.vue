<script setup lang="ts">
import SiteFooter from '../components/SiteFooter.vue';
import { session } from '../session';
import source from '../../../CHANGELOG.md?raw';

/** The same text as on GitHub: "## version (date)", "### Neu", lists and paragraphs */
interface Group { title: string; items: string[] }
interface Version { version: string; date: string; notes: string[]; groups: Group[] }
const versions: Version[] = [];
for (const line of source.split('\n')) {
    const head = /^## (\S+)(?: \((.+)\))?/.exec(line);
    const now = versions[versions.length - 1];
    if (head) versions.push({ version: head[1]!, date: head[2] ?? '', notes: [], groups: [] });
    else if (!now || !line.trim()) continue;
    else if (line.startsWith('### ')) now.groups.push({ title: line.slice(4), items: [] });
    else if (line.startsWith('- ')) (now.groups[now.groups.length - 1] ?? now.groups[now.groups.push({ title: 'Neu', items: [] }) - 1]!).items.push(line.slice(2));
    else now.notes.push(line);
}
/** Only what we write ourselves: **strong** and [text](address) */
const parts = (text: string) => text.split(/(\*\*[^*]+\*\*|\[[^\]]+\]\(https:[^)]+\))/).filter(Boolean).map(part => {
    const link = /^\[([^\]]+)\]\((https:[^)]+)\)$/.exec(part);
    return link ? { text: link[1]!, href: link[2]!, strong: false } : part.startsWith('**') ? { text: part.slice(2, -2), href: '', strong: true } : { text: part, href: '', strong: false };
});
</script>

<template>
    <main class="page changelog">
        <div>
            <h1>Changelog</h1>
            <p class="sub">Alle Änderungen der App. Installiert ist Version {{ session.version }}.</p>
        </div>
        <section v-for="entry in versions" :key="entry.version" class="card">
            <div class="list-head">
                <h2>Version {{ entry.version }}</h2>
                <span class="sub">{{ entry.date }}</span>
            </div>
            <div v-if="entry.notes.length" class="pad stack">
                <p v-for="note in entry.notes" :key="note"><template v-for="(part, i) in parts(note)" :key="i"><a v-if="part.href" :href="part.href" target="_blank" rel="noopener noreferrer">{{ part.text }}</a><strong v-else-if="part.strong">{{ part.text }}</strong><template v-else>{{ part.text }}</template></template></p>
            </div>
            <div v-for="group in entry.groups" :key="group.title" class="pad">
                <h3>{{ group.title }}</h3>
                <ul><li v-for="item in group.items" :key="item"><template v-for="(part, i) in parts(item)" :key="i"><a v-if="part.href" :href="part.href" target="_blank" rel="noopener noreferrer">{{ part.text }}</a><strong v-else-if="part.strong">{{ part.text }}</strong><template v-else>{{ part.text }}</template></template></li></ul>
            </div>
        </section>
    </main>
    <SiteFooter />
</template>
