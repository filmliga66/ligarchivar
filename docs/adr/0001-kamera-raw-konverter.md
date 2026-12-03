# ADR 0001: dnglab für Kamera-RAW → DNG

**Status:** Für [#200](https://github.com/filmliga66/ligarchivar/issues/200) angenommen. Der Wertevergleich ist für zwei Referenzaufnahmen nachgewiesen. Entfernung ist auf ein exklusiv beschreibbares lokales Archiv begrenzt.

## Kontext

Ligarchivar soll Kameraaufnahmen im gewählten Archiv-Event stapelweise verarbeiten. Laut [#200](https://github.com/filmliga66/ligarchivar/issues/200) und [Roadmap](https://github.com/filmliga66/ligarchivar/issues/178) darf ein erfolgreich geprüftes DNG das RAW nach Bestätigung ersetzen; das Kameraoriginal muss dann nicht rekonstruierbar bleiben. Die Wahl des Konverters allein rechtfertigt keine Löschung.

## Entscheidung

[dnglab 0.8.0](https://github.com/dnglab/dnglab/releases/tag/v0.8.0) als separaten nativen Linux-Prozess verwenden. Das Release stellt Artefakte für amd64 und arm64 bereit. Im Image die Version und den SHA-256-Wert je Architektur festschreiben, die Lizenz mitliefern und den korrespondierenden Quellstand gemäß [LGPL-2.1](https://github.com/dnglab/dnglab/blob/v0.8.0/bin/dnglab/Cargo.toml) zugänglich machen. Versionswechsel erfordern eine erneute Prüfung der Formatliste und der Referenzaufnahmen.

[`tools/install-dnglab.sh`](../../tools/install-dnglab.sh) installiert für Docker und CI das jeweilige offizielle Debian-Paket nach SHA-256-Prüfung. Das Paket enthält den Lizenztext unter `/usr/share/doc/dnglab/copyright`. Der [korrespondierende Quellstand](https://github.com/dnglab/dnglab/tree/ae01bcb2d0f8a74f9dfbb9f7b5c7e315c8e668b7) ist der Commit des Release-Tags.

Jede Quelle einzeln mit `convert -c lossless --embed-raw false` in ein privates temporäres Ziel schreiben. Nicht den Verzeichnisscan oder eine Überschreiboption verwenden. Das DNG enthält RAW-Bilddaten ohne zusätzlich eingebettete Originaldatei.

Der [Kandidatenfilter des Releases](https://github.com/dnglab/dnglab/blob/v0.8.0/rawler/src/decoders/mod.rs#L145-L155) und die [dokumentierte Formattabelle](https://github.com/dnglab/dnglab/blob/v0.8.0/README.md#supported-raw-file-formats) sind nicht identisch. Für die Event-Aktion beide Listen abgleichen, einschließlich dokumentierter Varianten wie SRF/SR2; DNG selbst ausschließen. Endungen ohne Beachtung der Schreibweise erkennen. Die Dokumentation unterscheidet versuchte Formate, von Ligarchivar mit Referenzaufnahmen geprüfte Varianten und vom Decoder abgelehnte Dateien. Kein pauschales Erfolgsversprechen für ein Kameramodell allein aufgrund der Endung.

## Alternativen

| Werkzeug | Vorteil | Entscheidender Nachteil für Ligarchivar |
|---|---|---|
| [Adobe DNG Converter](https://helpx.adobe.com/camera-raw/desktop/dng-and-file-formats/adobe-dng-converter.html) | Dokumentierte Kameraunterstützung und Kommandozeile; als Vergleichswerkzeug geeignet. | Nur Windows/macOS unterstützt. Separater Dienst oder nicht unterstützte Laufzeit nötig; Weitergaberecht im eigenen Image nicht belegt. |
| [digiKam](https://docs.digikam.org/en/batch_queue/dng_converter.html) | Linux-Anwendung mit verlustfreier RAW→DNG-Stapelverarbeitung. | Dokumentierter Ablauf ist grafisch. Keine unterstützte, ausgelieferte Headless-Konvertierung belegt. |
| [Fimagena/raw2dng](https://github.com/Fimagena/raw2dng) | Native Linux-CLI für Mosaik-DNG. | Alter Quellstand, Eigenbau mit LibRaw, Exiv2 und Adobe-SDKs; zusätzlicher Wartungs- und Abnahmeaufwand. |

## Folgen und Freigabegrenze

dnglab bezeichnet sich als Alpha. Ein erfolgreicher Prozess, eine lesbare Vorschau oder eine korrekte Dateiendung beweisen keine vollständige Konvertierung. Vor Freigabe mit echten, rechtmäßig nutzbaren Kameraaufnahmen einen Vergleich von Quelle und zurückgelesenem DNG-Hauptbild nachweisen: Bildmaße, Bildtyp, dekodierte Bildwerte, Aufnahmezeit und Kameramodell (soweit vorhanden). Voll-CR2 mit Sensormosaik und lineare Canon-Varianten getrennt beurteilen; siehe [CR2-Decoder](https://github.com/dnglab/dnglab/blob/v0.8.0/rawler/src/decoders/cr2.rs#L260-L283). Herstellerspezifische Daten werden nicht vollständig garantiert.

[`tools/check-dnglab-fixtures.py`](../../tools/check-dnglab-fixtures.py) reproduziert den Vergleich mit zwei CC0-Aufnahmen aus [raw.pixls.us](https://raw.pixls.us/): Canon EOS 350D Voll-RAW (Datei 758) und Canon EOS 40D sRAW (Datei 2102). `analyze --raw-pixel` dekodiert das vollständige Hauptbild auf beiden Seiten als 16-Bit-PNM: P5 für ein Mosaik, P6 für die drei linearen Kanäle. Header und sämtliche Big-Endian-Samples müssen bytegleich sein, einschließlich der Werte außerhalb der aktiven Bildfläche. Die aktive Fläche, der Beschnitt, die Sample-Bittiefe, der DNG-Bildtyp, die Kanalanordnung und beim Mosaik das CFA-Muster relativ zur aktiven Fläche werden separat geprüft. Aufnahmezeit und Kameramodell stimmen für beide Aufnahmen überein. Das prüft die genannten Varianten mit dem Decoder von dnglab; es belegt weder vollständigen Erhalt proprietärer Metadaten noch die Vergleichbarkeit beliebiger RAW-Formate.

Weitere Varianten können bei übereinstimmenden dekodierten Werten und Metadaten konvertiert werden; ohne ein freigegebenes Sensorlayout erfolgt keine Quellenentfernung. Kollisionen, Unterbrechungen und Protokollfehler dürfen keine nachträgliche automatische Löschung auslösen. Das erzeugte Ersatz-DNG muss beim späteren Umbenennen auch dann geschützt bleiben, wenn kein gleichnamiges JPEG existiert.
