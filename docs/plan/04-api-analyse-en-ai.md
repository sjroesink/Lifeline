# API, analyses, experimenten en AI

De REST-API, MCP-tools en natuurlijke-taalinterface gebruiken dezelfde lokale query- en analyseservices. Daardoor krijgen het dashboard en een agent bij dezelfde gegevens, periode en berekeningsversie dezelfde uitkomst.

## REST-API

**Geïmplementeerd.** De eigenaar kan het OpenAPI-contract ophalen via `GET /api/v1/openapi/v1.json`. De host leidt de routes af uit de endpointregistratie en beschrijft de sessiecookie en de vereiste schrijfheader. De PWA gebruikt de gegenereerde TypeScript-typen voor aanmelden, offline dagboekinvoer, ontvangstcontrole, versiegebonden correctie en verwijdering, Garmin-accountinstellingen, bronstatussen, meetreeksen en dagaggregaties. De releasetest vergelijkt de typen met het contract uit de gebouwde container. Bij bestaande SQL-rapporten is de veldbeschrijving nog gedeeltelijk. De generatieopdracht staat in de [ontwikkelhandleiding](../../README.md#development-and-verification).

**Ontwerpafspraak.** Gebruik de prefix `/api/v1`, ISO 8601, expliciete eenheden en consistente validatiefouten. Tijdstempelvensters zijn halfopen. Bij kalenderdagselecties specificeert de route of de einddatum meetelt.

| Route | Gedrag |
|---|---|
| `GET /metrics`, `GET /series`, `GET /series/{id}/points` | De reekscatalogus onderscheidt bron, dataset, metriek en eenheid. Kies voor punten een bron, `metric` en `day`, eventueel met `dataset` en `unit`. Met `pageSize=1..1000` geeft de server `points` en `nextCursor`. Geef de cursor ongewijzigd mee als `cursor` bij dezelfde selectie. Een lege vervolgcursor (`null`) markeert het einde. De sortering gebruikt het exacte meetmoment en de dataset. Begin opnieuw bij de eerste pagina om tussentijdse imports vóór de cursor te zien. Een aanvraag zonder paginaparameters levert de bestaande lijst van maximaal 10.000 punten. |
| `GET /series/{id}/daily` | Geïmplementeerd voor één bron, dataset, metriek en eenheid. Geef per opgeslagen kalenderdag het aantal registraties, aantal getalwaarden, minimum, mediaan en maximum. De periode `from` tot en met `to` is maximaal 366 dagen. De catalogus met `byDataset=true` biedt de resoluties afzonderlijk aan. |
| `GET/POST /entry-types`, `GET/POST /entries`, `PATCH/DELETE /entries/{id}` | Versieer definities en valideer getypeerde velden. De client genereert een UUID. Replay met dezelfde inhoud geeft hetzelfde resultaat, afwijkende inhoud voor dezelfde UUID geeft 409. Correctie gebruikt ETag en If-Match om gelijktijdige wijzigingen te signaleren. |
| `GET /days/{date}`, `GET /timeline`, `POST /analyses/compare` | Dagweergave, tijdlijn en deterministische vergelijking inclusief bron, zone, eenheid, groepsgrootte en ontbrekende waarden. |
| `POST /connections`, `POST /connections/{id}/discover`, `PUT /connections/{id}/mappings` | Configureer een bron, test mogelijkheden en bewaar de gekozen selectie. Geheimen zijn uitsluitend schrijfbaar. |
| `POST /connections/{id}/sync`, `GET /jobs/{id}` | Vraag historie of incrementele sync aan. Langlopende opdrachten geven 202 met taak-ID. |
| `GET /connections/{id}/coverage/garmin-recovery?from=YYYY-MM-DD&to=YYYY-MM-DD` | Alleen de eigenaar kan voor maximaal 366 kalenderdagen (beide grenzen inbegrepen) slaapduur, slaapscore, nachtelijke HRV en rusthartslag van de gekozen Garmin-bron opvragen. De lokale CSV vermeldt de methode `garmin-recovery-check-v1`. Referentiewaarden uit Connect blijven op het toestel. |
| `GET /connections/{id}/coverage/home-assistant?day=YYYY-MM-DD` | Toont de eigenaar de laatste detail- en Recorder-import voor deze sensordag. Per soort waarneming en eenheid zijn aantal, laatste waarde en tijdstip van de lokaal bewaarde metingen zichtbaar. De daggrenzen volgen de ingestelde tijdzone. |
| `POST /exports`, `POST /deletions`, later `/experiments` en `/ai/drafts` | Beheertaken met afgebakende selectie. AI-concepten krijgen bij expliciete bevestiging hun definitieve registratie-ID's. |

## Statistische analyses

Maak één reproduceerbare analysetabel per vraag. Voor slaap is de eenheid één nacht, voor hoofdpijn een dag of een episode met een vooraf bepaald terugkijkvenster. Duizenden sensormetingen binnen een nacht vertegenwoordigen één nacht in een vergelijking tussen nachten.

| Vraag | Operationele definitie |
|---|---|
| Alcohol en HRV | Vergelijk volgende nachten na vastgelegde alcohol met nachten na expliciet alcoholvrije dagen. Toon hoeveelheid, aantal nachten en verschil in nachtelijke HRV in ms. |
| Cafeïne na 14.00 uur en slaap | Gebruik de lokale blootstellingsdag tot het werkelijke slaapbegin. Vergelijk met expliciet bevestigde dagen zonder late cafeïne. De dagafsluiting ‘drankregistratie compleet’ maakt een interpreteerbare controlegroep mogelijk. |
| Slaapkamertemperatuur | Bereken tijdgewogen temperatuur en dekking binnen de slaapepisode. Toon spreiding en aantal nachten per temperatuurgebied. Houd rekening met seizoen en sensorverplaatsing. |
| Hoofdpijn en voeding | Leg ingrediënten of andere blootstellingen naast vooraf gekozen 6-/24-uursvensters. Vergelijk met ingevulde klachtenvrije perioden. Splits onbekende maaltijden en ontbrekende dagboeken uit. |
| Ziekte en rusthartslag | Lijn episoden uit op de gemelde eerste ziektedag. Vergelijk voorafgaande dagen met een eerdere persoonlijke baseline. Toon het aantal afzonderlijke ziekte-episoden. |
| Training, herstel en energie | Koppel trainingstijd, duur en beschikbare belasting aan de volgende nacht en dag. Analyseer energie per weekdag en meettijd. Rapporteer hoe vaak de eigenaar op elk tijdstip daadwerkelijk registreerde. |

### Methoden en rapportage

De trainingsanalyse koppelt activiteiten op begintijd aan het halfopen interval tussen het ontwaken op de vorige lokale dag en het inslapen vóór de gekozen ochtend. Beide slaapepisoden moeten eenduidig zijn en dezelfde bron hebben. Het rapport toont per nacht het aantal sessies, de geregistreerde duur, de beschikbare trainingsbelasting en de verstreken uren tussen de laatste start en het inslapen. Overeenkomende FIT- en API-sessies tellen één keer. Bij conflicten, overlappende trainingen of een activiteit die tijdens de slaap doorloopt valt het venster af.

Een venster zonder training vereist voor iedere geraakte lokale datum een volledig opgehaalde Garmin-activiteitenlijst die tot het einde van dat deelvenster reikt. Oudere ongevalideerde lijsten worden via de bestaande wachtrij opnieuw opgehaald. Trainingen uit een losse FIT-import kunnen het bestaan van een training aantonen. Het rapport vermeldt bij die nacht of de lijst volledig is. Slaapduur, slaapscore, nachtelijke HRV, rusthartslag en gerapporteerde energie hebben elk een eigen aantal bruikbare nachten. Voor energie telt de mediaan van de registraties na het ontwaken tot lokale middernacht zodra de dag voorbij is. Vanaf vijf uitkomsten in beide groepen verschijnt het verschil in medianen. De route is `GET /api/v1/analyses/training-recovery?end=YYYY-MM-DD&days=30&metric=hrv`.

De geïmplementeerde voedingsvraag gebruikt het eerste gemelde begin per lokale hoofdpijndag en hetzelfde lokale tijdstip zeven dagen eerder. De periodekeuze begrenst de begindagen. Controles mogen in de voorafgaande week liggen. Beide vensters omvatten de voorgaande 6 of 24 verstreken uren, inclusief de ondergrens. Een controledag vereist een expliciete dagbevestiging in de platformtijdzone. Een overlappende gemelde hoofdpijnperiode of een tegenstrijdige hoofdpijnvrije dag valt af, evenals een niet-bestaande of dubbelzinnige lokale controlekloktijd.

Voor beide vensters moeten alle geraakte kalenderdagen als volledig voedingsdagboek bevestigd zijn en alle maaltijden een ingrediëntenlijst hebben. Een bevestigde lege periode is bruikbaar. De telling groepeert ingrediëntnamen zonder onderscheid naar hoofdletters en telt elk ingrediënt maximaal één keer per venster. Het verschil in procentpunten verschijnt vanaf vijf bruikbare paren. Een ontbrekend dagboek en een onbekende maaltijd kunnen bij hetzelfde paar voorkomen. De analyse gebruikt gedocumenteerde blootstelling en geeft geen individuele risicoschatting. De route is `GET /api/v1/analyses/food-headache?end=YYYY-MM-DD&days=28&hours=6`.

- **MVP.** Toon individuele punten, een voortschrijdend gemiddelde over zeven dagen, mediaan, groepsverschil en aantal bruikbare nachten. Vermeld uitgesloten en onbekende dagen. Bij minder dan vijf nachten in een groep blijven waarnemingen en dekking zichtbaar en vervalt de groepsinterpretatie. Vijf is een productdrempel.
- **Baseline en afwijkingen.** Gebruik uitsluitend voorafgaande gegevens. Start met 28 dagen, mediaan en mediane absolute afwijking, met minimaal 14 geldige dagen. Bij nulspreiding vervalt de gestandaardiseerde afwijkingsscore. Toon sensorwisselingen en ziekteperioden naast een afwijking.
- **Verbanden.** Begin met Spearman voor monotone relaties. Toon spreidingsdiagram, effectrichting, effectgrootte, geldige paren en ontbrekende waarden. Leg voor vertraagde effecten de richting vast, bijvoorbeeld blootstelling op dag t tegen de daaropvolgende nacht. Beperk standaard tot vooraf gekozen vertragingen.
- **Onzekerheid.** Houd rekening met seriële afhankelijkheid via blokbootstrap of regressie met gecorreleerde fouten wanneer de reeks lang genoeg is. Controleer trend, week- en seizoenspatroon, training, ziekte, alcohol, reis en draaggedrag. Bied gecorrigeerde regressie pas aan bij voldoende variatie, dekking en vrijheidsgraden. Toon gevoeligheid voor het weglaten van ziekte- of reisdagen. [Tijdreeksregressie met vertraagde voorspellers](https://otexts.com/fpp3/lagged-predictors.html)
- **Verkenning met veel combinaties.** Label een correlatiematrix als verkennend en toon per cel het aantal waarnemingen. Corrigeer bij significantietoetsen de familie van getoetste metriek-/vertragingscombinaties voor meervoudig toetsen. Gebruik formuleringen als ‘op deze geregistreerde nachten hing X samen met Y’. Resultaattemplates trekken geen automatische causale of medische conclusies.

## Persoonlijke experimenten

Leg vooraf hypothese, primaire uitkomst, fasegrenzen, blootstellingsregel, meetmomenten en gewenste duur vast. Ondersteun eerst baseline en interventie, bijvoorbeeld twee weken gebruikelijke routine en twee weken zonder cafeïne na 12.00 uur. Dezelfde opzet past bij een alcoholvrije periode, andere slaapkamertemperatuur, vaste bedtijd, verschillende trainingsroutines of voedingspatronen. Registreer dagelijks naleving, gemiste metingen en afwijkende omstandigheden. Bewaar het protocol met versie en maak latere wijzigingen zichtbaar.

Rapporteer na afloop beide fasen op dezelfde tijdas, groepsgrootte, naleving, verschil in oorspronkelijke eenheden en onzekerheid waar schatbaar. Benoem bij een eenvoudige voor/na-opzet tijdtrend en gelijktijdige veranderingen. Voeg daarna herhaalde AB/BA-blokken, optionele randomisering en een vooraf gekozen uitwasperiode toe. Een korte proef blijft zichtbaar wanneer er te weinig gegevens zijn voor een betrouwbare effectschatting. [CENT-richtlijn voor N-of-1-onderzoek](https://doi.org/10.1136/bmj.h1793)

## AI-ondersteunde invoer

1. **Verzamelen.** Ondersteun Nederlandse tekst, korte spraak en een maaltijdfoto. Geef de parser de lokale referentiedatum, tijdzone en beschikbare registratietypen.
2. **Extraheren.** De adapter levert een schema-gevalideerde lijst van concepten met bronfragment, tijdprecisie en ontbrekende velden. Uit ‘Om acht uur twee boterhammen met kaas gegeten, drie koppen koffie gedronken en vanmiddag lichte hoofdpijn gehad’ volgen drie kaartjes. Acht uur hoort bij de maaltijd. De koffie heeft een hoeveelheid van drie en een nog onbevestigd tijdstip. ‘Vanmiddag’ wordt een tijdvenster. Cafeïne en voedingswaarde blijven geschat zolang portie en referentie onzeker zijn.
3. **Bevestigen.** De eigenaar kan ieder kaartje aanpassen of verwijderen en de rest in één transactie bewaren. Herhaalde bevestiging produceert dezelfde registraties. Bij een mislukte extractie blijft de oorspronkelijke invoer beschikbaar voor handmatige verwerking.
4. **Lokaal verwerken.** Gebruik whisper.cpp voor transcriptie en een lokaal Ollama-model met schema-uitvoer. Een visionmodel kan zichtbare ingrediënten en porties voorstellen. Bereken voedingswaarden deterministisch uit bekende hoeveelheden en een versieerbare referentie, bijvoorbeeld een lokaal geselecteerde FoodData Central-dataset. Benchmark Nederlandse invoer en doorlooptijd op de eigen hardware vóór modelkeuze. [whisper.cpp](https://github.com/ggml-org/whisper.cpp) · [Ollama structured outputs](https://docs.ollama.com/capabilities/structured-outputs) · [Ollama vision](https://docs.ollama.com/capabilities/vision) · [FoodData Central-downloads](https://fdc.nal.usda.gov/download-datasets/)
5. **Extern verwerken.** Gebruik als eerste referentie een provider met schema-uitvoer en beeldinvoer, bijvoorbeeld de betaalde Gemini API. Toon per verzoek provider, doel, exacte tekst, afbeelding of aggregaten en toepasselijke gegevensinstellingen. Alleen de goedgekeurde payload mag vertrekken. Verwijder fotometadata en maak spraak lokaal tot tekst wanneer alleen tekst is vrijgegeven. Een mislukte lokale poging schakelt nooit vanzelf de cloud in. [Gemini structured output](https://ai.google.dev/gemini-api/docs/structured-output) · [Gemini API-voorwaarden](https://ai.google.dev/gemini-api/terms)

## MCP en natuurlijke taal

Gebruik de officiële C#-SDK. Bied na de MVP één private Streamable HTTP-endpoint `/mcp`, bij installatie uitgeschakeld. Een ingeschakelde client krijgt leesrechten voor geselecteerde gegevensklassen. Gebruik OAuth-resource discovery, clientregistratie of vooraf geregistreerde clients, korte tokens, audience-validatie en intrekbare scopes. Een lokale agent bereikt de server via het tailnet. Voor een gehoste agent zonder private route gebruikt de eigenaar de lokale vraaginterface en geeft per verzoek gegevens vrij. [MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) · [MCP-transports](https://modelcontextprotocol.io/specification/latest/basic/transports) · [MCP-autorisatie](https://modelcontextprotocol.io/specification/latest/basic/authorization)

| Tool | Resultaat |
|---|---|
| `list_metrics`, `get_coverage` | Toegestane catalogus, eenheden, bronnen, resoluties en beschikbare perioden. |
| `get_series`, `search_events` | Begrensde punten of gestructureerde gebeurtenissen met cursor. Vrije tekst vereist een eigen scope. |
| `compare_periods`, `compute_correlation` | Server-side groepsstatistieken, effectgrootte, methode, lag, dekking en beperkingen. |
| `detect_anomalies`, `analyze_experiment` | Afwijkingen tegen versieerbare baseline of resultaat per vooraf vastgelegde fase. |
| `summarize_period` | Deterministische samenvatting met feiten en verwijzingen naar onderliggende resultaten. Een model kan die desgewenst verwoorden. |

Handhaaf de toegang in toegestane queryhandlers en met een PostgreSQL-leesrol op geselecteerde views. Geef standaard alleen aggregaten vrij. Stel maxima in voor bereik, reeksen, rijen, uitvoergrootte en rekentijd. Elke uitkomst bevat periode, tijdzone, eenheden, n, dekking en berekeningsversie. De toolinterface biedt geen SQL-uitvoering of generieke bestandsleesfunctie.

Voor *‘Slaap ik slechter na late koffie?’* haalt de interface de relevante metrieken en dekking op, kiest een goedgekeurd analysesjabloon en toont het tijdvenster. De server rekent lokaal. Bij externe AI ziet de eigenaar de precieze resultaatset vóór overdracht. Een client-scope en toestemming voor verzending naar een provider zijn afzonderlijke controles. Vrije notities worden bij verwerking als gegevens behandeld.
