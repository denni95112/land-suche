// Pages of the demo in a real browser: node tests/ui/ui.js (needs PLAYWRIGHT = folder of the playwright package, .NET and the built pages)
'use strict';
const { spawn } = require('node:child_process');
const { mkdtempSync, rmSync } = require('node:fs');
const { tmpdir } = require('node:os');
const path = require('node:path');
const { chromium } = require(process.env.PLAYWRIGHT || 'playwright');

const base = 'http://127.0.0.1:5116';
const wait = ms => new Promise(done => setTimeout(done, ms));
let failures = 0;
const ok = (name, good, info = '') => { if (!good) failures++; console.log(good ? 'ok  ' : 'FAIL', name, good ? '' : info); };
async function until(name, check, seconds = 20) {
    let last;
    for (let i = 0; i < seconds * 5; i++) {
        try { last = await check(); if (last === true) return ok(name, true); } catch (error) { last = error.message; }
        await wait(200);
    }
    ok(name, false, String(last).slice(0, 300));
}

(async () => {
    const data = mkdtempSync(path.join(tmpdir(), 'landsuche-ui-'));
    const program = path.join(__dirname, '../../src/LandSearch.Server/bin/Debug/net10.0/Landsuche.dll');
    let server;
    const startServer = async () => {
        server = spawn('dotnet', [program, '--demo', `--data=${data}`, `--urls=${base}`], { stdio: 'ignore' });
        for (let i = 0; i < 60 && !(await fetch(`${base}/api/session`).catch(() => null)); i++) await wait(300);
    };
    await startServer();
    const browser = await chromium.launch();
    try {
        const context = await browser.newContext({ viewport: { width: 1400, height: 900 }, locale: 'de-DE', timezoneId: 'Europe/Berlin' });
        await context.route('https://tile.openstreetmap.org/**', route => route.fulfill({ contentType: 'image/svg+xml', body: '<svg xmlns="http://www.w3.org/2000/svg" width="256" height="256"/>' }));
        const page = await context.newPage();
        const problems = [];
        let quiet = false;
        page.on('pageerror', error => problems.push(error.message));
        page.on('console', message => { if (message.type() === 'error' && !quiet) problems.push(message.text()); });
        const side = () => page.innerText('.live-side');

        // ---- New search ----
        await page.goto(base);
        await until('asks for the place first', async () => /Tippe die Stelle auf der Karte an/.test(await side()));
        ok('proviso is named', /kein amtliches Suchgebiet/.test(await side()));
        await page.click('text=Suchgebiet zeigen');
        await until('place is missing', async () => /Tippe zuerst auf der Karte/.test(await side()));
        await page.mouse.click(1000, 450);
        await until('first tap only brings it closer', async () => /Tippe die Stelle jetzt genau an/.test(await side()) && (await page.locator('.map-seen').count()) === 0);
        await wait(500);
        await page.mouse.dblclick(1000, 450);
        await wait(600);
        ok('double tap only zooms', (await page.locator('.map-seen').count()) === 0);
        await page.mouse.click(1000, 450);
        await until('tap sets the place', async () => (await page.locator('.map-seen').count()) === 1);
        const marker = async () => (await page.locator('.map-seen').boundingBox()).x;
        const before = await marker();
        await page.mouse.click(1080, 450);
        await until('another tap corrects it', async () => Math.abs((await marker()) - before - 80) < 5);
        await page.click('text=Suchgebiet zeigen');
        await until('time is missing', async () => /Trage ein, wann/.test(await side()));
        await page.click('text=3 h');
        await page.click('text=Suchgebiet zeigen');
        await until('person is missing', async () => /Wähle, wer gesucht wird/.test(await side()));
        // Towns are found with the names of the stops
        await page.click('text=Stelle ändern');
        await page.fill('input[type=search]', 'musterfehn');
        await until('stops are found', async () => (await page.locator('.places li').count()) === 2);
        await page.click('.places >> text=Musterfehn, Hafen');
        await until('map goes there', async () => /Tippe die Stelle jetzt genau an/.test(await side()));
        await page.click('text=Beispiel nehmen');
        const began = Date.now();
        await page.click('text=Suchgebiet zeigen');
        await until('area is shown', async () => /Zuerst [\d,.]+ (km²|ha) absuchen/.test(await side()) && (await page.locator('.area-first').count()) > 0 && (await page.locator('.area-then').count()) > 0 && (await page.locator('.area-rest').count()) > 0);
        ok('quickly', Date.now() - began < 5000, Date.now() - began);
        ok('limit of the unit is on the map', (await page.locator('.most').count()) === 1);
        ok('tells when it changes', /Stand \d\d:\d\d Uhr\. Aktualisiert sich um \d\d:\d\d Uhr/.test(await side()));
        await page.click('text=So ist gerechnet');
        ok('basis', /194 Suchen nach „Person mit Demenz“/.test(await side()));

        // ---- Buses and trains ----
        await until('connections are listed', async () => /Bus und Bahn: \d+ Linien möglich/.test(await side()) && /Bus nach Musterstadt, Bahnhof/.test(await side()), 40);
        ok('lines are on the map', (await page.locator('.way-bus').count()) > 1);
        ok('stops are on the map', (await page.locator('.map-stop').count()) >= 3);
        ok('what still runs is told', /Jetzt noch unterwegs[^]*nächster Halt \d\d:\d\d/.test(await side()) && (await page.locator('.map-ride').count()) > 0);
        const many = await page.locator('.way-bus').count();
        await page.click('.line:has-text("nach Musterstadt, Bahnhof")');
        await until('chosen line shows its stops', async () => (await page.locator('.way li').count()) >= 4 && /\d\d:\d\d/.test(await page.locator('.way li').first().innerText()));
        await until('and is alone on the map', async () => (await page.locator('.map-stop.small').count()) >= 3 && (await page.locator('.way-bus').count()) < many);
        // Every ride has its own times
        const firstStop = () => page.locator('.way li').first().innerText();
        const chips = page.locator('.departures .chip');
        await chips.nth(0).click();
        const early = await firstStop();
        await chips.nth(1).click();
        await until('another ride shows its own times', async () => (await firstStop()) !== early && (await chips.nth(1).getAttribute('aria-pressed')) === 'true');
        await page.click('text=Zurück zum Suchgebiet');
        const runningAt = await page.locator('.running .link').first().innerText();
        await page.locator('.running .link').first().click();
        await until('tapped ride is the one that is shown', async () => runningAt === `ab ${await page.locator('.departures .chip[aria-pressed=true]').innerText()}`);
        await page.click('text=Zurück zum Suchgebiet');
        await until('all lines again', async () => (await page.locator('.way-bus').count()) >= many - 1 && (await page.locator('.way li').count()) === 0);
        await page.click('summary:has-text("Mit einmal Umsteigen")');
        await until('train after a change', async () => /Zug nach Musterburg Hbf\s*Umstieg aus 901/.test(await side()));
        await page.click('summary:has-text("Haltestellen in der Nähe")');
        ok('stops with their distance', /Musterdorf, Schule, \d+ m/.test(await side()));

        // ---- Changes ----
        await page.click('text=Angaben ändern');
        ok('form keeps the input', (await page.inputValue('#what')) === 'dementia');
        await page.click('text=auf dem Land');
        await page.selectOption('#travel', 'bike');
        await page.click('text=Neu rechnen');
        await until('assumption for a bicycle is told', async () => /Fahrrad gibt es keine brauchbare Statistik/.test(await side()));
        await page.click('text=Angaben ändern');
        await page.selectOption('#what', 'walker');
        ok('question only where it matters', (await page.locator('text=auf dem Land').count()) === 0);
        await page.selectOption('#travel', 'foot');
        await page.click('text=Neu rechnen');
        await until('walker', async () => /Wandernde/.test(await side()) && !/Fahrrad gibt/.test(await side()));
        // Another workplace sees the same
        const second = await context.newPage();
        await second.goto(base);
        await until('second workplace', async () => /Wandernde/.test(await second.innerText('.live-side')));
        await page.click('text=Angaben ändern');
        await second.click('text=Angaben ändern');
        await second.selectOption('#what', 'child');
        await second.click('text=Neu rechnen');
        await until('change of the other one is told', async () => /Jemand hat die Angaben inzwischen/.test(await page.innerText('main')) && /Kind oder Jugendliche/.test(await side()));
        await second.click('text=Suche beenden');
        await second.click('text=Für alle beenden');
        await until('end is told', async () => /Die Suche wurde beendet/.test(await page.innerText('main')) && /Tippe die Stelle/.test(await side()));
        ok('old place is gone', (await page.locator('.map-seen').count()) === 0 && (await page.locator('.way-bus').count()) === 0);
        await page.click('text=Wieder öffnen');
        await until('opened again', async () => /Kind oder Jugendliche/.test(await side()));
        await second.close();

        // ---- Slow and failing answers ----
        quiet = true;
        await page.route('**/api/rides', route => route.fulfill({ status: 500, json: { error: 'Fehler' } }));
        await page.click('text=Angaben ändern');
        await page.click('text=6 h');
        await page.click('text=Neu rechnen');
        await until('failed connections are told', async () => /Verbindungen lassen sich gerade nicht laden/.test(await side()), 15);
        await page.click('text=Text für die Leitstelle');
        ok('and in the text', /Bus und Bahn: noch nicht geprüft/.test(await page.inputValue('.handover')));
        await page.unroute('**/api/rides');
        await until('they come again', async () => /Linien möglich/.test(await side()));
        await page.route('**/api/rides', async route => { await wait(5000); await route.continue().catch(() => {}); });
        await page.click('text=Angaben ändern');
        await page.click('text=3 h');
        await page.click('text=Neu rechnen');
        await wait(1500);
        ok('area does not wait for the connections', /absuchen/.test(await side()) && !/Neue Suche/.test(await side()));
        await page.unroute('**/api/rides');
        // The answer to the own change is slow: nobody else has changed anything
        await page.route('**/api/search', async route => { if (route.request().method() === 'PUT') { const answer = await route.fetch(); await wait(6000); await route.fulfill({ response: answer }).catch(() => {}); } else await route.continue().catch(() => {}); });
        await page.click('text=Angaben ändern');
        await page.click('text=12 h');
        await page.click('text=Neu rechnen');
        await wait(8000);
        ok('own change is not told as one of somebody else', !/Jemand hat/.test(await page.innerText('main')) && /absuchen/.test(await side()));
        await page.unroute('**/api/search');
        const change = async hours => { await page.click('text=Angaben ändern'); await page.click(`text=${hours} h`); await page.click('text=Neu rechnen'); };
        // Drones are only an extra
        await page.route('**/api/drones', async route => { await wait(9000); await route.continue().catch(() => {}); });
        await wait(4500);
        await change(6);
        await until('slow drones do not keep the form open', async () => /absuchen/.test(await side()) && !/Angaben ändern[^]*Abbrechen/.test(await side()), 4);
        await page.unroute('**/api/drones');
        // The server has it, but its answer is lost
        await page.route('**/api/search', async route => { if (route.request().method() === 'PUT') { await route.fetch(); await route.abort(); } else await route.continue().catch(() => {}); });
        await change(3);
        await until('lost answer: the form closes by itself', async () => /absuchen/.test(await side()) && (await page.locator('text=Neu rechnen').count()) === 0, 12);
        ok('and nobody else is blamed', !/Jemand hat/.test(await page.innerText('main')));
        await page.unroute('**/api/search');
        // Saved, but the new area does not come
        await page.route('**/api/search', async route => { if (route.request().method() === 'GET') await route.fulfill({ status: 500, json: { error: 'Fehler' } }); else await route.continue(); });
        await change(12);
        await until('old area is marked', async () => /Gespeichert\. Das neue Gebiet ist noch nicht geladen, gezeigt ist noch das alte/.test(await side()));
        await page.unroute('**/api/search');
        await until('until the new one is there', async () => !/noch nicht geladen/.test(await side()) && /absuchen/.test(await side()));
        quiet = false;
        await until('connections are there', async () => /Linien möglich/.test(await side()));

        // Ended before the new area has come: a new search must be possible
        const put = () => page.evaluate(async () => { await fetch('/api/search', { method: 'DELETE', headers: { 'X-Requested-With': 'test' } }); });
        await page.route('**/api/search', async route => { if (route.request().method() === 'GET') await route.fulfill({ status: 500, json: { error: 'Fehler' } }); else await route.continue(); });
        quiet = true;
        await change(6);
        await wait(1500);
        ok('text is marked as old', /ACHTUNG, VERALTET/.test(await page.locator('.handover').inputValue()));
        await put();
        await page.unroute('**/api/search');
        await until('form for a new search is there', async () => /Neue Suche/.test(await side()) && !/noch nicht geladen/.test(await side()));
        await page.click('text=Wieder öffnen');
        await until('search is back', async () => /absuchen/.test(await side()));
        // A failed save of a small change is not taken for saved
        await page.click('text=Angaben ändern');
        await page.route('**/api/search', async route => { if (route.request().method() === 'PUT') await route.fulfill({ status: 500, json: { error: 'Fehler' } }); else await route.continue().catch(() => {}); });
        await page.fill('#time', (time => time.slice(0, -1) + (time.endsWith('0') ? '1' : '0'))(await page.inputValue('#time')));
        await page.click('text=Neu rechnen');
        await wait(6000);
        ok('failed save keeps the form open', (await page.locator('text=Neu rechnen').count()) === 1);
        await page.unroute('**/api/search');
        // Lost answer, then something else is entered
        await page.route('**/api/search', async route => { if (route.request().method() === 'PUT') { await route.fetch(); await route.abort(); } else await route.continue().catch(() => {}); });
        await page.click('text=12 h');
        await page.click('text=Neu rechnen');
        await wait(300);
        await page.selectOption('#what', 'walker');
        await until('later entry stays open', async () => /Die vorige Änderung ist gespeichert/.test(await page.innerText('main')) && (await page.inputValue('#what')) === 'walker', 12);
        await page.unroute('**/api/search');
        await page.selectOption('#what', 'child');
        await page.click('button:text-is("Neu rechnen")');
        await until('and can be saved', async () => /absuchen/.test(await side()) && !/Jemand hat/.test(await page.innerText('main')));
        quiet = false;
        // Typed by hand, the year comes digit by digit
        await page.click('text=Angaben ändern');
        await page.locator('#time').click({ position: { x: 14, y: 22 } });
        await page.keyboard.type('12292026'); // month first, as this browser shows it
        ok('typed date is kept', (await page.inputValue('#time')).startsWith('2026-12-29T'), await page.inputValue('#time'));
        ok('no invalid date', !/Invalid/.test(await side()));
        await page.click('text=Abbrechen');

        // ---- A device with another time zone ----
        const abroad = await browser.newContext({ viewport: { width: 1400, height: 900 }, locale: 'en-GB', timezoneId: 'America/New_York' });
        const other = await abroad.newPage();
        await other.goto(base);
        await until('German time everywhere', async () => { const stand = text => /Stand (\d\d:\d\d) Uhr\. Aktualisiert/.exec(text)?.[1]; const here = stand(await side()); return Boolean(here) && here === stand(await other.innerText('.live-side')); });
        await page.click('text=Angaben ändern');
        await other.click('text=Angaben ändern');
        ok('also in the form', (await page.inputValue('#time')) === (await other.inputValue('#time')) && (await page.inputValue('#time')) !== '', await other.inputValue('#time'));
        await other.fill('#time', '2026-07-01T12:00');
        const winter = await other.inputValue('#time');
        ok('time is kept as it was typed', winter === '2026-07-01T12:00', winter);
        await page.click('text=Abbrechen');
        await abroad.close();

        // ---- Text and settings ----
        await until('connections are back', async () => /Linien möglich/.test(await side()));
        if (!(await page.locator('.handover').isVisible())) await page.click('text=Text für die Leitstelle');
        await until('text for the control centre', async () => /Zuletzt gesehen: .*kein amtliches Suchgebiet.*Bus 901 nach/s.test(await page.inputValue('.handover')));
        await page.click('.app-nav a[href="/einstellungen"]');
        await page.waitForSelector('#maxDistance');
        ok('timetable is told', /Fahrplan bis \d\d\.\d\d\.\d{4}/.test(await page.innerText('main')));
        await page.fill('#maxDistance', '0.9');
        await page.locator('form:has(#maxDistance) button').click();
        await until('settings are kept', async () => /Gespeichert/.test(await page.innerText('main')));
        await page.click('.app-nav a[href="/"]');
        await until('limit counts and is told', async () => /Höchstentfernung von 900 m/.test(await side()));

        // ---- Drawing into UAV-BOS (in the demo nothing leaves the computer) ----
        await page.click('text=In UAV-BOS zeichnen');
        await until('mission is offered', async () => (await page.locator('#mission option').count()) === 2);
        await page.locator('button:text-is("Zeichnen")').click();
        await until('drawn with its time', async () => /Gezeichnet, Stand \d\d:\d\d Uhr\. Wird um \d\d:\d\d Uhr erneuert/.test(await side()));
        await page.click('text=Nicht mehr zeichnen');
        await until('not any more', async () => (await page.locator('summary:text-is("In UAV-BOS zeichnen")').count()) === 1);
        await until('another mission can be chosen at once', async () => (await page.locator('#mission option').count()) === 2);

        // ---- The map stays where somebody has zoomed to ----
        const scale = () => page.innerText('.leaflet-control-scale-line');
        const wide = await scale();
        for (let i = 0; i < 3; i++) { await page.click('.leaflet-control-zoom-in'); await wait(400); }
        const near = await scale();
        await wait(9000);
        ok('zoom stays', near !== wide && (await scale()) === near, `${wide} ${near} ${await scale()}`);
        await page.click('text=Alles zeigen');

        // ---- Every size ----
        for (const width of [360, 390, 820, 1280]) {
            await page.setViewportSize({ width, height: 800 });
            await wait(400);
            for (const address of ['/', '/einstellungen', '/ueber', '/changelog']) {
                await page.goto(base + address);
                await wait(900);
                const over = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
                ok(`${width} px: ${address}`, over <= 0, over);
            }
        }
        await page.setViewportSize({ width: 390, height: 844 });
        await page.goto(base);
        await until('map comes first on a phone', async () => (await page.locator('.map').boundingBox()).y < 330);
        await page.click('text=Angaben ändern');
        await page.click('text=Stelle ändern');
        await until('the map is in sight for the tap', async () => { const box = await page.locator('.map').boundingBox(); return box.y > -20 && box.y < 400; });
        await page.click('text=Abbrechen');
        await page.setViewportSize({ width: 1400, height: 900 });

        // ---- Without the server ----
        quiet = true;
        server.kill('SIGKILL');
        await until('no connection is told', async () => /Keine Verbindung zum Server/.test(await page.innerText('main')), 10);
        await until('the area is old', async () => /nichts mehr aktualisiert/.test(await page.innerText('main')) && /veraltet/.test(await side()), 40);
        await startServer();
        await until('goes on by itself', async () => !/Keine Verbindung/.test(await page.innerText('main')) && /absuchen/.test(await side()), 40);
        quiet = false;
        // What UAV-BOS says must be seen without opening anything, also after the end of the search
        await page.route('**/api/drawing', route => route.fulfill({ json: { mission: '', name: '', text: 'Ein altes Suchgebiet steht noch in UAV-BOS.', failed: true } }));
        await page.dblclick('text=Suche beenden');
        await wait(500);
        ok('double tap does not end it', /Suche beenden/.test(await side()));
        await page.click('text=Suche beenden');
        await page.click('text=Für alle beenden');
        await until('ended', async () => /Neue Suche/.test(await side()));
        await until('old area in UAV-BOS is told', async () => /UAV-BOS: Ein altes Suchgebiet steht noch/.test(await page.innerText('.notices')));
        ok('no errors in the pages', problems.length === 0, problems.join(' | '));
    } finally {
        await browser.close();
        server.kill('SIGKILL');
        rmSync(data, { recursive: true, force: true });
    }
    console.log('failures', failures);
    process.exit(failures ? 1 : 0);
})().catch(error => { console.error('ABORT', error); process.exit(1); });
