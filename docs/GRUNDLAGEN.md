# Grundlagen

## Entfernungen
Quelle ist [The U.K. Missing Person Behaviour Study](https://tcsr.org.uk/media/kushuk1a/uk-missing-person-behaviour-study-2011.pdf) (Centre for Search Research, August 2011). Sie nennt je Personengruppe, wie weit vom letzten bekannten Ort die Vermissten gefunden wurden, in Luftlinie.

**Warum diese Studie:** Sie ist frei zugänglich, trennt Ort und Land, und Großbritannien ist uns ähnlicher als die Wildnis in den USA. Eine deutsche Statistik habe ich nicht gefunden. Die bekanntere Sammlung ISRID (Koester) steht vollständig nur im Buch. Der eine Wert, den ich vergleichen konnte, passt: Demenz, flaches Land, 50 % bei 0,6 Meilen (1,0 km), 95 % bei 5,8 Meilen (9,3 km) ([Vortrag Koester 2025](https://www.alpine-rescue.org/system/production/article/documents/file/005/312/a4507c99bbf7f6ade0b44cd1068b2354b42ae1dd3748ad1612445944f372f92c/20251009-1130-ICAR_2025_LPB_Koester.pdf)).

| Gruppe | Suchen | 3 von 10 bis | 5 von 10 bis | 8 von 10 bis |
|---|---|---|---|---|
| Demenz, im Ort | 194 | 0,5 km | 1,7 km | 5,0 km |
| Demenz, auf dem Land | | 0,7 km | 1,2 km | 5,2 km |
| Kind bis 16, im Ort | 113 | 0,6 km | 1,1 km | 5,0 km |
| Kind bis 16, auf dem Land | | 0,3 km* | 0,6 km* | 2,0 km |
| Seelische Not, Suizidgefahr | 457 | 0,5 km | 1,0 km | 5,4 km |
| Psychische Erkrankung | 63 | 0,5 km | 1,0 km | 7,8 km |
| Geistige Behinderung, Autismus | 37 | 0,5 km* | 1,7 km* | 10 km |
| Andere verwirrte Person, im Ort | 83 | 0,2 km* | 0,7 km* | 9,4 km |
| Andere verwirrte Person, auf dem Land | | 0,9 km* | 1,7 km* | 3,6 km |
| Wandernde, allein | 132 | 1,5 km | 3,0 km | 6,1 km |
| Unbekannt | 29 | 1,0 km* | 2,4 km* | 9,9 km |

\* zwischen zwei Werten der Studie gerade verbunden. „Suchen“ gilt für die ganze Gruppe, bei den Entfernungen fehlt ein Teil der Fälle.

**Annahmen von mir, nicht aus der Studie:**
- „Autismus“ ist der Gruppe „Developmental Problems“ zugeordnet.
- Bei Kindern gelten „im Ort“ die Werte für alles außer Farmland.
- Bei Wandernden gelten die Werte für allein gehende Männer, weil sie größer sind.
- Mit dem Fahrrad: dreifache Entfernung. Dafür gibt es keine brauchbaren Zahlen, das steht auch auf der Seite.

## Tempo
Luftlinie, absichtlich zu schnell: Demenz, Kind und verwirrte Personen 5,0 km/h, geistige Behinderung 5,4 km/h, andere 6,1 km/h, langsam 2,9 km/h, Fahrrad 18 km/h. Wer langsamer ist, bleibt im Gebiet.

## Karte
Wasser, Wald und Brücken aus OpenStreetMap in Zellen von etwa 25 m (`tools/karte`).
- **Breites Wasser** ab etwa 100 m ist nicht zu durchqueren.
- **Schmales Wasser** (Kanäle, Flüsse) kostet viel Zeit, ist aber keine Grenze. Fehlt in der Karte eine Brücke, wird das andere Ufer so nicht ausgeschlossen.
- **Tunnel** und **Fähren bis 3 km** zählen wie Brücken, auch wenn eine Fähre nachts nicht fährt.
- **Brücken weit weg:** Der Fußweg wird mindestens 30 km weit verfolgt. Bleibt ein Ufer trotzdem unerreichbar, steht das auf der Seite.
- **Das Watt zählt als Wasser.** Die Karte kennt nur das Hochwasser. An der Nordsee steht ein Hinweis dabei.
- Bäche und Gräben zählen nicht. Wege, Steigungen, Zäune und Autobahnen sind nicht berücksichtigt, sie würden das Gebiet nur kleiner machen.
- **Gegenprobe:** Von 695.000 Haltestellen in Deutschland liegen 200 auf breitem Wasser. In der Stichprobe sind das Fähranleger, Uferstraßen und Teiche.
- Jenseits der Grenze fehlen Wasser und Wald, dort ist alles Land.

## Bus und Bahn
Fahrplan für ganz Deutschland von [gtfs.de](https://gtfs.de/en/feeds/) aus Daten des DELFI e.V., jede Woche neu, gültig etwa 30 Tage. Rund 2 Millionen Fahrten und 44 Millionen Halte werden beim Laden in eine Datei von 170 MB umgerechnet, auf einem PC in 13 Sekunden (auf dem Pi noch nicht gemessen).

Eine Fahrt zählt, wenn die Person die Haltestelle zu Fuß bis **zehn Minuten nach** der Abfahrtszeit erreichen kann (Verspätung) und die Abfahrt höchstens 30 Minuten in der Zukunft liegt. Umsteigen: einmal, bis 250 m Weg, zu und von Zügen bis 600 m, mindestens zwei Minuten. Der vorige Fahrplan bleibt neben dem neuen liegen, sonst fehlten nach einem Wechsel die Fahrten vom Vorabend.

**Grenzen:** Keine echten Verspätungen und Ausfälle. Kein zweites Umsteigen. Nur die ersten 24 Stunden nach der letzten Sichtung. Zwischen den Haltestellen ist die Linie gerade gezeichnet. Fahren Busse einer Linie verschieden, steht jeder Weg einzeln da. Taxi, Mitfahren und Auto sind nicht enthalten.

## Akkus
Eine Ladung der M30T reicht grob für 0,34 km²: Wärmebild in 50 m Höhe, 42 m breites Bild mit 15 % Überlappung, 8 m/s, 20 Minuten über dem Gebiet. Anflug, Wind und Hindernisse kommen dazu.
