# Product en mobiele gebruikerservaring

De eigenaar wil meerjarige gegevens over gezondheid, leefstijl, gedrag en omgeving kunnen combineren. Dagelijks gebruik moet weinig aandacht kosten. Een gemiste nacht, een dag zonder klachten en een dag waarop niets is ingevuld hebben verschillende betekenissen. De interface houdt die zichtbaar uiteen.

**Gekozen** is een eerste versie voor één eigenaar, met slaap en herstel als dagelijks gebruiksdoel en offline invoer op de eigen telefoon. **Voorstel:** onderstaande schermindeling, veldkeuzes, schaalankers en bediening vormen de ontwerpdefaults voor de MVP. De voorbeelden gebruiken fictieve gegevens. **Open** blijven de meetwaarden die het eigen Garmin-apparaat levert en de beschikbare sensoren in huis. T1 stelt die vast. [Bronmatrix](02-bronnen-en-sync.md)

## Functionele requirements

| Functie | MVP | Vervolg |
|---|---|---|
| Automatisch verzamelen | Historische en periodieke Garmin-import voor slaap, nachtelijke HRV en rusthartslag. Een generieke Home Assistant-koppeling met geselecteerde entities en configureerbare ophaalperiode. | Meer Garmin-metrieken, eigen archieven, communityconnector voor bevestigde hiaten, live HA en externe omgevingsdata. |
| Snel registreren | Koffie, alcohol, hoofdpijn, energie en vrije notitie. Eigen registratietype, favorieten, vorige invoer herhalen, terugdateren, corrigeren en offline aanmaken. | Uitgebreide maaltijden, snacks, ingrediënten, foto's, recepten en porties. |
| Terugkijken | Vandaag, gecombineerde tijdlijn, nachtweergave, 7-/30-dagentrends en een eerste vergelijking tussen late cafeïne en slaap. | Week-, maand- en jaaroverzichten, baselines, afwijkingen, vertraagde verbanden en persoonlijke experimenten. De tijdlijn ondersteunt twee meetreeksen naast elkaar over 7, 30 of 365 dagen. Elke grafiek behoudt haar eenheid. De tabel koppelt tellingen en medianen op kalenderdatum. |
| Beheren | Bronnen selecteren, historie ophalen, dekking en fouten bekijken, opnieuw proberen, corrigeren, exporteren, verwijderen en herstellen. | Diagnostiek per meetwaarde, herverwerking met nieuwe parser en uitgebreider opslagbeheer. |
| AI en agents | Alle kernfuncties werken met reguliere formulieren en lokale analyses. | Optionele invoer via tekst, spraak of foto, bevestiging per concept, natuurlijke-taalvragen en leesrechten per MCP-client. |

## Non-functionele requirements

| Eigenschap | Voorgesteld acceptatiedoel |
|---|---|
| Dagelijkse invoertijd | Bij tien vertrouwde registraties op een echte telefoon is de mediaan maximaal vijf seconden vanaf het geopende dagscherm. Een favoriet kost maximaal twee tikken. |
| Reactietijd | Bij één actieve gebruiker en lopende sync is de p95 voor een dagoverzicht minder dan twee seconden en voor een jaartrend minder dan drie seconden op de doelhost met vijf jaar testdata. |
| Offline en bronuitval | Nieuwe invoer overleeft het sluiten van de app zolang het toestel de lokale opslag behoudt. Replay geeft één registratie. Uitval van een bron verhindert het lokale dagboek en het bekijken van bestaande data niet. |
| Herleidbaarheid | Een weergegeven waarde toont bron, tijd, eenheid, resolutie, kwaliteit en eventuele correctie of berekeningsversie. |
| Herstelbaarheid | Voor servergegevens is het voorgestelde herstelpunt maximaal 24 uur oud en herstel duurt maximaal vier uur op beschikbare vervangende hardware. |
| Privacy en uitbreiding | Eén eigenaar, private mobiele toegang, lokale opslag en expliciete vrijgave per extern AI-verzoek. Een nieuw registratietype kan volledig in de interface worden toegevoegd. |

## Mobiele schermen

