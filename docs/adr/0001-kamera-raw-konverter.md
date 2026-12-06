# ADR 0001: Adobe DNG SDK für Kamera-RAW → DNG

**Status:** Für [#200](https://github.com/filmliga66/ligarchivar/issues/200) angenommen.

## Entscheidung

Ligarchivar verwendet `ligarchivar-dng` als separaten nativen Linux-Prozess.
LibRaw dekodiert das herstellerspezifische RAW; das
[Adobe DNG SDK](https://helpx.adobe.com/camera-raw/desktop/dng-and-file-formats/digital-negative.html)
schreibt den DNG-Container und liest ihn zur Prüfung wieder ein. Das SDK allein
liest keine Kamera-RAWs. Der Adobe DNG Converter für Windows/macOS ist ein
separates Produkt.

[`tools/adobe-dng/build.sh`](../../tools/adobe-dng/build.sh) lädt Adobe DNG SDK
1.7.1 Build 2802 aus der Originalquelle, prüft den SHA-256-Wert und baut den
Helfer. Das Docker-Image enthält die SDK-Lizenz, den Helfer und die dynamischen
Laufzeitbibliotheken aus der Ubuntu-Distribution. Das SDK wird ohne XMP gebaut;
die Prüfung umfasst die übertragenen Aufnahme- und Sensordaten, nicht alle
Metadaten des Kameraoriginals.

`RAW_DNG_VERSION=1.4` erzeugt DNG 1.4.0.0 mit verlustfreiem JPEG. `1.7` wählt
verlustfreies JPEG XL; das SDK schreibt DNG 1.7.1.0 für mosaikbasierte Bilder
und DNG 1.7.0.0 für lineare Bilder. Der Container speichert kein eingebettetes
Kameraoriginal. Die Prüfung kontrolliert auch die tatsächlich geschriebene
DNG-Version und Kompression.

## Prüfung und Freigabe zur Entfernung

Der Verifikationsprozess dekodiert die private RAW-Kopie erneut und liest die
erste, unentwickelte Bildstufe aus dem geschriebenen DNG. Er vergleicht jedes
Sample einschließlich der Randbereiche, außerdem Bildtyp, Abmessungen, aktive
Fläche, Beschnitt, Bittiefe, Kanalanordnung, Farbfilter, Schwarz- und Weißwerte,
Farbmatrix, vorhandenen Weißabgleich, Orientierung, Kamera sowie die vorhandene
EXIF-Aufnahmezeit. Ligarchivar veröffentlicht die Datei erst nach erfolgreicher
Prüfung.

[`tools/docker-raw-conversion-test.py`](../../tools/docker-raw-conversion-test.py)
überprüft beide Ausgabeprofile mit den CC0-Referenzen Canon EOS 350D Voll-CR2
(Datei 758) und Canon EOS 40D sRAW (2102) aus [raw.pixls.us](https://raw.pixls.us/).
Vertauschte Bildkacheln, geänderte Farbkalibrierung und abgeschnittene DNGs
müssen die Prüfung verfehlen. Bei einer Nikon D200 (824) wird das DNG-Farbfiltermuster
gegen die NEF-Metadaten geprüft; LibRaw rundet den ungeraden linken Rand dabei
auf. Ein nativer Test prüft Phase und Schwarzwerte mit ungeradem aktivem Rand.
Nur das geprüfte Sensorlayout der EOS 350D Voll-CR2 ist zur Entfernung
freigegeben. Bei sRAW produziert LibRaw bereits rekonstruierte und begrenzte
RGB-Samples; ihr verlustfreier Erhalt im DNG belegt nicht den Erhalt der
ursprünglichen sRAW-Samples. Das Original bleibt daher erhalten. Ein EOS-20D-CR2
prüft die Konvertierung mit RAW-Erhalt für eine weitere Variante.

Die Quellenentfernung setzt außerdem ein exklusiv beschreibbares lokales
Archiv, sichere Veröffentlichung und dauerhafte Protokollierung voraus.
Das Original wird bis zum letzten Audit-Eintrag im privaten Arbeitsverzeichnis
aufbewahrt. Schlägt die Protokollierung fehl, wird es ohne Überschreiben an
seinen bisherigen Pfad zurückgelegt. Ein Neustart kann ein Original mit noch
offener Entfernungsabsicht zurücklegen, führt aber keine ausstehende Löschung
aus. Bereits veröffentlichte Ersatz-DNGs bleiben beim Umbenennen geschützt.
