# Architectuur en gegevensmodel

## Modulaire monoliet

**Voorstel.** Eén ASP.NET Core-app op .NET 10 LTS serveert de React/TypeScript-PWA, de domein-API en een `BackgroundService`. PostgreSQL bewaart feiten en duurzaam ingepland werk. Docker Compose start aanvankelijk de app en de database. Tailscale Serve op de Linux-host verzorgt private HTTPS-toegang. Voor één eigenaar vereenvoudigt dit transacties, upgrades, logging en herstel. [.NET-ondersteuningsbeleid](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) · [Tailscale Serve](https://tailscale.com/kb/1312/serve)

```mermaid
flowchart LR
    Phone["Telefoon · PWA met offline wachtrij"] -->|HTTPS via tailnet| App
    Agent["Geautoriseerde MCP-client"] -->|Later via private HTTPS| MCP
    subgraph Host["Eigen Linux-host"]
        App["ASP.NET Core · API en webinterface"] --> Domain["Registratie, catalogus en analyses"]
        MCP["MCP-leesinterface"] --> Reads["Begrensde analysevragen"]
        Reads --> Domain
        Worker["Achtergrondtaken"] --> Domain
        Domain --> DB[("PostgreSQL")]
        Worker --> Files["Lokaal volume voor bronbestanden"]
        App --> Files
    end
    DB -->|Inclusief maaltijdfoto's| Backup["Versleutelde back-up op tweede locatie"]
    Files --> Backup
    Garmin["Garmin en eigen export"] --> Worker
    HA["Geselecteerde HA-entities"] --> Worker
    Env["Weer en luchtkwaliteit"] --> Worker
```

| Module | Verantwoordelijkheid |
|---|---|
| Catalogus | Meetdefinities, eenheden, reeksen en versieerbare registratietypen. |
| Registratie | Handmatige invoer, dagboek, correcties, favorieten en bijlagen. |
| Integraties | Mogelijkheden ontdekken, brondata ophalen, normaliseren, cursor en dekkingsvenster bijhouden. |
| Analyse | Effectieve metingen lezen, dag- en nachtvensters maken, statistiek en experimenten uitvoeren. |
| Beheer | Verbindingen, autorisatie, taken, bronstatus, export, verwijdering en herstelstatus. |

De host beheert authenticatie en start de worker. Een kleine adapterinterface biedt mogelijkheden, ophalen en normaliseren. De domeinlaag beslist over eenheden, revisies en kwaliteit. Hergebruik dezelfde analysehandlers vanuit REST, MCP en de vraaginterface. Gebruik EF Core/Npgsql voor transacties en migraties, geparametriseerde SQL voor aggregaties. Een PostgreSQL-taaktabel met lease en vervaltijd maakt hervatten mogelijk. Bij gemeten CPU- of geheugendruk die mobiele invoer vertraagt, kan de worker vanuit hetzelfde image als apart proces draaien.

## PostgreSQL en groei

Begin met gewone tabellen, een B-tree op `(series_id, observed_at)` en gerichte aggregaten voor dag en nacht. Twintig sensoren die elke vijf minuten één punt leveren geven circa 2,1 miljoen punten per jaar en 10,5 miljoen in vijf jaar. Garmin, bestanden en foto's komen daar nog bij. Meet in de pilot werkelijke aantallen, bytes per punt inclusief indexen, bronvolume en back-upduur.

Test met vijf jaar synthetische data op de doelhost, tijdens actieve synchronisatie. De doelen zijn p95 minder dan twee seconden voor een dagoverzicht en minder dan drie seconden voor een jaartrend. Gebruik eerst `EXPLAIN ANALYZE`, vooraggregatie en zo nodig maandpartities. Bij overschrijding van responstijd of opslagbudget vergelijk je vervolgens dezelfde workload met TimescaleDB. Kies de extensie als hypertables, compressie of continue aggregaten op de doelhost aantoonbaar winst geven én de herstelproef slaagt. [PostgreSQL-partitionering](https://www.postgresql.org/docs/current/ddl-partitioning.html) · [Timescale continuous aggregates](https://www.tigerdata.com/docs/learn/continuous-aggregates)

## Entiteiten en relaties

Het ERD toont de kernrelaties voor metingen, registraties en berekeningen. Iedere conditie in de tabel eronder geldt ook wanneer een bron maar één tijdstip, een lokale datum of een open interval levert.

```mermaid
erDiagram
    CONNECTION ||--o{ SERIES : levert
    METRIC ||--o{ SERIES : beschrijft
    SERIES ||--o{ OBSERVATION : bevat
    CONNECTION ||--o{ SOURCE_RECORD : ontvangt
    SOURCE_RECORD ||--o{ OBSERVATION : onderbouwt
    CONNECTION ||--o{ SYNC_WINDOW : volgt
    ENTRY_TYPE ||--o{ TYPE_VERSION : definieert
    TYPE_VERSION ||--o{ FIELD_DEF : bevat
    TYPE_VERSION ||--o{ ENTRY : valideert
    ENTRY ||--o{ ENTRY_VALUE : bevat
    FIELD_DEF ||--o{ ENTRY_VALUE : typeert
    ENTRY ||--o{ ATTACHMENT : illustreert
    CALC_VERSION ||--o{ AGGREGATE : berekent
    METRIC ||--o{ AGGREGATE : benoemt
    EXPERIMENT ||--o{ PHASE : plant
```

| Entiteiten | Invarianten en gedrag |
|---|---|
| Metric, Series, Observation | Een metriek definieert betekenis, waardetype, canonieke eenheid en geldige aggregatie. Een reeks koppelt die aan bron, apparaat of ruimte. Observaties hebben een punt of interval, getypeerde waarde, originele eenheid, kwaliteit en eventuele onzekerheidsgrenzen. Modelleer tellers, momentmetingen en toestanden expliciet. |
| EntryType, TypeVersion, FieldDef, Entry, EntryValue | Veldtypen zijn getal, schaal, keuze, hoeveelheid met eenheid, tekst, boolean of tijd. Valideer verplichte velden en schaalgrenzen op de server. Bestaande registraties blijven aan hun oorspronkelijke definitie gekoppeld. Nieuwe velden en typen vereisen geen migratie. |
| Voeding en bijlagen | Gebruik in de voedingsfase relationele maaltijdregels, voedingsmiddel, hoeveelheid, portie-eenheid en versie van de voedingsreferentie. Foto's staan op een privévolume met hash en verwijzing. Bewaar bij een berekend voedingstotaal de gebruikte hoeveelheden en referentieversie. |
| SourceRecord, revisies en correcties | Bewaar oorspronkelijke bytes of afgebakende bronpayload, inhoudshash, bron-ID en parser-versie. JSONB past bij broninvoer en adapterconfiguratie. Veelgebruikte analysevelden blijven getypeerd. Een correctie verwijst naar de oorspronkelijke observatie en heeft voorrang in de effectieve leesweergave. Een volgende sync behoudt de correctie. |
| CalcVersion, Aggregate, Experiment en Phase | Bewaar formuleversie, parameters, invoerperiode, invoerversie en kwaliteitsdekking. Bij een bronwijziging of correctie worden afhankelijke dagen, nachten en voortschrijdende vensters gemarkeerd voor herberekening. Publiceer nieuwe berekeningen atomair. Experimentfasen blijven gekoppeld aan hun vooraf vastgelegde protocolversie. |

**Implementatiebesluit voor foto's (2 december 2026).** Elke maaltijd kan één foto van maximaal 768 × 768 pixels krijgen. De tabel `meal_photos` staat op het privévolume van PostgreSQL en bevat een eigen foto-ID, de verwijzing naar de maaltijd, de beeldbytes en een SHA-256-controlesom. Daardoor legt één transactie maaltijd en foto vast en dekt één databasesnapshot beide bij herstel. Het ZIP-archief bevat de beelden als afzonderlijke BMP-bestanden. Bij vervanging of verwijdering bewaart het privéregister het oude foto-ID, zodat terugzetten van een oudere back-up die foto kan overslaan.

## Tijd, herkomst en onzekerheid

**Geïmplementeerd voor slaapduur en slaapscore.** De import schrijft bronwaarden in `nights`. Elke handmatige wijziging voegt een revisie toe aan `night_corrections` met bronsleutel, ontwaakdatum, registratietijd en de waarden die de eigenaar zag. Een leeg correctieveld volgt de bron. De leesweergave `effective_nights` past per veld de laatste revisie toe op de actuele import. De vergelijking met Garmin blijft bij de bronwaarden. Bij gelijktijdige wijzigingen controleert de schrijfroute de revisie én de bekeken bronwaarden. Een gewiste nacht verwijdert alle gekoppelde revisies. Het overdraagbare archief bewaart vanaf versie 8 beide tabellen.

- **Gebeurtenis of meting.** Sla `observed_at` of een halfopen interval `[start_at,end_at)` op. Voor een lopende klacht of ziekte kan het einde nog onbekend zijn.
- **Registratie en ontvangst.** `recorded_at` is het eigenlijke registratiemoment, `ingested_at` de ontvangst op de server. Bij terugdateren in vliegtuigmodus kunnen beide verschillen van de gebeurtenistijd.
- **Zone en precisie.** Bewaar UTC-instant, bronoffset, IANA-zone indien bekend en oorspronkelijke kalenderdatum voor daggegevens. Een datum zonder tijd blijft een datum. Standaard geldt Europe/Amsterdam, instelbaar voor reizen. Bewaar een gerapporteerd tijdvenster wanneer de eigenaar alleen ‘vanmiddag’ weet.
- **Dagen en nachten.** Daggrenzen volgen de lokale kalender, inclusief dagen van 23 en 25 uur. Een nacht krijgt de lokale ontwaakdatum. Blootstelling vóór die nacht wordt berekend ten opzichte van het feitelijke slaapbegin.
- **Oorsprong per waarde.** Label gemeten, handmatig gerapporteerd, geschat of afgeleid. Bewaar de invoermethode onafhankelijk daarvan. Een via AI ingevoerd en bevestigd aantal koppen blijft gerapporteerd, terwijl de daaruit berekende cafeïne een schatting kan zijn.
- **Dekking.** Bewaar oorspronkelijke en afgeleide resolutie, kwaliteit en eventuele onzekerheidsgrenzen. Houd ontbrekende invoer, meetuitval en een expliciete nul uit elkaar. Een uurstatistiek behoudt haar samenvattingsfunctie bij import en herberekening.

## Repositorystructuur

Onderstaande `src`-, `tests`- en `deploy`-paden beschrijven de latere implementatie. D0 bevat uitsluitend de documenten onder `docs/plan/`.

```text
docs/plan/
  README.md
  01-product-en-ux.md
  02-bronnen-en-sync.md
  03-architectuur-en-data.md
  04-api-analyse-en-ai.md
  05-beheer-en-beveiliging.md
  06-roadmap-en-tests.md
src/Host/       ASP.NET Core, compositie, endpoints en worker
src/Modules/    Catalog, Journal, Integrations, Analytics, Admin
src/Web/        React, TypeScript, service worker en IndexedDB
tests/          Unit-, contract-, PostgreSQL- en mobiele end-to-endtests
deploy/         Compose en beheerbestanden
```