| Scherm | Inhoud en handeling |
|---|---|
| **Vandaag** | Open met de afgelopen nacht, favoriete snelknoppen en recente invoer. Eén tik op ‘mijn gewone koffie’ bewaart standaardportie en huidige tijd. Toon direct *Ongedaan maken* en *Aanpassen*. Een ontbrekende HRV-waarde verwijst naar de bronstatus. |
| **Vastleggen** | Toon favorieten, recente items, herhalen en zoeken op type. Tijd staat op nu en is direct aanpasbaar. Een klacht heeft een ernst en optioneel een eindtijd. Een snelle dagafsluiting kan bevestigen dat de drankregistratie compleet is. |
| **Tijdlijn en nacht** | Plaats meetpunten, intervallen en gebeurtenissen op één klok. Open een item voor oorsprong, onzekerheid, resolutie en correcties. Leg de kamertemperatuur tussen inslapen en ontwaken over de nacht heen. |
| **Typen en favorieten** | Maak ‘werkdruk’ met schaal 1–5 of ‘supplement’ met naam en dosis. Kies velden, toegestane waarden en standaarden. Bewaar een ingevulde combinatie als snelknop. Oude invoer blijft leesbaar na een definitiewijziging. |
| **Voeding en drinken** | Begin met een maaltijd of tussendoortje in eigen woorden en een tijdstip. Voeg later ingrediënten, bereiding, porties, foto en voedingswaarde toe. Ondersteun water, koffie, thee, cafeïne en alcohol. Markeer onbekende portiegrootte en alcoholpercentage. |
| **Inzichten en beheer** | Wissel tussen dag, week, maand en jaar, met bron- en periodefilters. Beheer toont ook de offline wachtrij, syncstatus, hiaten, back-upleeftijd en laatste geslaagde herstelproef. |

De typecatalogus biedt sjablonen voor stemming, energie, concentratie, ervaren stress, motivatie, vermoeidheid, pijn, hoofdpijn en andere klachten. Voor medicatie, supplementen, ziekte, vakantie, werkdruk, bijzondere gebeurtenissen en notities volstaat dezelfde type-editor. Een interval zoals ziekte kan open beginnen en later worden afgesloten.

### Navigatie en eerste gebruik

De onderste navigatie bevat *Vandaag*, *Tijdlijn* en *Inzichten*. *Vastleggen* is bereikbaar vanuit Vandaag en Tijdlijn. *Beheer* staat in de kop van Vandaag. Na opslaan keert de eigenaar terug naar de gekozen datum en positie. Vanaf een historische dag neemt *Vastleggen* die datum over en toont het formulier datum én tijd vóór opslaan. Een favoriet op Vandaag gebruikt altijd het huidige moment.

Na de eerste aanmelding kan de eigenaar meteen een registratie maken. Op een lege tijdlijn verschijnt *Leg je eerste registratie vast*. Bij de lege nachtkaart staat *Garmin koppelen*. In Beheer kan de eigenaar Home Assistant verbinden, een entity kiezen, de voorbeeldwaarde en eenheid bekijken, de ruimte benoemen en de selectie bevestigen. Toon vervolgens welke periode wordt opgehaald. Terwijl historische data binnenkomen blijft het dagboek bruikbaar. De eigenaar kan beide koppelingen later afronden.

### Vandaag op een telefoon

Onderstaand voorbeeld geeft de leesvolgorde bij een gekoppelde bron en een eerder ingestelde koffiefavoriet. De nachtkaart opent de details, de snelknoppen blijven direct bereikbaar.

```text
Vandaag · woensdag 2 december                     Beheer

Afgelopen nacht                      Bekijk de nacht  ›
23.40 – 07.10        Geslapen 7 u 05       HRV 46 ms

Snel vastleggen
[Mijn koffie · 1 kop]    [Hoofdpijn]    [Meer invoer]

Recente invoer
08.15   Koffie · 1 kop                   Op dit toestel

Vandaag                 Tijdlijn              Inzichten
```

In het voorbeeld duurt het slaapvenster 7 uur en 30 minuten. De waarde ‘Geslapen’ komt uit de afzonderlijke slaapduurmeting. Toon bij ontbrekende HRV bijvoorbeeld *Geen HRV ontvangen voor deze nacht* als de bron is bevraagd, of *Wacht op synchronisatie* als de nacht nog moet worden opgehaald. Beide statussen openen de bijbehorende broninformatie.

### Wat de eigenaar invult

