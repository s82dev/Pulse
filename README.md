# Pulse

Ein kleines Tuning-Tool für Windows 11: Live-Anzeigen für CPU, GPU und RAM, umkehrbare Booster und ein sparsames Crosshair. Läuft ohne Admin-Rechte und ohne Installation.

*A small, reversible performance tool for Windows 11 with live CPU/GPU/RAM gauges and a crosshair overlay. The interface is in German.*

[![Pulse herunterladen](docs/download.svg)](https://github.com/s82dev/Pulse/releases/latest/download/Pulse.exe)

Für Windows 11, rund 170 KB. [Projektseite](https://s82dev.github.io/Pulse/) · [Alle Versionen](https://github.com/s82dev/Pulse/releases)

![Cockpit mit Rundinstrumenten für CPU, GPU und RAM](docs/cockpit.svg)

*Gezeichnet mit Beispielwerten, kein Screenshot.*

## Loslegen

1. `Pulse.exe` herunterladen und in einen eigenen Ordner legen. Pulse speichert seine Sicherungen daneben im Ordner `data`.
2. Doppelklick auf `Pulse.exe`.
3. Modus wählen und auf „Einschalten“ klicken. Danach das Spiel neu starten.

Zum Entfernen erst „Alles zurücksetzen“ klicken, dann den Ordner löschen.

## Was es kann

- **Cockpit:** Auslastung von CPU, GPU und RAM, dazu GPU-Temperatur und Grafikspeicher. GPU-Werte gibt es nur für NVIDIA-Karten.
- **Zwei Modi:** „Kühl und konstant“ oder „Maximale Leistung“.
- **Booster:** Leistungsmodus, Spielmodus, Xbox-Aufnahme, Fenster-Spiele, variable Bildrate, Hintergrund-Apps bremsen, Mausbeschleunigung, Shift-Popup, Animationen und Transparenz.
- **Netz:** testet WLAN oder LAN, sagt in einfachen Worten, was bremst, und pausiert auf Wunsch die WLAN-Suche von Windows. Der Test lädt von Cloudflare, aber nur, wenn du ihn startest.
- **Spiele:** legt pro Spiel fest, dass Windows den starken Grafikchip nimmt.
- **Crosshair:** fünf Formen, freie Farbwahl, an und aus mit Strg+Alt+X. Läuft als eigenes kleines Programm (rund 12 MB RAM) und kann anbleiben, wenn Pulse zu ist.
- **RAM und Autostart:** zeigt, was Speicher belegt und was beim Anmelden mitstartet.

## Was es bewusst nicht macht

- Keine Admin-Rechte, keine Treiber, kein Übertakten.
- Keine Schutzfunktionen abschalten.
- Keine „RAM-Cleaner“.
- Keine Eingriffe in Spiele. Das Crosshair ist ein eigenes Fenster, das über dem Spiel liegt.

Vor jeder dauerhaften Änderung speichert Pulse den alten Wert im Ordner `data`, getrennt für jeden PC. „Alles zurücksetzen“ stellt ihn wieder her.

## Gut zu wissen

- Wie viel FPS es bringt, hängt vom PC und vom Spiel ab. Messwerte dazu gibt es noch nicht.
- Manche Spiele und Turniere verbieten Overlays. Schau vorher in die Regeln.
- `Pulse.exe` ist nicht signiert, deshalb kann Windows beim ersten Start warnen. Ist Smart App Control an, kann Windows das Programm ganz blockieren. Schalte den Schutz nicht extra für Pulse ab.

## Selbst bauen

Es braucht nur Windows 11, der C#-Compiler ist schon dabei:

```powershell
powershell -ExecutionPolicy Bypass -File src\build.ps1
```

Danach liegt `Pulse.exe` im Hauptordner. Den Selbsttest startest du so:

```powershell
Start-Process .\Pulse.exe -ArgumentList '--selftest', "$PWD\report.txt" -Wait
```

Er prüft das Sichern und Zurücksetzen mit Testwerten und schreibt das Ergebnis in `report.txt`.

## Lizenz

[MIT](LICENSE)
