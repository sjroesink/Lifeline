# Databronnen en synchronisatie

Onderzoeksdatum: **2 december 2026**. ‘Geverifieerd’ verwijst naar publieke primaire bronnen en bij Garmin ook naar de onderliggende OpenAPI-specificatie. De werkelijk gevulde velden, draaghistorie en instellingen van de eigenaar worden in T1 vastgesteld.

## Garmin Connect

**Geverifieerd.** De officiële Connect Personal API geeft een individu toegang tot de eigen gegevens. De eigenaar maakt in Garmin Connect Web een sleutel aan, accepteert de voorwaarden en kiest een looptijd van 30, 90, 180 dagen of één jaar. De sleutel is één keer zichtbaar. De backend wisselt hem via het tokenendpoint in voor een bearer-token van maximaal 24 uur, begrensd door de sleutelvervaldatum. Voor een nieuw token wordt de sleutel opnieuw gebruikt. Het persoonlijke programma gebruikt pull, met gezondheidsdata in JSON en activiteiten in JSON of het oorspronkelijke bestand. [Personal API FAQ](https://developer.garmin.com/gc-developer-program/personal/personal-faq) · [Garmin-programmavergelijking](https://developer.garmin.com/gc-developer-program/overview/)

### Beschikbaarheid en granulariteit

De volgende dekking is vastgesteld in de officiële Personal-specificatie. Bewaar de geleverde tijdstempels en eenheden. Meet de daadwerkelijke afstand tussen monsters op het eigen toestel. Een veld in het schema garandeert geen meting voor iedere gebruiker of dag. [Garmin Swagger](https://developer.garmin.com/gc-developer-program/personal/swagger-docs/) · [Officiële referentieclient](https://github.com/garmin/connect-personal-api-python)

| Meetwaarde | Levering en gebruik |
|---|---|
| HRV, inclusief nacht | Nachtgemiddelde en HRV-metingen met tijdstempels. Bewaar beide als eigen reeks. Ruwe slag-tot-slagintervallen vergen een afzonderlijk bevestigde bron. |
| Hartslag en rusthartslag | De dagrespons bevat een reeks en rusthartslag. Behoud meetmomenten en gaten. |
| Slaapduur, slaapfasen en slaapscore | Begin/einde, duur, seconden per fase, onmeetbare tijd en scores zijn opgenomen. Toon faseduren in de MVP. Een hypnogram vereist tijdsegmenten uit een bron die fasewisselingen daadwerkelijk levert. |
| Body Battery en stress | Body Battery heeft dagrapporten met tijdreeksen en dagkenmerken. Stress is als dagsamenvatting beschikbaar. Bevestig een afzonderlijke bron voor intradagstress. |
| Ademhalingsfrequentie | Dag-, slaap- en activiteitsstatistieken komen in het schema voor. Een continue reeks vereist eigen verificatie. |
| SpO₂ | De dagrespons heeft velden voor losse metingen, uurgemiddelden en slaapstatistieken. Houd deze resoluties afzonderlijk. |
| Stappen en calorieverbruik | Dagstappen en totale, actieve en basale kilocalorieën. Houd verbruik gescheiden van voedingsinname. |
| Activiteiten en trainingen | Gepagineerde activiteitenlijst, detail, uitgevoerde workout en download van origineel activiteitsbestand. Onderzoek geplande trainingsschema's apart wanneer daar behoefte aan is. |
| VO₂max | Datumreeks met sportfilter. Bewaar sport en meetdatum. |
| Trainingsbelasting en hersteltijd | Het activiteitenschema bevat `activityTrainingLoad`. Voor een reeks acute/chronische belasting of resterende herstelduur is geen gelijkwaardig persoonlijk endpoint vastgesteld. `recoveryHeartRate` beschrijft herstelhartslag. |
| Gewicht | Lifeline gebruikt `/weight-service/weight/all/{startDate}/{endDate}`. Elke weging heeft een gewicht in kilogram en een GMT-meetmoment in epochmilliseconden. De afzonderlijke `range`-route bevat ook gemiddelden en aangrenzende wegingen. |

### Historie, kosten en limieten

| Persoonlijke API-route | Maximaal gedocumenteerd venster per aanvraag |
|---|---:|
| Slaapoverzichten | 31 dagen |
| Stappen of stress | 28 dagen |
| Body Battery-dagrapporten | 31 dagen |
| Algemene dagsamenvattingen | Eén jaar |
| Alle wegingen | 364 dagen |

Een venster begrenst de aanvraag. Bepaal de vroegste gevulde datum per dataset met de eigen accountproef. In de onderzochte openbare Personal-documentatie is geen bindend verzoekquotum, prijstarief of gegarandeerde historische bewaartermijn vastgesteld. Controleer de voorwaarden bij aansluiting. Maak geen betaalde afhankelijkheid onderdeel van de standaardinstallatie. [Garmin Swagger](https://developer.garmin.com/gc-developer-program/personal/swagger-docs/) · [Personal API](https://developer.garmin.com/gc-developer-program/personal/personal-api/)

De eigenaar kan onder **Toon dekking → Meetgeschiedenis per herstelwaarde** de eerste en laatste lokaal bewaarde meetdag openen voor slaapduur, slaapscore, nachtelijke HRV en rusthartslag. Iedere dag met één bruikbare waarde uit de geselecteerde bron en in de verwachte eenheid telt mee. Gewiste dagen vallen buiten het overzicht. Selectie van een datum opent de dagvergelijking. De begindatum van het eerste horloge vraagt om een afzonderlijke bevestiging.

### Integratieroutes

| Route | Besluit en onderhoud |
|---|---|
| Officiële Personal API | Primaire adapter in C# met `HttpClient`, gedocumenteerde leesroutes en server-side sleutelbeheer. Houd vervaldatum en verbindingsstatus bij. Gebruik kleine gerichte mappings zodat een gewijzigde respons één dataset raakt. |
| Eigen export | Aanvullende bestandsadapter voor een accountarchief, wellness-FIT en originele activiteiten. Inventariseer vóór import de bestanden en rapporteer bekende, onbekende en dubbele items. [Garmin-exportdocumentatie](https://support.garmin.com/in-ID/?faq=W1TvTPW8JZ6LfJSfK512Q8) |
| Zakelijke Starter/Enterprise | Starter gebruikt push en omvat volgens Garmins vergelijking geen historische data. Enterprise kent commerciële voorwaarden en uitgebreidere historie. Personal past bij één eigenaar en vermijdt een publieke webhook. Zakelijke authenticatie gebruikt OAuth 2.0. [Programmavergelijking](https://developer.garmin.com/gc-developer-program/overview/) · [Zakelijke FAQ](https://developer.garmin.com/gc-developer-program/enterprise/program-faq/) |
| Communityconnector | **Gekozen voor na de MVP**, apart inschakelbaar voor een bevestigd hiaat. Het project `python-garminconnect` documenteert onder meer extra gezondheidsgegevens en trainingsbelasting. Houd login, MFA, sessies en afhankelijkheden geïsoleerd. Pin een versie, controleer de toepasselijke voorwaarden en vergelijk de uitkomst met een bekende dag. Bij incompatibiliteit pauzeert alleen deze verbinding. [Projectdocumentatie](https://github.com/cyberjunky/python-garminconnect) |

## Home Assistant

**Gedeelde toegang.** Bewaar in **Beheer → Home Assistant-koppeling** één langlevend toegangstoken voor de ingestelde `HA_URL`. Lifeline valideert het met `GET /api/` voordat het versleuteld wordt opgeslagen. Daarna gebruiken entityselectie, voorbeeldwaarden en nieuwe mappings hetzelfde token. Kies elke hoofdtoestand of elk numeriek attribuut als eigen reeks met een eigen ophaalinterval. Een bestaande mapping kan via **Gedeeld token gebruiken** overstappen. Een tokenvervanging behoudt de handmatige pauzestatus. Het overdraagbare archief bevat mappings en gegevens. Geef na herstel op een nieuwe installatie opnieuw een token op. [Home Assistant REST API](https://contributors.home-assistant.io/core/internals/rest-api/#authentication)

**Gebouwd en getest op 3 december 2026.** In **Beheer → Andere bron koppelen** kun je met **Bekijk de huidige waarde** de hoofdtoestand van één entity opvragen. Dezelfde knop toont na veldselectie de huidige waarde en eenheid. Voor een thermostaat kun je bijvoorbeeld `current_temperature` kiezen. Als de bron `temperature_unit` levert, volgt elke meting de meegestuurde eenheid. Een vaste eenheid is een optionele terugvalwaarde. Maak voor de hoofdtoestand een tweede bron en laat het attribuut leeg. Geschiedenis en live-updates bewaren per bron alleen het geselecteerde veld. Een ontbrekend veld geeft een onbekende waarneming. Bij ontbrekende detailhistorie blijft de attribuutreeks leeg. Het archief bewaart vanaf versie 6 ook de veldkeuze. De tests gebruiken een synthetische thermostaat. [Home Assistant over climate-entities](https://contributors.home-assistant.io/core/entities/climate/)

**Voorstel.** Gebruik in de MVP REST voor ontdekking en historische wijzigingen. De eigenaar kiest een entity, geeft die een betekenis en ziet enkele voorbeeldwaarden vóór opslag. Elke mapping heeft een stabiel intern ID, waardetype, broneenheid, doelmetriek, ruimte en gevoeligheidsklasse. Ondersteun numerieke metingen, tellers en toestanden. Een gewijzigde entity-ID is opnieuw te koppelen. Een vervangende sensor krijgt een nieuw bronsegment voor latere vergelijking.

**Geïmplementeerd.** Bij een hernoeming blijft de interne bron-ID gelijk. Als Recorder de historie overzet, kan de eigenaar de huidige naam vervangen. Als oude metingen onder de eerdere naam staan, legt de eigenaar het exacte wisselmoment vast in de tijdzone van Lifeline. De historische import splitst de dag op dat moment. Een uurstatistiek telt alleen mee als het hele uur binnen dezelfde naamperiode ligt. De liveverbinding volgt de actuele naam. Eerdere naamperioden en oorspronkelijke entity-ID’s in bronrecords gaan mee in het overdraagbare archief.

| Methode | Gebruik en beperkingen |
|---|---|
| REST | Ontdek met `GET /api/states`. Gebruik `GET /api/history/period/{start}` met expliciete `filter_entity_id`, `end_time` en waar nodig `significant_changes_only=0`. Gebruik een afzonderlijke HA-gebruiker met zo beperkt mogelijke rechten en een backend-token. [REST API](https://developers.home-assistant.io/docs/api/rest/) |
| Recorder en langetermijnstatistiek | Gedetailleerde historie blijft standaard tien dagen bewaard. Geschikte sensoren krijgen vijfminutenstatistieken en blijvend bewaarde uurstatistieken. Lees oudere uren via `recorder/statistics_during_period` als de geïnstalleerde versie en het statistic-ID dit ondersteunen. Bewaar gemiddelde, minimum, maximum of tellerstand expliciet. [History](https://www.home-assistant.io/integrations/history/) · [Recorder](https://www.home-assistant.io/integrations/recorder/) · [Recorder-WebSocket-opdrachten](https://github.com/home-assistant/core/blob/dev/homeassistant/components/recorder/websocket_api.py) |
| WebSocket | Na de MVP voor directe toestandsovergangen zoals beweging of computergebruik. Herstel onderbrekingen met begrensde REST-historie vanaf het laatste bevestigde tijdstip. Filter geselecteerde entities vóór opslag of logging. [WebSocket API](https://developers.home-assistant.io/docs/api/websocket/) |
| MQTT | Optioneel voor bestaande publicerende sensoren. Configureer onderwerp, veld, eenheid en tijdstempel. Een retained bericht geeft de laatst bewaarde stand. Historische replay vereist een afzonderlijk archief. [MQTT](https://www.home-assistant.io/integrations/mqtt/) |
| Recorder-databasebestand | Alleen voor een aparte import van een expliciet aangeleverde oude database of back-up. De reguliere collector werkt via de HA-interface. |

**Geïmplementeerd voor uurstatistieken.** De adapter vraagt metadata op voor de geselecteerde entity. Recorder onderscheidt de opslageenheid en de weergave-eenheid. Lifeline vraagt de weergave-eenheid expliciet aan als de metadataversie een eenheidsklasse levert. Bij een oudere versie controleert Lifeline de beschikbare metadata vóór en na het ophalen. Zonder bevestigde eenheid blijft het eenheidsveld leeg. Het bronrecord bewaart de gerapporteerde metadata, de aangevraagde eenheid en de oorspronkelijke uurregels binnen de gekozen dag. [Recorder-WebSocket-opdrachten](https://github.com/home-assistant/core/blob/dev/homeassistant/components/recorder/websocket_api.py) · [Berekening van de weergave-eenheid](https://github.com/home-assistant/core/blob/dev/homeassistant/components/recorder/statistics.py)

**Ophaalinterval.** In Beheer stel je per automatische bron in hoe vaak Lifeline de historie van vandaag opnieuw ophaalt. Dat interval is na het koppelen wijzigbaar. Als Recorder beide overgangen bewaart, kun je ook een beweging van twintig seconden terugvinden. Bij live-invoer krijgt iedere ontvangen verandering haar eigen tijdstip.

**Dagweergave.** In de tijdlijn kies je losse waarnemingen of tijdvakken van vijf of vijftien minuten. Elk tijdvak toont het gemiddelde, minimum en maximum en het aantal numerieke en totale waarnemingen. Iedere getalmeting weegt één keer mee. Een tijdvak met alleen een toestand zoals `unavailable` heeft geen gemiddelde. Lege tijdvakken worden overgeslagen en de UTC-offset onderscheidt de twee herhaalde uren bij wintertijd. Dezelfde selectie werkt voor onder meer temperatuur, vochtigheid, CO₂, luchtkwaliteit, geluid, licht, aanwezigheid, beweging en apparaatgebruik.

## Weer, luchtkwaliteit en pollen

Voeg na de MVP één Open-Meteo-adapter toe. Verstuur een gekozen, afgeronde locatie en datumbereik. Gebruik historische reanalyse voor temperatuur, luchtdruk en zonneschijnduur. ERA5 gaat terug tot 1940. De Air Quality API biedt UV-index, fijnstof en Europese pollen. Europese luchtkwaliteitsreanalyse is voor geschikte variabelen vanaf 2013 gedocumenteerd. Voor pollen gelden afzonderlijke grenzen aan model-, regio- en seizoensdekking. Controleer bij activering actuele quota en gebruiksvoorwaarden. [Historical Weather API](https://open-meteo.com/en/docs/historical-weather-api) · [Air Quality API](https://open-meteo.com/en/docs/air-quality-api) · [Gebruiksplannen](https://open-meteo.com/en/pricing)

Bewaar product/model, roosterlocatie, resolutie, eenheid, geldigheidstijd en eventueel uitgiftetijd. De gebruiker kan dan herleiden of een temperatuur ter plaatse gemeten is, een historische modelraming is of uit een gearchiveerde verwachting komt.

## Synchronisatiecontract

1. **Ontdekken.** Iedere adapter meldt datasets, resoluties, datumvensters en authenticatiestatus. Na selectie komen de laatste zeven dagen eerst. Vul daarna vanaf de gekozen historische startdatum aan.
2. **Ophalen.** Plan werk per verbinding, dataset en venster. Verwerk één Garmin-verzoek tegelijk en geef actuele data voorrang. Begin met een Garmin-sync elke zes uur, zeven lokale dagen overlap en wekelijks een herstelronde over dertig dagen. Een oudere periode kan handmatig opnieuw worden opgehaald.
3. **Vastleggen.** Registreer bronidentiteit, opvraagvenster, ontvangsttijd, inhoudshash, parser-versie en dekking. Bewaar alleen toegestane broninhoud. Schrijf genormaliseerde feiten, dekking en cursor voor een verwerkte pagina in één databasetransactie. Een crash vóór commit mag dezelfde pagina opnieuw aanbieden.
4. **Ontdubbelen.** Gebruik een bronrecord-ID waar beschikbaar. Anders geldt een adapterspecifieke sleutel, bijvoorbeeld verbinding, metriek, meettijd en bronkanaal. Een hash herkent een ongewijzigde payload. Gewijzigde inhoud op dezelfde natuurlijke sleutel maakt een revisie. Koppel API- en exportrecords alleen bij betrouwbare bronidentiteit. Toon twijfelgevallen voor beoordeling.
5. **Herstellen.** Respecteer bij HTTP 429 de wachttijd van de bron. Gebruik begrensde exponentiële retries met jitter voor time-outs en tijdelijke serverfouten. Vernieuw een verlopen access-token eenmaal. Bij ongeldige sleutels volgt herauthenticatie. Een onbekend schema gaat met foutreden in quarantaine. Houd een leeg bronantwoord, een mislukte aanvraag en een nog onbevraagd venster afzonderlijk bij.
6. **Beheren.** Toon per dataset laatste poging, laatste succes, oudste/nieuwste data, gaten, sleutelverval, volgende poging en aantallen toegevoegd, gewijzigd en overgeslagen. Bied pauzeren, hervatten, periode herstellen en lokaal opnieuw verwerken.