| Registratie | Bij de eerste invoer | Wat een favoriet of herhaling overneemt |
|---|---|---|
| Koffie | Kies soort (cafeïnehoudend, cafeïnevrij of onbekend) en aantal koppen. Stel desgewenst een portie in ml in. Een geschatte hoeveelheid cafeïne krijgt een eigen label en mag leeg blijven. | Naam, soort en gebruikelijke portie. *Mijn koffie · 1 kop* bewaart met één tik een afzonderlijke inname. |
| Alcohol | Kies drank, hoeveelheid en eenheid. Volume en alcoholpercentage zijn optioneel wanneer alleen het aantal glazen bekend is. Bereken grammen alcohol alleen met voldoende invoergegevens. | Drank en gebruikelijke portie. Het detail laat zien welke hoeveelheid is gerapporteerd en welke is omgerekend. |
| Hoofdpijn | Kies ernst *licht*, *matig* of *ernstig* en begintijd. Eindtijd en notitie zijn optioneel. Een lopende episode kan later via de tijdlijn worden afgesloten. | Het type. Kies de ernst opnieuw, tenzij de favoriet die expliciet benoemt, bijvoorbeeld *Lichte hoofdpijn*. |
| Energie | Kies één van vijf posities van *zeer laag* (1) tot *zeer hoog* (5). Toon bij selectie het label en het getal. | Het type. De eigenaar kiest de actuele score. |
| Vrije notitie | Voer tekst en eventueel een afwijkend moment in. Toon een korte voorvertoning in de tijdlijn en de volledige tekst in het detail. | *Herhalen* opent een bewerkbare kopie. De eigenaar beslist of de tekst opnieuw wordt gebruikt. |

