> [!WARNING]
> **Beta: noch nicht für den Einsatz gedacht.** Bitte testet das Programm bei Diensten und Übungen. Es gibt keine Garantie, dass es fehlerfrei läuft oder dass die Zahlen stimmen.

# Land-Suche

Suchhilfe für die Drohnengruppe: Wo wird eine vermisste Person an Land zuerst gesucht, und mit welchem Bus oder Zug kann sie weggefahren sein? Für ganz Deutschland.

**Beta, in Erprobung.** In einem Einsatz war das Programm noch nicht.

1. Auf der Karte antippen, wo die Person zuletzt war (oder Ort und Haltestelle suchen)
2. Uhrzeit, und wer gesucht wird, zum Beispiel Person mit Demenz oder Kind
3. Das Programm zeigt, was zuerst und was danach abgesucht wird, nie weiter als eure Höchstentfernung
4. Darunter stehen alle Busse und Bahnen, die die Person laut Fahrplan erreicht haben kann. Was noch unterwegs ist, steht oben, mit dem nächsten Halt. Ein Tipp zeigt die Linie auf der Karte
5. Auf Klick steht das Suchgebiet in einer Mission in UAV-BOS

- [Grundlagen: Zahlen, Quellen, Grenzen](docs/GRUNDLAGEN.md)

> **Nur eine erste Einschätzung.** Die Entfernungen sind Statistik. Etwa die Hälfte der Personen wird außerhalb der gestrichelten Linie („danach“) gefunden, zwei von zehn auch außerhalb der gepunkteten. Es entscheidet die Einsatzleitung.

## Einstellungen
| | Vorgabe |
|---|---|
| Höchste Entfernung von der letzten Stelle | 10 km |
| Haltestellen suchen bis | 1.500 m |
| Fahrplan | von Hand laden (285 MB, gilt etwa 30 Tage), auf Wunsch jede Woche von selbst |

Karte der Gewässer und (einmal geladen) der Fahrplan liegen auf dem Gerät. Ohne Internet fehlen dann nur die Kartenbilder im Hintergrund und die Verbindung zu UAV-BOS.

## Installieren
Am einfachsten mit [drohnen-programme](https://github.com/denni95112/drohnen-programme): Dort wählst du aus, welche der vier Programme auf dem Rechner laufen sollen. Es richtet sie als Dienst ein und kümmert sich um Updates.

Von Hand geht es auch: Paket unter „Releases“ laden, entpacken, `LIESMICH.txt` lesen. Danach im Browser `http://<Rechner>:5110` öffnen, ein Passwort festlegen und unter „Einstellungen“ Adresse und Key von UAV-BOS eintragen.

## Für Entwickler
.NET SDK 10 und Node ab 22.

```sh
cd web && npm ci && npm run build && cd ..          # Oberfläche nach src/LandSearch.Server/wwwroot
dotnet run --project src/LandSearch.Server -- --demo    # Vorführung mit erfundener Drohne und erfundenen Bussen: http://localhost:5110
dotnet test                                         # Rechnung und Server mit nachgebautem UAV-BOS
node tests/ui/ui.js                                 # Oberfläche im Browser prüfen (Playwright)
cd web && npm run dev                               # Oberfläche mit sofortiger Aktualisierung
```

`src/LandSearch.Core` rechnet Fußweg, Flächen und Verbindungen, `tools/karte` baut die Karte von Wasser und Wald.

**Neue Version:** Nummer in `Directory.Build.props` erhöhen, Abschnitt mit „Neu“, „Geändert“, „Behoben“ in `CHANGELOG.md` ergänzen (steht auch im Programm und im Release), dann `git tag 0.2.0-beta.2` und den Tag pushen. GitHub testet, baut die Pakete und legt das Release an, mit `-beta` im Namen als Vorabversion.

**Keine echten Einsatzdaten einchecken** und keine in Fehlermeldungen schreiben: Positionen, Namen und Zugänge bleiben außerhalb.

## Aufbau
| Ordner | Inhalt |
|---|---|
| `src/LandSearch.Core` | Personengruppen, Fußweg, Flächen, Fahrplan, Verbindungen und Texte. Ohne Server nutzbar |
| `src/LandSearch.Server` | Server, Schnittstelle, Laden des Fahrplans, Verbindung zu UAV-BOS |
| `web/` | Seiten in Vue 3 |
| `tools/karte` | baut die Karte von Wasser und Wald (`deutschland.bin`) |
| `tests/` | `dotnet test`, Oberfläche mit `node tests/ui/ui.js` |

Karte, Gewässer, Wald und Brücken: © OpenStreetMap-Mitwirkende, [ODbL 1.0](https://opendatacommons.org/licenses/odbl/1-0/). Fahrplan: DELFI e.V. über [gtfs.de](https://gtfs.de), [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/deed.de). Entfernungen: [The U.K. Missing Person Behaviour Study](https://tcsr.org.uk/media/kushuk1a/uk-missing-person-behaviour-study-2011.pdf), Centre for Search Research, 2011.

## Die anderen Programme
- [Drohnen Flugzeit Kalkulation](https://github.com/denni95112/drohnen-flugzeit-kalkulation): Wann muss die Drohne umkehren? Akku, Wind und Umkehrgrenze live auf der Karte
- [Gewässer-Drift](https://github.com/denni95112/gewaesser-drift): Wo treibt eine Person oder ein Gegenstand? Kanäle, Tideems, Dollard und Emsmündung
- [Abgesucht-Karte](https://github.com/denni95112/abgesucht-karte): Was haben die Kameras der Drohnen schon gesehen, und wo ist noch eine Lücke?

## Lizenz
[MIT](LICENSE). Fremde Bestandteile stehen in [LIZENZEN.txt](packaging/LIZENZEN.txt), Datenquellen weiter oben.
