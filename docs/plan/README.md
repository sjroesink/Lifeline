# Personal Life Analytics Platform

Dit is het functionele en technische implementatieplan voor een lokaal platform voor één eigenaar. De eerste versie beantwoordt een terugkerende vraag: *hoe heb ik vannacht geslapen en wat ging daaraan vooraf?* Op één tijdlijn komen de afgelopen Garmin-nacht, een zelfgekozen Home Assistant-sensor en eigen registraties van onder meer koffie, alcohol en klachten samen.

**Peildatum bronnenonderzoek: 2 december 2026.** De primaire bronnen staan bij de bijbehorende bevindingen. De projectmap was bij de inventarisatie leeg en bevatte geen Git-repository. D0 levert deze zeven documenten op. T1–T12 zijn toekomstige werkzaamheden.

## Status van uitspraken

| Aanduiding | Betekenis |
|---|---|
| Geverifieerd | De genoemde primaire documentatie of het gepubliceerde API-schema ondersteunt de uitspraak op de peildatum. Persoonlijke accountdata zijn nog niet getest. |
| Gekozen | Door de eigenaar bevestigd. |
| Voorstel | Beslissing of meetbaar acceptatiedoel voor de implementatie. Hieronder vallen de technische defaults in dit plan. |
| Open | Afhankelijk van het account, apparaat, de doelhost of een meting. De roadmap geeft aan hoe en wanneer de uitkomst wordt vastgesteld. |

## Besluiten en MVP-grens

**Gekozen:** de eerste versie richt zich op slaap en herstel, draait op Linux met Docker Compose en ondersteunt offline invoer op de telefoon. Na de MVP mag een apart inschakelbare communityconnector ontbrekende Garmin-gegevens aanvullen. Externe AI krijgt uitsluitend de gegevens die de eigenaar per verzoek goedkeurt.

**Voorgesteld:** bouw één ASP.NET Core-app met een achtergrondproces, React/TypeScript en PostgreSQL. Begin met de officiële Garmin Personal API, REST-historie uit Home Assistant, een snel dagboek en een dag- en nachtweergave. Breid daarna uit met voeding, weer, verdere Garmin-metrieken, experimenten, AI en MCP. Alle dagelijkse kernfuncties werken lokaal zonder AI-dienst.

**MVP-acceptatie:** registreer op de telefoon offline een koffie. Na verbinding verschijnt die precies één keer. Bekijk de volgende ochtend de koffie, de beschikbare Garmin-nacht en de gekozen kamersensor samen. Na een serverherstart en na herstel uit back-up zijn dezelfde registratie en nacht terug te vinden. Een ontbrekende meting heeft een zichtbare status.

## Leeswijzer en dekking van de opdracht

| Nr. | Gevraagd onderdeel | Waar uitgewerkt |
|---:|---|---|
| 1 | Functionele requirements | [Product, MVP en vervolg](01-product-en-ux.md#functionele-requirements) |
| 2 | Non-functionele requirements | [Kwaliteitsdoelen](01-product-en-ux.md#non-functionele-requirements) |
| 3 | API- en integratieonderzoek | [Garmin, Home Assistant en externe bronnen](02-bronnen-en-sync.md) |
| 4 | Softwarearchitectuur | [Modulaire monoliet](03-architectuur-en-data.md#modulaire-monoliet) |
| 5 | Architectuurdiagrammen | [Systeemdiagram](03-architectuur-en-data.md#modulaire-monoliet) en [gegevensrelaties](03-architectuur-en-data.md#entiteiten-en-relaties) |
| 6 | Datamodel en ERD | [Entiteiten, relaties en tijdsemantiek](03-architectuur-en-data.md#entiteiten-en-relaties) |
| 7 | Repositorystructuur | [Voorgestelde indeling](03-architectuur-en-data.md#repositorystructuur) |
| 8 | API-ontwerp | [REST-contracten](04-api-analyse-en-ai.md#rest-api) |
| 9 | Synchronisatiestrategie | [Backfill, checkpoints en herstel](02-bronnen-en-sync.md#synchronisatiecontract) |
| 10 | UX en schermindeling | [Mobiele schermen en offlinegebruik](01-product-en-ux.md#mobiele-schermen) |
| 11 | Statistische analyses | [Analyseeenheden, vraagdefinities en methoden](04-api-analyse-en-ai.md#statistische-analyses) |
| 12 | MCP-serverontwerp | [Tools, transport en toegang](04-api-analyse-en-ai.md#mcp-en-natuurlijke-taal) |
| 13 | Privacy en beveiliging | [Toegang, bronselectie en externe verwerking](05-beheer-en-beveiliging.md#privacy-en-toegang) |
| 14 | Teststrategie | [Testlagen en vrijgaveproeven](06-roadmap-en-tests.md#teststrategie) |
| 15 | Deploymentstrategie | [Installatie, upgrade en rollback](05-beheer-en-beveiliging.md#deployment) |
| 16 | Risico's en onzekerheden | [Openstaande verificaties](06-roadmap-en-tests.md#risicos-en-openstaande-verificaties) |
| 17 | Gefaseerde roadmap | [Bouwvolgorde](06-roadmap-en-tests.md#bouwvolgorde) |
| 18 | Taken, afhankelijkheden en acceptatie | [Taken D0 en T1–T12](06-roadmap-en-tests.md#bouwvolgorde) |

De productkeuzes staan in dit overzicht. Voor de uitvoering is de bronmatrix leidend bij claims over datadekking, het datamodel bij tijd en herkomst, en de roadmap bij de volgorde en vrijgavecriteria.