Een snelknop met voldoende ingevulde velden slaat meteen op. Als een verplichte keuze ontbreekt, opent de knop alleen de benodigde velden. *Herhaal* opent een nieuw item met een nieuw registratiemoment. *Aanpassen* wijzigt het gekozen item. Een handmatig bevestigde hoeveelheid en een geschatte afgeleide waarde zijn afzonderlijk te inspecteren. [Tijd, herkomst en onzekerheid](03-architectuur-en-data.md#tijd-herkomst-en-onzekerheid)

### Corrigeren en eigen typen maken

- **Terugdateren.** De eigenaar registreert om 18.00 uur koffie die om 13.45 uur is gedronken. De tijdlijn plaatst de koffie op 13.45 uur en de cafeïnevergelijking gebruikt die tijd. Het detail toont ook het invoermoment. Bij alleen een datum blijft de tijd onbekend.
- **Een fout herstellen.** Tik na een vergissing op *Ongedaan maken* of open later het item via de tijdlijn. Bij een al opgeslagen wijziging op een tweede toestel toont de app beide versies. De eigenaar kan de actuele versie behouden of de eigen correctie daarop opnieuw toepassen. Een correctie op geïmporteerde data blijft na een nieuwe sync herkenbaar naast het origineel.
- **Een type definiëren.** Geef in *Beheer* bijvoorbeeld ‘Werkdruk’ een verplicht schaalveld 1–5 en een optioneel tekstveld. Probeer het formulier in de voorvertoning. De voorbeeldwaarden verdwijnen bij het sluiten. Bestaande registraties houden hun oorspronkelijke definitie. Een favoriet met een oudere definitie opent ook offline ter controle. Bij een overstap van kilogram naar gram wordt de hoeveelheid leeggemaakt en kan de eigenaar de aangepaste favoriet onder dezelfde naam bewaren.
- **Mobiele bediening.** Geef bedieningselementen een leesbare naam, toon de gekozen eenheid naast het invoerveld en zet focus op het eerste ongeldige veld met een concrete herstelactie. Een status als *Op dit toestel* blijft leesbaar zonder kleur. Grafiekpunten zijn ook als datum, waarde en eenheid beschikbaar in de detailweergave.

Bij een eigen type kan de eigenaar per veld een standaardwaarde vastleggen, bijvoorbeeld een portie van 250 ml. De voorvertoning en een nieuw formulier gebruiken dezelfde waarden. Nul en ‘nee’ zijn geldige keuzes. Een leeggemaakt optioneel veld blijft leeg bij corrigeren en herhalen. Een nieuwe Android-favoriet neemt de standaarden voor tekst, keuze, getal, schaal en ja/nee over.

### Van tijdlijn naar nacht en vergelijking

Onder *Meetreeksen bekijken* kun je een bron en een tijdvak van vijf of vijftien minuten kiezen. Met *Combineer met mijn dagboek* verschijnen de registraties en meetwaarden op dezelfde klok. Ook een registratie in een leeg meetvak is te openen. De tabel onderscheidt een lopende klacht, het einde van een klacht, een ontbrekende meting en een ontvangen toestand zonder getalwaarde. Een dagbevestiging of kalenderperiode staat boven de tijdvakken. Een Garmin-dagwaarde zoals nachtelijke HRV krijgt alleen de rapportagedatum.

Bij een klacht, hoofdpijn, energie- of stemmingsregistratie met eindtijd toont de tijdlijn elke geraakte dag in de platformtijdzone. *Begonnen op* vermeldt de oorspronkelijke begindatum. Eindigt de registratie precies om middernacht, dan valt die nieuwe dag buiten het interval. Zonder eindtijd verschijnt de waarneming op de begindag. Dit geldt ook voor wachtende offline invoer. Bij ziekte en vakantie blijft de ingevulde laatste kalenderdag inclusief.

1. **Kies de ontwaakdatum.** De nacht van 1 op 2 december staat op 2 december. In het detail lopen de kloktijden over middernacht door, met datum bij de overgang. Voorafgaande drankregistraties krijgen hun eigen tijd vóór het slaapvenster. Een meting met alleen faseduren verschijnt als duur per fase. Een fasebalk met exacte overgangen vereist tijdsegmenten uit de bron.
2. **Bekijk de kamer tijdens de slaap.** Toon de gekozen sensor, eenheid, beschikbare resolutie en dekking binnen het slaapvenster. Markeer een gemeld tijdvak van sensoruitval als gat. Een uurstatistiek krijgt het label *uurgemiddelde*. Bij alleen een slaapduur zonder begin/einde kan de eigenaar die duur bekijken en toont de app waarom een temperatuur over de slaapepisode ontbreekt.
3. **Open Inzichten.** Kies 7 of 30 dagen. De eerste vergelijking gebruikt slaapduur als uitkomst en groepeert nachten op cafeïne na 14.00 uur, lokale tijd, vóór het slaapbegin. Een bekende cafeïnehoudende drank om 14.00 uur precies valt buiten ‘na 14.00’. Een cafeïnevrije koffie telt niet mee als late cafeïnehoudende drank. Een onbekende soort of een onzeker tijdstip dat de indeling kan veranderen houdt de classificatie open.
4. **Bevestig volledigheid.** Via *Drankregistratie compleet* bevestigt de eigenaar de invoer voor de getoonde periode. Een bekende late inname volstaat voor de groep *late cafeïne*. De groep *zonder late cafeïne* vereist volledige dekking van het blootstellingsvenster en een expliciete bevestiging. Een nacht zonder voldoende informatie krijgt de reden *drankregistratie onvolledig* of *tijdstip onbekend*. Bij slaap na middernacht hoort een eventuele late inname vóór dat slaapbegin nog bij dezelfde blootstellingsperiode.
5. **Lees het verschil.** Toon per groep de individuele nachten, aantallen en, bij voldoende gegevens, het verschil in mediane slaapduur in minuten. Bij minder dan vijf bruikbare nachten in één van beide groepen zie je de punten, aantallen en de reden dat groepsinterpretatie vervalt. Vanuit een punt kan de eigenaar terug naar de onderliggende nacht. [Analyseafspraken](04-api-analyse-en-ai.md#statistische-analyses)

## Offline vastleggen

Cache de applicatieschil, benodigde typedefinities en gekozen favorieten. Geef iedere nieuwe registratie op een vertrouwd toestel een UUID en bewaar die met het oorspronkelijke invoermoment in IndexedDB. Toon *Op dit toestel* totdat de server bevestigt. Hervat bij openen, terugkeer naar de app en herstel van de verbinding. Een verlopen sessie vraagt opnieuw inloggen en laat de wachtrij intact. Na bevestiging wordt het lokale wachtrij-item gewist.

Background Sync is een aanvullende optimalisatie vanwege verschillen in browserondersteuning. Cache gevoelige API-responses niet algemeen. Laat de eigenaar wachtende invoer bekijken bij het ontkoppelen van een toestel. Bij geweigerde of volle opslag meldt de app meteen dat de registratie niet is bewaard. Test vliegtuigmodus, heropening, herstel van de verbinding, opslagtekort en een verlopen sessie. [MDN Background Synchronization](https://developer.mozilla.org/en-US/docs/Web/API/Background_Synchronization_API)

| Wat er gebeurt | Wat de eigenaar ziet en kan doen |
|---|---|
| Nieuwe invoer is duurzaam op de telefoon bewaard | *Op dit toestel*. Het item staat meteen in de recente invoer. Zolang verzending nog niet is gestart kan de eigenaar de lokale invoer aanpassen of intrekken. |
| De verbinding valt weg tijdens verzending | Het item houdt zijn lokale status en identiteit. De app probeert dezelfde inhoud opnieuw. Bij onzekere ontvangst wordt eerst de uitkomst opgehaald of dezelfde aanvraag herhaald, voordat een correctie wordt verwerkt. |
| De server bevestigt opslag | De lokale rij en de serverregistratie verschijnen als één item. De status *Op dit toestel* vervalt. Een latere aanpassing gebruikt de bevestigde versie. |
| Opnieuw inloggen is nodig | Toon *Log in om te synchroniseren* met het aantal wachtende items. Na inloggen als dezelfde eigenaar hervat verzending. Bij het openen van de app zonder verbinding blijven lokaal wachtende items herkenbaar. |
| Lokale opslag mislukt of de server vraagt herstel van invoer | Bij opslagfalen blijft het formulier met de ingevulde waarden open. Bij een afgewezen wachtrij-item toont de app de reden en biedt *Bekijk invoer*. De eigenaar kan de gegevens herstellen of bewust verwerpen. |

## Acceptatiescenario's voor de MVP

Onderstaande voorbeelden zijn acceptatieproeven voor de bouwfase. Ze sluiten aan op de [taken en teststrategie](06-roadmap-en-tests.md#bouwvolgorde).

| Proef | Handeling | Verwacht resultaat |
|---|---|---|
| Eerste gebruik · T4/T5 | Start met een lege installatie, registreer energie en koppel daarna één kamersensor. | De score verschijnt direct. Bij de sensor zijn voorbeeldwaarde en eenheid zichtbaar vóór bevestiging. Tijdens de eerste import blijft de score toegankelijk. |
| Snelle invoer · T4 | Registreer tien keer een vertrouwde inname vanaf Vandaag op de eigen telefoon. Meet tot de zichtbare opslagbevestiging, lokaal of op de server. | Mediaan maximaal vijf seconden, maximaal twee tikken per favoriet. Herhalen van een inname levert twee afzonderlijke gebeurtenissen wanneer de eigenaar bewust twee innames vastlegt. |
| Offline koffie · T4/T7 | Registreer in vliegtuigmodus, sluit de PWA, open opnieuw en herstel de verbinding. Onderbreek de verbinding ook eens na serveropslag maar vóór het antwoord. | Het item verschijnt lokaal na heropening en uiteindelijk precies één keer op de server, met het oorspronkelijke drinktijdstip. |
| Correctie over de grens · T4/T6 | Zet een koffie van 14.10 terug naar 13.45 op een verder complete dag zonder andere late cafeïne. | Er blijft één registratie over. Na herberekening verhuist de bijbehorende nacht van *late cafeïne* naar *zonder late cafeïne*. |
| Eigen type · T4 | Maak ‘Werkdruk’ met schaal 1–5, registreer een 4 en wijzig daarna de schaaldefinitie voor nieuwe invoer. | Het eerste item houdt waarde 4 en de oorspronkelijke schaal. Nieuw aangemaakte items gebruiken de nieuwe definitie. |
| Onvolledige nacht · T5/T6 | Importeer een nacht met slaapduur, ontbrekende HRV en een onderbroken temperatuurreeks. | De duur blijft zichtbaar, de HRV heeft een bronstatus en het sensorgat blijft herkenbaar. |
| Kleine vergelijking · T6 | Maak vier nachten met late cafeïne, vijf expliciet zonder en één onbekende dag, alle met geldige slaapduur. | De weergave bevat twee groepen met vier en vijf nachten en één uitgesloten nacht met reden. De groepsinterpretatie vervalt. |
| Veilige bediening · T4/T7 | Probeer een favoriet bij volle opslag en open op twee toestellen dezelfde opgeslagen notitie om die te corrigeren. | Opslagfalen geeft direct herstelbare invoer zonder succesmelding. Een verouderde correctie overschrijft een recentere versie alleen na een bewuste nieuwe actie. |

De conceptstroom voor AI-invoer en de interpretatie van ontbrekende dagboekgegevens staan in [API, analyse en AI](04-api-analyse-en-ai.md).
