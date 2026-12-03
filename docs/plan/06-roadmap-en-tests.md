# Roadmap, taken en verificatie

## Bouwvolgorde

**D0 is de documentatieoplevering.** Onderstaande tabel bevat de acceptatiecriteria voor T1–T12. De MVP loopt tot en met T7. Dagboek en bronadapters komen samen in het dagoverzicht van T6.

| Taak | Afhankelijk van | Oplevering en acceptatie |
|---|---|---|
| **D0 — Plan vastleggen** | — | Zeven Markdown-bestanden onder `docs/plan/`. Controleer interne links, Mermaid-diagrammen, gedateerde bronverwijzingen en dekking van de achttien gevraagde onderdelen in de leeswijzer. |
| **T1 — Bronproef** | D0 | Controleer op het eigen Garmin-account een bekende recente nacht, een historische maand en de vroegst gewenste periode. Vergelijk HRV, slaapduur, score en rusthartslag met Connect. Inspecteer één numerieke HA-entity en één toestand, actuele retentie en uurstatistiek. Leg per metriek vast wat beschikbaar, leeg, beperkt of onbevestigd is. Gebruik synthetische fixtures in versiebeheer. |
| **T2 — Lokale basis** | D0 | Linux Compose, eigenaarlogin, private HTTPS, PostgreSQL, migraties, geheimen en healthchecks. Vanaf een nieuw volume is de PWA op de telefoon bereikbaar. Onbevoegde lezers krijgen geen gegevens. |
| **T3 — Datakern en jobs** | T1, T2 | Getypeerde feiten en gebeurtenissen, bronrecords, definities, correcties, taakleases en dekkingsvensters. Replay, crash tussen pagina's en twee concurrerende workers leveren dezelfde effectieve dataset op. |
| **T4 — Mobiel dagboek** | T3 | Favorieten, eigen type, tijdcorrectie, klachten, notities en offline wachtrij. Dezelfde koffie verschijnt na netwerkherstel één keer. Een gewijzigd type breekt oude registraties niet. De [mobiele snelheidstest](01-product-en-ux.md#non-functionele-requirements) slaagt. |
| **T5 — Garmin en HA** | T3 | Historie en incrementele sync voor de MVP-bronnen. Een ontbrekende Garmin-nacht, een verlopen sleutel en gepurgede HA-historie zijn herkenbaar. Een hernoemde sensor kan aan de bestaande reeks worden gekoppeld. |
| **T6 — Dag, nacht en eerste inzicht** | T4, T5 | Combineer slaap, HRV, kamertemperatuur en geregistreerde blootstelling. Een vaste testset met twee zomertijd-/wintertijdovergangen en expliciet cafeïnevrije dagen levert de vooraf uitgerekende nachtindeling en groepsaantallen op. |
| **T7 — MVP-vrijgave** | T6 | Export, verwijdering, versleutelde back-up en herstel op lege host slagen. Meet de p95-doelen met gelijktijdige sync. Gebruik het platform zeven dagen op de telefoon en controleer gaten, registratietijd en dubbele records. |
| **T8 — Meer bronnen en voeding** | T7 | Overige ondersteunde Garmin-metrieken, archiefimport, HA live, weer, maaltijden en ingrediënten. Een archief dat overlapt met de API telt een activiteit eenmaal. Voedingswaarden zijn herleidbaar tot hoeveelheid en referentie. |
| **T9 — Communityconnector** | T1, T7 | Lever voor een bevestigd ontbrekende metriek een apart inschakelbare adapter. Verifieer betekenis, authenticatie en historie op bekende data. Een incompatibele clientversie kan worden uitgeschakeld terwijl officiële sync doorloopt. |
| **T10 — Analyses en experimenten** | T7 | Baselines, vertragingen, periodevergelijking, experimentprotocol en naleving. Referentiedatasets toetsen autocorrelatie, ontbrekende waarden, constante reeksen, weinig waarnemingen en bekende kunstmatige effecten. |
| **T11 — AI-invoer** | T4, T7 | Lokale tekst en spraak, daarna beeld en externe provider. Een Nederlandstalige evaluatieset bevat negaties, relatieve tijden, onbekende porties en meerdere gebeurtenissen. Ieder voorstel is bewerkbaar. Zonder bevestiging ontstaan nul definitieve records. |
| **T12 — MCP en natuurlijke taal** | T7, T10 | Begrensde analysetools, intrekbare scopes en lokale vraaginterface. Test dat een client met aggregaatscope geen notities of ruwe meetpunten krijgt en dat een extern verzoek exact de goedgekeurde gegevens bevat. |

## Teststrategie

| Laag | Scenario en bewijs |
|---|---|
| Domein en statistiek | Unittests voor eenheden, tijdprecisie, lokale kalenderdagen, nachtvensters, typevalidatie, revisies en herberekening. Verifieer uitkomsten tegen kleine onafhankelijk uitgerekende voorbeelden. Een ontbrekende blootstelling komt niet in de expliciet onblootgestelde groep. |
| Providercontract | Gebruik versieerbare synthetische responses met lege, extra en gewijzigde velden, onverwachte eenheden, verlopen authenticatie en HTTP 429. Controleer dat een fout in één dataset de andere bronnen laat doorwerken. |
| PostgreSQL en jobs | Gebruik echte PostgreSQL voor gelijktijdigheid, leases, replay, checkpoints, correcties, historische imports en migraties. Simuleer een crash na ophalen en vóór commit. Een herhaalde run levert dezelfde effectieve feiten en cursor. |
| Mobiele end-to-endtests | Test terugdateren, favorieten, typewijziging, sluiten/heropenen in vliegtuigmodus, dubbele verzending, sessieverval, correctieconflict en opslagtekort. Doe de tijdmeting op de telefoon van de eigenaar. |
| Prestaties en groei | Vul vijf jaar representatieve synthetische data. Meet p95 voor dag/jaar tijdens sync, bytes per punt inclusief index, bestandsvolume en back-upduur. Gebruik de [beslisregel voor TimescaleDB](03-architectuur-en-data.md#postgresql-en-groei). |
| Privacy en AI | Verifieer geen opslag van ongemapte HA-data, toegang per gegevensklasse, ingetrokken scopes en weigering van ongewenste externe overdracht. Vergelijk werkelijk uitgaande payload met de getoonde vrijgave. Gebruik voor bevestiging en replay van AI-invoer dezelfde idempotentieproeven als voor handmatige invoer. |
| Deployment en herstel | Test op een lege host. Controleer aantallen, hashes, sleutels, verwijderregister, een voorbeeldanalyse en de hersteldoelen. Verifieer de export-import-rondgang en herstel uit technische back-up afzonderlijk. |

## Risico's en openstaande verificaties

| Open punt of risico | Beslismoment en terugvalroute |
|---|---|
| Garmin-model, ondersteunde velden en oudste accountdata | T1 vergelijkt API en Connect. Toon de aangetroffen dekking. Een nacht met alleen duur blijft bruikbaar. Eigen export en later de gekozen communityconnector kunnen bevestigde hiaten aanvullen. |
| Garmin-kosten, feitelijke quota en API-wijzigingen | Controleer voorwaarden bij aansluiting. Regel het tempo aan de hand van bronreacties. Test mappers met fixtures en plaats onbekende schema's in quarantaine. Bij een sleutelfout blijft de rest van het platform beschikbaar. |
| HA-retentie, attributen en bronresolutie | T1 bepaalt per geselecteerde entity of detail, uurstatistiek of alleen nieuwe metingen beschikbaar zijn. Toon oudere perioden op hun feitelijke resolutie. Bij hernoeming blijft de mapping herstelbaar. |
| Betrouwbaarheid van dagboek en kleine steekproef | T6 gebruikt expliciete dagafsluiting en rapporteert dekking. T10 controleert fasegrootte, verstorende variabelen en gevoeligheid voor uitsluitingen. |
| Doelhost, databasegroei en modelkeuze | T7 meet prestaties en herstelduur. Optimaliseer PostgreSQL op basis van die meting. Kies lokaal AI-model en visionmodel in T11 op basis van Nederlandse kwaliteit en werkelijke latency. |
| Verlies van niet-gesynchroniseerde mobiele invoer | T4 toont lokale opslagstatus en controleert foutgedrag bij volle opslag. De beheerinterface laat wachtende invoer zien vóór het ontkoppelen van een toestel. |
| Gevoelige gegevens van huisgenoten of onverwachte AI-overdracht | T5 test bronselectie vóór opslag. T11/T12 toetsen de afzonderlijke goedkeuring van externe payloads. Het platform blijft lokaal bruikbaar. |

## Stand van de verificatie op 2 december 2026

| Taken | Beschikbaar bewijs | Openstaande praktijkproef of uitbreiding |
|---|---|---|
| T1, T5 | De lokale Garmin-proef vergelijkt de genormaliseerde waarden, bewaarde bronrecords en een nieuwe API-opvraag. Tests gebruiken synthetische gegevens voor Garmin en voor HA Recorder en WebSocket. | Controleer waarden ook in de eigen Garmin Connect-weergave en vergelijk voor twee door de eigenaar gekozen HA-entities de bewaarde resolutie en retentie. Bewaar persoonlijke proefresultaten lokaal. |
| T2–T4, T6–T7 | De releaseworkflow start Compose met verse volumes, voert de API-, database- en mobiele browsertests uit en controleert een versleutelde restore. De [vijfjaarsmeting](../../README.md#roadmap-status) gebruikt gelijktijdige imports op de Windows-testhost. | Verifieer private HTTPS, tien getimede invoeracties en zeven dagen gebruik op de eigen telefoon. Meet ook responstijd en herstel op de gekozen doelhost. |
| T8–T9 | De applicatie ondersteunt Garmin-bestanden, aanvullende officiële datasets, HA live, weer en maaltijdingrediënten. De tests controleren overlappende activiteiten en de herkomst van hoeveelheden. | T9 vereist een aantoonbaar ontbrekende, door het gebruikte apparaat geleverde metriek. Selecteer dan een aanvullende bron en vergelijk de uitkomst. |
| T10–T12 | De tests dekken onder andere ontbrekende waarden, vertraagde verbanden, experimentfasen, bevestiging van AI-invoer en eenmalige MCP-vrijgaven. De lokale vraaginterface ondersteunt de ingebouwde analyses. | Vrije vragen buiten de ondersteunde analyses en evaluatie van modelkwaliteit op de uiteindelijke hardware blijven uitbreidingswerk. |

## Native Android voor de eigenaar

De projectgoal omvat de bestaande platformroadmap én A1–A5 hieronder. Bouw eerst een bruikbare registratieketen en push geverifieerde mijlpalen naar de Lifeline-repository. De doeltelefoon is de Pixel 9 Pro. Persoonlijke praktijkresultaten en exacte locaties blijven buiten Git.

| Fase en afhankelijkheden | Te bouwen | Acceptatie |
|---|---|---|
| A1 · Native dagboek, op T2–T4 | Kotlin, Jetpack Compose, Room en WorkManager in `src/Android`. De eigenaar maakt in de PWA een eenmalige, kort geldige koppelcode. Geef het toestel een afzonderlijk intrekbaar credential voor beperkte mobiele routes en bescherm het met Android Keystore. Kies maximaal drie lokale favorieten voor een stille melding, los van locatieopname. Toon recente registraties, correcties en de wachtrij. Gebruik servertypen en bestaande dagboeksemantiek voor UUID, ontvangstcontrole en revisie. | Een tik op **Koffie** op de vergrendelde Pixel slaat lokaal op en bevestigt daarna. Na vliegtuigmodus, app-herstart en herstel van LAN/Tailscale staat precies één registratie op het oorspronkelijke tijdstip in de PWA. Twee bewuste tikken zijn twee registraties. Weiger ingetrokken credentials. |
| A2 · Route, op A1 | Optionele locatieservice, gestart vanuit de zichtbare app, met pauzeactie en instelbare adaptieve opname. Begin in beweging met 30 seconden boven 30% accu of tijdens laden, twee minuten bij 15–30%, circa tien minuten bij stilstand en een energiezuinige modus onder 15% of bij batterijbesparing. Bewaar meettijd, ontvangsttijd, positie, nauwkeurigheid en profiel. Een dagboekinvoer wacht nooit op GPS. | Vergelijk een bekende wandeling en rit met het spoor. Toon onderbrekingen na pauze, reboot, gemiste meting of ingetrokken toestemming. Vergelijk twee gelijksoortige dagen met en zonder tracking op de Pixel. |
| A2 · Opslag en kaart | Verstuur batches idempotent naar getypeerde PostgreSQL-tabellen met toestel- en observatie-ID. Bewaar exacte punten op Unraid voor onbepaalde tijd. Bied GPX-export en wissen per dag/periode. Herbereken gerelateerde bezoeken en ritten. Download of importeer regionale Mapsforge-kaarten met OpenStreetMap-vermelding en teken routes lokaal. | Offline kaart en spoor werken zonder netwerk, ook wanneer voor een gebied alleen het spoor beschikbaar is. Gewiste routes blijven weg na replay en herstel van back-up. Exacte locaties zijn uitsluitend voor de eigenaar beschikbaar. |
| A3 · Plekken, reizen en check-ins, op A1–A2 | Zelf benoemde plekken met straal, aankomst, vertrek en verblijfsduur. Bewegingsherkenning schat lopen, fietsen en voertuig. Bewaar correcties, waaronder auto of trein, los van versiegebonden afleidingen. Energie, stemming en hoofdpijn met begin, intensiteit en einde komen samen in het native dagoverzicht. | Controleer een bezoek, overstap en episode over middernacht. Onvoldoende dekking blijft zichtbaar. Een herberekening behoudt correcties. |
| A4 · Schermtijd en slaap, op A1 en Garmin-nachten | Vraag afzonderlijk toestemming voor gebruiksstatistiek. Verwerk scherm-aan/uit op het toestel tot intervallen van interactief schermgebruik en synchroniseer alleen die intervallen. Bereken op Unraid de overlap met de 60 minuten vóór de gemeten Garmin-slaapstart. Toon minuten, slaapscore, dekking en aantal bruikbare nachten. | Test grensoverschrijdende intervallen, ontbrekende nacht, ingetrokken toestemming en klokwissel. Ontbrekende dekking telt als onbekend. |
| A5 · Distributie en praktijk, op A1–A4 | Publiceer bij Android-versietags een ondertekende APK met checksum in GitHub Releases. Bewaar de ondertekeningssleutel buiten Git. Android bevestigt updates. Ondersteun ook de vorige appversie en reeds wachtende offline invoer na backendupdates via Watchtower. | Een update behoudt de koppeling, favorieten en wachtrij. Controleer zeven dagen op de Pixel de snelheid van invoer, het batterijverbruik, opnamegaten en synchronisatie bij thuiskomst. |

De native app richt zich op vastleggen en het dagoverzicht. Open uitgebreid beheer en analyses in de bestaande webapp. Houd persoonlijke notities en meetgeschiedenis achter ontgrendeling. Sluit credential en lokale wachtrij uit van Android-cloudback-ups. Nederlandse interfacekopij staat in taalresources met Engelse sleutels. De gebruiker kiest expliciet welke favorieten op het vergrendelscherm verschijnen. Android- en PWA-favorieten zijn toestelgebonden.

**Stand van A1 op 3 december 2026.** De debug-APK kan koffie lokaal vastleggen, via een eenmalige code koppelen en de wachtrij via HTTPS versturen. De Android 16-emulator heeft een al ontvangen koffie opnieuw verstuurd via WorkManager. PostgreSQL bevatte één registratie en het toestel markeerde de invoer als verzonden. De vorige Room-database migreert met behoud van UUID, tijd, tijdzone en waarden. Eigenaarbeheer en intrekken zijn getest in de browser en via de API. Eigen favorieten slaan versie, veldwaarden en naam op het toestel op. Maximaal drie komen op het vergrendelscherm. Op een met pincode vergrendelde Android 16-emulator is een zelfgemaakte waterknop uitgeklapt en aangetikt. Na herstart waren de hoeveelheid van 330 ml en beide registraties zichtbaar. Correcties en de proef op de fysieke Pixel zijn nog open.

Na A5 kunnen regelmaat van vertrek- en thuiskomsttijden, wandeltijd op werkdagen en tijd tussen koffie en energiecheck-ins uit de bestaande gegevens worden afgeleid.
