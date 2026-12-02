# Roadmap, taken en verificatie

## Bouwvolgorde

**D0 is de documentatieoplevering.** T1–T12 zijn toekomstige implementatietaken. De MVP loopt tot en met T7. Na T3 kunnen het dagboek en de twee bronadapters afzonderlijk worden gebouwd. T6 brengt beide gebruikersstromen samen.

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

Voor de concrete vrijgave tellen een geslaagde restore en gebruik op het echte doeltoestel mee, naast de automatische tests. De testresultaten van T1–T12 horen bij hun toekomstige oplevering.
