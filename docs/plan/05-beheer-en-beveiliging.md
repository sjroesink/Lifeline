# Beheer, beveiliging en herstel

De installatie heeft één eigenaar. Telefoon, Linux-host, Home Assistant, back-updoel en eventuele externe diensten hebben afzonderlijke toegangsgrenzen. Het dagboek, opgeslagen metingen en lokale analyses blijven bruikbaar wanneer een externe bron of AI-provider uitvalt.

## Privacy en toegang

| Onderwerp | Voorgestelde uitvoering en controle |
|---|---|
| Eigenaarsaccount | Gebruik ASP.NET Core Identity, beveiligde sessiecookie en CSRF-bescherming. Beperk tailnet-toegang tot de eigen apparaten. Bind de app op de host aan loopback achter Tailscale Serve. PostgreSQL blijft op het interne Compose-netwerk. Test op de echte telefoon en controleer weigering buiten de toegestane route. [Tailscale Serve](https://tailscale.com/kb/1312/serve) |
| Geheimen | Versleutel de Garmin-sleutel, het HA-token en eventuele AI-sleutels onder een afzonderlijk hostgeheim. Mount het geheim read-only met beperkte Linux-rechten. Houd database, sleutelring en herstelgeheim apart herstelbaar. Sleutels en tokens komen niet in de PWA, repository, exports of logs. |
| Gegevens van huisgenoten | Laat de eigenaar expliciet entities en attributen selecteren. Persoonslocatie, camera, media-inhoud en apparaten van huisgenoten zijn standaard uitgesloten. Toon bij ontdekking alleen noodzakelijke metadata. Bewaar in een gedeelde ruimte hoogstens de gekozen omgevingsmeting. Sla een volledige HA-respons met niet-geselecteerde huishouddata niet op als raw-data. |
| Bestanden | Privévolume buiten de webroot, servergegenereerde namen, bestandstype- en groottelimieten, autorisatie bij lezen en veilige extractie van archieven. Een origineel met gevoelige metadata delen vereist een eigen selectie. |
| Externe verwerking | Externe AI staat uit bij installatie. Houd voor iedere verzending doel, provider, gegevenscategorie en toestemming bij zonder de inhoud opnieuw te loggen. Controleer toepasselijke bronvoorwaarden voordat gegevens voor externe verwerking beschikbaar komen. De eigenaar ziet exact wat het toestel verlaat. |
| Offline toestel | Op een vertrouwd toestel staan tijdelijk favorieten, definities en wachtende registraties. Toon de wachtrij vóór ontkoppeling. Een nog niet gesynchroniseerde registratie valt buiten de serverback-up. Zie [offlinegedrag](01-product-en-ux.md#offline-vastleggen). |

## Deployment

1. Gebruik een Linux-host of VM met Docker Compose en persistente volumes. Pin ondersteunde imageversies en afhankelijkheden. Draai systeemprocessen in UTC en stel de projecttijdzone expliciet in.
2. Start database en webhost met worker, sluit lokale volumes en geheimen aan en configureer private HTTPS. Maak het eigenaarsaccount aan en controleer de mobiele route vóór het activeren van gegevensbronnen.
3. Configureer dagelijks de back-uptaak naar een tweede apparaat of schijf. De meegeleverde systemd-gebruikerstimer plant elke nacht om 02.00 UTC een back-up. Controleer het eerste snapshot en de bereikbaarheid van het afzonderlijk bewaarde herstelgeheim. [Installatie en controle van de timer](../../README.md#nightly-backups-on-linux)
4. Test een upgrade vooraf op een herstelde kopie. Maak vóór productie-upgrade een consistente back-up. Voer migraties één keer als deploymentstap uit en neem de nieuwe app na geslaagde migratie en readiness-check in gebruik.
5. Bij incompatibele migraties herstelt de beheerder database, bestanden en toepassingsversie vanuit hetzelfde herstelpunt. Controleer een bekende dag en de stand van syncjobs voordat periodiek ophalen hervat.

## Monitoring en beheerinterface

Toon per verbinding én dataset laatste poging/succes, laatste bronmeting, volgende poging, sleutelverval, achterstand, rijen toegevoegd/gewijzigd/overgeslagen en bekende dekkingsgaten. Maak onderscheid tussen ‘bron gaf geen data’, ‘ophalen mislukt’ en ‘nog te verwerken’. De eigenaar kan pauzeren, hervatten, een tijdvenster opnieuw aanvragen of al aanwezige brondata opnieuw verwerken.

Bewaak daarnaast syncduur, vrije schijfruimte, database- en bestandsgroei, back-upleeftijd en laatste geslaagde herstelproef. Gebruik gestructureerde logs met taak-ID, bron-ID, venster, tellingen en foutklasse. Laat authheaders, gevoelige querypayloads, notities en ruwe meetwaarden weg. De [synchronisatiestrategie](02-bronnen-en-sync.md#synchronisatiecontract) beschrijft retries, herauthenticatie en quarantaine bij gewijzigde API's.

## Back-up en herstel

Beheer toont sinds de eerste gemelde operationele back-up het tijdstip van de gegevenskopie en de leeftijd. Een herstelproef heeft een afzonderlijk tijdstip en vermeldt welk herstelpunt is beproefd. Het script meldt een proef op verse volumes terug bij de oorspronkelijke installatie na controle van de image, gereedheid, installatie-identiteit, gepauzeerde bronnen en afwezigheid van mobiele toegangsgegevens. Een proef in CI levert alleen bewijs voor de testinstallatie.

**Geïmplementeerd voor Compose.** Een nieuw herstelpunt bewaart de image van de draaiende applicatie samen met de database en sleutelring. Bij herstel laadt het script die image en controleert het de SHA-256-ID vóór het opstarten van PostgreSQL. Zo kan een oude applicatie op compatibele hardware terugkomen zodra haar tag is verplaatst of de registry onbereikbaar is. PostgreSQL volgt de Compose-configuratie. Bij een ouder herstelpunt zonder applicatiearchief kiest de beheerder de bijbehorende versie. [Back-up en herstel in de installatiehandleiding](../../README.md#storage-and-recovery)

**Voorstel.** Maak elke nacht een consistente PostgreSQL-dump met een bestandsmanifest en alle bijbehorende immutable bronbestanden en foto's. Voorkom fysieke bestandsverwijdering tijdens opname. Controleer dat elk object waar de dump naar verwijst in de back-up zit. Versleutel met restic naar een tweede apparaat of schijf en houd de herstelsleutel afzonderlijk beschikbaar. Bewaar 14 dagelijkse, 8 wekelijkse en 12 maandelijkse herstelpunten. [PostgreSQL pg_dump](https://www.postgresql.org/docs/current/app-pgdump.html) · [restic](https://restic.readthedocs.io/en/stable/045_working_with_repos.html)

**Herstelproef.** Test ieder kwartaal op een lege host met een beschikbaar herstelpunt, bijbehorende applicatieversie, sleutelring en herstelgeheim. Herstel database en bestanden, controleer aantallen en hashes, pas latere verwijderverzoeken opnieuw toe en verifieer bronkoppelingen, een bekende registratie en een voorbeeldanalyse. Geef de herstelde installatie daarna vrij. Doelen zijn maximaal 24 uur gegevensverlies op de server en herstel binnen vier uur op beschikbare vervangende hardware.

## Export en verwijdering

- **Draagbare export.** Lever metingen als CSV, gebeurtenissen en definities als JSON, bestanden afzonderlijk en alles met manifest, eenheden, tijdzones en definities van berekeningen. Test een export-import-rondgang afzonderlijk van technisch herstel uit back-up.
- **Selectieve verwijdering.** Toon de selectie en verwerk effectieve feiten, revisies, relevante raw-data, bijlagen en afgeleiden. Leg selectief uitgesloten bronbereiken vast tegen herimport. Een gedeelde bronpayload met verwijderde informatie moet worden verwijderd of teruggebracht tot het toegestane deel.
- **Herstel na verwijdering.** Oude versleutelde back-ups verstrijken volgens retentie. Zorg dat het minimale register van latere verwijderverzoeken bij herstel beschikbaar is, ook wanneer de gekozen dump ouder is. Pas het toe vóór toegang en sync, zodat een herstelactie verwijderde gegevens niet terug in gebruik brengt.
