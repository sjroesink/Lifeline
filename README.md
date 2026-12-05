# Personal Life Analytics

A self-hosted journal for one person. The mobile app records entries offline and combines them with sleep, recovery and environmental measurements. The current Dutch interface uses the working name Daglicht. Source code, comments, tests, operational commands and diagnostics are written in English. Dutch interface strings and built-in journal labels live in localization resources.

## Start with the journal

On a Linux host with Docker Compose and OpenSSL, run the following from the repository root.

```sh
sh deploy/init.sh
docker compose pull
docker compose up --no-build -d
curl --fail http://127.0.0.1:5080/health/ready
```

GitHub Actions builds a Linux amd64 image on each push to `main`. Publication to `ghcr.io/sjroesink/lifeline` follows successful database, API, offline-browser and MCP checks. Set `LIFELINE_IMAGE=ghcr.io/sjroesink/lifeline:sha-<full-commit-sha>` in `.env` to select a specific build. The current successful branch head also receives `latest`. Run `docker compose pull app` followed by `docker compose up --no-build -d app` to update. To build from a checkout locally, run `docker compose up --build -d`.

The initialization script creates a private `.env` containing random database and owner passwords. Keep a separate encrypted copy of that file. For a **loopback-only trial**, set `LOCAL_HTTP=true` before starting and open `http://127.0.0.1:5080`. For phone access, use the default `LOCAL_HTTP=false` and forward a private HTTPS endpoint (for example Tailscale Serve on the host) to that loopback address. Limit access to the owner's devices. HTTPS enables the secure session cookie and service worker. PostgreSQL runs on the internal Compose network.

Sign in on a trusted device using `OWNER_PASSWORD`. Open the app online once to load its form definitions and offline shell. Tap **Mijn koffie** to record a cup, then check **Tijdlijn**. **Op dit toestel** shows pending records. The app retries when reopened, focused or reconnected. Changing or clearing browser storage can discard unsynchronized entries. A device can record entries offline after its first sign-in. Historical reports require the server.

Open **Bekijk invoer** in the queue to review a pending or rejected entry. If a local edit finishes syncing while its form is open, Lifeline checks that the server received the original entry, including any photo, before applying the correction. A newer revision keeps the form open for review. If the device runs out of storage during a quick entry, its form stays available for retry with the original time. After a session expires, the sign-in screen shows the number of entries awaiting synchronization.

In **Beheer**, open the custom entry type editor to add a field, change its unit or try the form before saving. Preview values stay in the editor. When a saved web shortcut uses an earlier type version, Lifeline opens the form for review, including when offline. For example, changing a field from kilograms to grams clears the quantity and retains compatible fields. Enter the new amount and save the favorite under its existing name to use it with one tap again.

Each custom field can have a default. In **Beheer**, enter it under **Standaardwaarde bij nieuwe invoer** and use **Formulier uitproberen** to check the result. Selecting the type for a new journal entry prefills those values offline. Clearing an optional value leaves it absent from the saved entry, even when you reopen or repeat it. On Android, a new favorite starts with the defaults for fields its editor supports.

### Look up an ingredient

Open a meal, add an ingredient and choose **Voedingswaarden opzoeken**. Search by English food name or a common Dutch term such as *banaan*. Select the preparation that matches and enter the portion in grams. Lifeline keeps the ingredient name you entered and copies the source values into the meal. Editing a copied nutrient marks the values as estimated. After the first online load the lookup works offline.

The bundled catalog contains 7,793 foods from USDA FoodData Central, SR Legacy (April 2018, CC0). Energy, protein, fat and carbohydrate by difference are per 100 g of edible portion. US carbohydrate by difference includes dietary fiber. A missing nutrient stays unknown. The meal stores the FDC ID, release and original description alongside the values. To reproduce the catalog, download the SR Legacy April 2018 CSV archive and run `python src/Web/compile-food-reference.py PATH_TO_ZIP` with Python 3.10 or later. The compiler verifies the archive checksum. [USDA datasets](https://fdc.nal.usda.gov/download-datasets/) · [USDA licensing](https://fdc.nal.usda.gov/api-guide/#licensing)

For 7,526 foods, **Portie omrekenen naar gram** also offers household measures from the same release. Select the measure, enter how much you ate in that unit, then apply the displayed weight. For example, the source lists half a cup of raw arugula at 10 g, so three quarters of a cup gives an estimated 15 g. The journal and exports retain the original measure, its weight, the consumed quantity and both source IDs. Entering a weighed amount replaces that estimate. The catalog excludes 18 source portions with a reference quantity of zero.

### Record a recipe and eat a portion

Open **Vandaag → Mijn recepten → Bereid recept vastleggen**. Enter the ingredients for the whole batch and the number of servings it makes. This creates a preparation entry. When you eat, choose **Portie registreren** on the entry, or find an earlier batch by name in **Mijn recepten**. Enter the number of servings eaten, review the ingredient weights, select the meal occasion and save.

The meal stores a copy of the original ingredients and yield. A serving assumes the batch was evenly divided. Known ingredient weights are scaled and marked as estimates. Unknown weights stay empty. Changing a preparation later affects portions created from it in the future. Open **Portie uit recept** on a saved meal to recalculate its ingredients from its own copy. Both records can be corrected, deleted and exported individually. Preparing a batch and logging a serving from the offline journal work after initial sign-in. Searching past batches requires a connection to Lifeline.

### Review meal nutrition across days

In **Inzichten**, ask a dated question such as *Hoeveel eiwit at ik vorige maand?* and select the meal nutrition report. Choose energy, protein, carbohydrate or fat. Each day shows the subtotal from known ingredient weights and nutrient values. Select the date to open the journal and use **Voedingsdagboek bevestigen** after checking the meals and snacks for that day.

The daily mean uses confirmed days with complete coverage for the selected nutrient. A confirmed day without meals contributes zero. Unconfirmed days, meals without ingredient lists and missing weights or nutrient values remain visible in the coverage table. Recipe preparation and drinks logged separately are outside the calculation. The optional MCP preview shares the period mean and coverage counts for one nutrient.

## Connect data sources

### Test Garmin locally on Windows

Use PowerShell 7.4 or newer, the .NET 10 SDK, Node.js and a PostgreSQL installation with `pg_ctl.exe` on PATH. From the repository root, run:

```powershell
npm ci --prefix src/Web
npm run build --prefix src/Web
dotnet publish src/Host/Life.csproj -c Release -o .local/personal/app
pwsh -File deploy/start-local.ps1
```

If PostgreSQL is outside PATH, pass its binary directory with `-PostgresBin 'C:\path\to\PostgreSQL\bin'`. The launcher starts a dedicated loopback-only database and app. It keeps records, encryption keys and random passwords in the git-ignored `.local/personal` directory. Run the last command again after a reboot.

Open [the local Garmin form](http://127.0.0.1:5080/#connect-garmin) on this computer and sign in with the password in `.local/personal/secrets/owner-password`. Create a key in [Garmin Connect](https://connect.garmin.com/app/settings/personalApiToken), paste it under **Garmin Connect** and select **Sleutel opslaan**. Check the datasets to synchronize. New selections default to seven days of history and a six-hour interval. Unchecking a dataset pauses it and preserves its history. After syncing your watch to Garmin Connect, check coverage for a recent completed night in **Beheer**.

To extend an existing source by months or years, open its details under **Beheer → Gegevensbronnen → Eerdere historie ophalen**. Choose an earlier start date and select **Plan eerdere historie**. The worker adds eligible days before the previous start date to its normal queue. Paused sources wait until resumed. Existing jobs keep their retry schedule and erased dates stay excluded.

### Configure a source

Open **Beheer → Gegevensbronnen** and choose a source, start date and refresh interval. Source status, coverage, retries, credential rotation and a single-day resync are available on the same screen. A background worker processes days in PostgreSQL. Replaying a day uses stable source identities. Historical availability depends on the device, account and retention at the upstream service.

Open an existing automatic source to change how often Lifeline refreshes today's history. A paused source stays paused. In the timeline, open a series for one day and select individual readings or five- or fifteen-minute intervals. Each interval shows the mean, minimum, maximum and counts. Each numeric reading has equal weight. Intervals without observations are omitted, and the local time includes its UTC offset across clock changes.

Select **Combineer met mijn dagboek** in either interval view to align the selected series with your journal. A timed entry stays visible even in a gap. Select it to review or correct the original. An overnight symptom shows when it was ongoing or ended. The table uses the platform time zone and honors erasures on the original source date. Garmin daily and nightly summaries appear separately with their reporting date.

On **Vandaag**, **Bron voor deze nacht** lets you inspect each source separately when more than one has recovery data for that date. Sleep stages, HRV and resting heart rate come from the displayed source. The day view uses a sole sleep record by default. When two sources report sleep, choose one to inspect it. This choice applies only to the day view. The trend, caffeine comparison, personal baseline and experiment summaries omit unresolved nights.

When overnight HRV is missing, select its status on **Vandaag** to open the source coverage for that exact date. The card distinguishes a completed import without an overnight average, an unimported date, a failed sync and an excluded day. An empty installation links directly to the Garmin setup form.

Open **Bekijk nacht → Slaapwaarden bekijken of corrigeren** to review and correct an imported night's sleep duration or score. Each field follows the source until you enter an override. Clearing it restores the latest imported value. A later sync retains the correction. The editor shows the source values at the time of the last change when they differ from the current import. Sleep analyses use the effective values. The Garmin comparison continues to show what Garmin supplied. Portable archive version 8 includes the revision history, and erasing a source day also erases its corrections.

In the caffeine comparison, open **Bekijk de nachten per groep** to inspect the dates behind the counts. Filter by exposure or missing sleep measurement. Each date opens the corresponding night. The same view follows the chosen cutoff and outcome when asking a caffeine question. Sharing the aggregate report keeps the dated rows private.

Open **Bekijk nacht → Sensorverloop tijdens de slaap** and select a Home Assistant sensor to inspect a recorded sleep window. The table shows local times with UTC offsets, sensor changes, reported outages and gaps in retained detail. Overlapping Recorder means cover a full hour and appear separately. Only numeric detail contributes to the time-weighted average and its coverage.

In the source coverage view, select up to 366 past or current calendar days and choose **Plan import voor deze periode** to fetch that period again. This also works for dates before the initial import. The queue skips erased days and honors existing retry delays and pauses. After downtime, the worker fills intervening days even if a more recent day has already been queued.

To check your watch against Garmin Connect, open **Beheer → Garmin · slaap en herstel → Toon dekking**. Select a period, open **Vergelijken met Garmin Connect** and choose a calendar date. Compare sleep duration, sleep score, overnight average HRV and resting heart rate. A day with HRV samples can still lack the overnight average. The table shows how many days in the selected period have a usable value for each metric.

Open the night details on **Vandaag** to see how much time Garmin assigned to each sleep stage, any reported unclassified time and the average breathing rate during sleep. The **SpO₂** dataset exposes separate series for individual samples, hourly averages and sleep averages under **Meetreeksen bekijken**. After an upgrade, the worker revisits historical dates whose stored Garmin responses contained the newly supported measurements.

Under **Tijdlijn → Meetreeksen bekijken**, select a source series and a period of 7, 30 or 365 days. Each plotted day shows the median and range of its numeric readings in the selected unit. The daily table gives record and numeric counts, including days with state changes only. Gaps remain visible. For sensors that report on change, each reported reading has equal weight in the median.

The single-day view shows up to 100 readings per page. Use **Volgende meetpunten** to continue through the day. Local times include the UTC offset during clock changes. The MCP preview for a series uses the same pages. A grant releases the page visible in the preview.

For a 7-, 30- or 365-day trend, **Vergelijken met meetreeks** adds a second source or metric. Both charts share a calendar axis and retain their own units and vertical scales. The table aligns daily medians by date and shows how many readings were numeric. A day with state-only readings is distinguishable from a day without records.

**Zevendaags gemiddelde** overlays the mean of the available daily medians for the current reporting day and its six predecessors. The first visible day uses earlier history too. Open squares mark the trend on days with numeric readings, and gaps interrupt the line. The table shows how many of the seven days contributed to each series.

Under **Tijdlijn → Dagboek doorzoeken**, choose up to 366 local calendar days. Filter by registration type or a literal phrase, including a nested ingredient name. Select a match to open its day. The same search is available under **Beheer → Analyse delen met een agent**. Field values and notes appear only when selected. The grant contains the reviewed page, its period and filter metadata. The search term can appear in the values you choose to include.

For the source trial, check a known recent night, a historical month and the earliest period you want to retain. You can enter the values shown in Connect and download the period as a CSV. Sleep comparisons use whole minutes, and the CSV also contains the original seconds. Reference values stay in the open comparison on this device. Download the file before closing the comparison or changing periods. The export contains personal health data.

In the recovery source, open **Toon dekking → Meetgeschiedenis per herstelwaarde** to find the earliest and latest retained dates for sleep duration, sleep score, nightly HRV and resting heart rate. Select a date to compare that day with Connect. The count includes all local days with a usable value, even if a later import returned empty. Earlier records may still exist at Garmin.

To compare the installation against fresh responses from the official Garmin API, run the following command on the host. Choose an inclusive range of up to 31 days. It uses the saved key for the enabled sleep and recovery source, reads a local database snapshot and skips excluded dates. It reports match, mismatch, ambiguity and missing counts for each metric, plus the first date in the range with a Garmin value. The optional flag also requests the local date of the oldest recorded activity. An activity may have been entered manually or recorded after the watch was first worn.

```sh
docker compose exec app dotnet Life.dll garmin-probe YYYY-MM-DD YYYY-MM-DD --oldest-activity
```

The command runs without starting the web server, migrations or scheduled imports. Allow roughly two seconds between successive dates plus network time. For a native installation, run the same `dotnet Life.dll` command with the normal database connection, `KEY_DIRECTORY` and `LIFE_ZONE` settings. Keep the report private.

| Source | Setup | Data |
| --- | --- | --- |
| Garmin Connect | Store one Personal API key per installation. Select datasets under **Beheer → Garmin Connect**. Replace an expired key here and reselect any paused datasets you want to resume. On upgrade, the owner's most recently successful Garmin source supplies the shared key. | Nightly sleep and stages, HRV and heart rate form one selection. Daily summaries, weight, activities, VO₂ max, Body Battery and SpO₂ can each be selected separately when available. |
| Garmin file export | In **Beheer → Garmin-bestanden importeren**, preview a FIT file or a ZIP, including an account export containing nested uploaded-files ZIPs. Confirm the preview to import. | The official Garmin FIT SDK reads session summaries, timestamped wellness heart rate and available walking/running step counters. The timeline groups matching file/API workouts by start, duration and distance. Conflicting candidates remain visible. |
| Home Assistant | Set `HA_URL` to an address reachable from the app container, recreate the app service, then enter an access token and select an entity. Enable live updates per source in **Beheer**. | A filtered WebSocket subscription and historical polling capture the selected main state or numeric attribute. For main-state sources with missing daily detail, Lifeline requests hourly Recorder statistics. Hourly means, minima, maxima and sums have separate metric names. |
| Open-Meteo | Select weather or air quality and enter approximate coordinates. | Historical weather, sunshine and pressure, or air quality, UV and pollen where available. The app sends rounded coordinates and records provider estimates. |

When a Home Assistant entity is renamed, open its existing source under **Beheer → Gewijzigde entity-ID**. If Recorder moved the current entity's history to the new ID, select **Onder de nieuwe naam**. If older readings remain under the previous ID, enter the local time of the change. Imports split a day at that instant and query each ID for its own period. An hourly aggregate is usable only if the entire hour belongs to one ID. Existing series selections and stored readings keep the same source ID. To fill a gap, select the affected dates under coverage and request a new import.

User-defined entry types, favorites, ingredients and corrections work independently of integrations. Use **Inzichten** to explore sleep, compare late caffeine with explicitly logged unexposed periods, or register a versioned experiment. Choose sleep duration, sleep score, HRV, resting heart rate or an imported numeric series as the primary outcome. Prespecify the exposure, measurement schedule, repeated AB/BA cycles and washout. Daily check-ins record adherence, illness and travel. Reports show original-unit differences, coverage and sensitivity to those days. For sufficiently long complete series, a seven-day moving-block bootstrap estimates uncertainty. The local question finder lets you choose and run supported questions about caffeine, alcohol, HRV, resting heart rate and energy by weekday. The alcohol report compares same-source nightly HRV after logged drinks with fully documented alcohol-free waking windows. It reports quantities, medians, exclusions and a difference only with five matched nights per group. The weekday report counts each local day once, shows reporting coverage, and can be filtered by time of day. Coverage and sample counts matter when interpreting these descriptive results.

For a source-specific outcome, select **Experiment plannen → Primaire meetwaarde → Eigen meetreeks**. The protocol records the source ID, dataset, metric and unit. Each day contributes the median of its finite readings. Days without a value appear as gaps. Changing the primary series creates a new protocol version. Earlier reports retain their original selection and use the readings currently available for it.

Experiments also accept eight 1–5 diary ratings and headache days. For ratings such as energy or pain, each day with entries contributes its median score, based on the time of the experience in the platform time zone. For headache days, record episodes and explicitly confirm headache-free days. The phase percentage uses only days with clear evidence. The timeline flags conflicting entries, and the difference between phases is expressed in percentage points.

The private experiment report also recalculates the phase difference after excluding days marked in experiment check-ins and days covered by an illness or vacation in the journal. It shows the usable day count before and after the exclusions and labels affected dates on the experiment timeline. Each phase needs at least five usable days for a difference. Correcting a journal period updates the result, including across time zones. Shared MCP experiment reports omit these journal period details.

On upgrade, the queue revisits previously imported Recorder hours that lack units. Only a new response can supply the unit for an earlier reading. A paused source waits for you to resume it. Erased days stay excluded. For hourly figures, the series viewer and MCP preview distinguish the same metric in different units, including readings whose unit is unknown.

To check actual retention, open a selected Home Assistant sensor in **Beheer → Toon dekking → Sensorhistorie per dag bekijken**. Compare a recent day and an older one for both a numeric sensor and a state sensor. The last history and Recorder replies have separate timestamps and record counts. The table shows measurements still held in Lifeline, including live states and hourly aggregates grouped by unit. For a fresh source check, set **Te herstellen dag** to the date you are checking and choose **Dag ophalen**. A zero count only describes that particular request.

The bedroom temperature question uses the Home Assistant sensor you select. It clips state durations to the recorded sleep episode, combines Celsius and Fahrenheit readings, and requires at least 80% temperature coverage per night. Choose sleep score or duration to see the mean, quartiles, number of nights and coverage for each one-degree Celsius band. Sensor position and season can affect the comparison.

Open **Inzichten → Kies twee periodes** and select **Een geïmporteerde meetreeks vergelijken** to compare two weeks, months, years or custom date ranges for the same source, metric, dataset and unit. Lifeline calculates a median of the recorded values on each day and gives each usable day equal weight. Both periods show their coverage. Each period needs five numeric days for its mean and median. The reported difference is the selected median minus the reference median. You can preview and share the aggregate comparison once through `compare_periods`.

In the correlation matrix, choose a row metric, a column metric and a lag of zero to seven calendar days. Each cell shows Spearman's rank correlation and the number of paired days. Select a cell to inspect the scatter plot and its dated values. Gaps and ambiguous daily measurements are excluded. The detail report estimates a 95% percentile interval with 1,000 resamples of seven-day blocks when the entire window contains at least 28 consecutive pairs and at least 950 resamples have sufficient variation. Correlations are exploratory. The default shareable report contains aggregate statistics.

The two selectors below the matrix also accept imported series. Choose a specific source, dataset, metric and unit for either axis. Each source contributes one median of its finite numeric readings per recorded calendar day. For example, select a room temperature sensor first and sleep duration second, then choose a lag of one day to pair each day's temperature with the next day's sleep record. The owner endpoint `POST /api/v1/analyses/series-correlation` returns the statistic, coverage and dated pairs in one consistent database snapshot. This daily temperature comparison includes daytime readings. Use the bedroom temperature report for exposure during sleep.

The personal baseline in **Inzichten** compares a day's recovery metric with up to 28 preceding calendar days from the same source. Choose a watch to include its readings on days when several devices reported. Expand the reference list to inspect the dates and values. The median and median absolute deviation require at least 14 reference days. The API reports sleep in seconds and the interface displays minutes.

Open **Inzichten → Jaaroverzicht herstel** for monthly sleep duration, sleep score, nightly HRV or resting heart rate. Each row shows the usable days out of the elapsed days in that month. Select a watch to resolve overlapping sources. Months with fewer than five usable days still show their coverage. The annual median uses all usable daily values. The current year ends on today's date in the installation time zone.

In **Inzichten**, choose the question about unusual recovery days, then select resting heart rate, nightly HRV, sleep duration or sleep score. Expand a flagged day to inspect its measured value, source, baseline median, median absolute deviation and the dates and values used for comparison. Open the day in the timeline for context. The MCP preview shares the classification counts and analysis settings.

Meals can contain named ingredients before a portion weight is known. Mark weights as weighed, estimated or reported. For each ingredient, enter per-100 g values and optionally identify the packaging label or table version, or mark the values as estimates. The editor calculates energy, protein, carbohydrate and fat separately and shows the ingredient coverage behind each total. Old entries retain their original values. Weights proposed by AI start as estimates for review.

The Dutch question finder interprets calendar periods locally. For example, enter *koffie vorige maand*, *training afgelopen twee weken* or *hoofdpijn 2024-02-01 t/m 2024-02-29*. Relative dates use the selected journal day. Review the displayed dates and choose a report to run it. Only report parameters reach the server.

For journal totals, try *Hoeveel koppen cafeïnevrije koffie na 14 uur vorige maand?* Review the entry type, numeric field and choice filter, then select **Bereken dagboektotaal**. You can also open the calculator directly and select a custom type. Counting uses event starts in the installation time zone. A sum includes recorded numbers from field definitions with the same key, kind, label and unit as the selected version. The report shows how many matching entries supplied a usable amount and how many days had matching entries. A recorded zero appears as zero. An empty set of amounts appears as unknown.

To find an event, ask *Wanneer dronk ik voor het laatst koffie na 14:00?* or *Wanneer noemde ik "espresso" voor het eerst?* Review the type and literal text in **Een registratie terugvinden**. The search uses event start times and covers the journal through the selected day unless you specify a period. Select the result to open that day. Literal text also matches nested ingredients. Only the search filters go to the local server.

Try *Hoe verschilde mijn slaapscore na cafeïne na 12:30 vorige maand?* In the caffeine report you can change the cutoff and choose sleep score or sleep duration. Each group shows its median and number of usable nights. A difference appears once both comparison groups have five nights. Days missing the selected outcome and nights with unknown caffeine exposure are counted separately. To share the aggregate with an agent, expand the sharing control below the report and review the exact result. The default dashboard uses sleep duration and 14:00.

You can also ask about any imported measurement series, including a sensor you named yourself. Try *Wat was mijn hoogste CO₂-waarde gisteren?* or *Wat was de mediane kamertemperatuur tussen 22:00 en 07:00 vorige maand?* Review the calculation, dataset and unit before running it. The result includes record and day counts. Numeric averages weight each reading equally. Latest-state questions can return a recorded unavailable state. Time filters use the installation time zone on each selected reporting day.

In **Inzichten**, the training and recovery question compares sleep duration, sleep score, nightly HRV, resting heart rate or next-day energy after waking windows with and without recorded training. Enable **Activiteiten en trainingsbelasting** in the Garmin selection to document days with zero sessions. Confirmed FIT workouts can contribute even with partial coverage. Expand the individual nights for session count, logged duration and load, time from the last start to bedtime and the chosen outcome. The background worker revisits older activity lists to verify coverage while respecting paused sources and erased dates.

To explore food and headaches, record ingredients with each meal, log headache onset, and use the entry picker to confirm complete food diaries and whole headache-free days. In **Inzichten**, choose the ingredient and headache question and a 6- or 24-hour window. The report matches each onset day with the same clock time one week earlier and shows ingredient frequencies, usable pairs and reasons for exclusion.

For another physical symptom, record its name under **Lichamelijke klacht**. On a day when that symptom was absent, open **Tijdlijn → Dag zonder deze klacht vastleggen** and enter the same name. Under **Inzichten**, choose the ingredients question for a physical symptom. Pick a suggested name or enter it yourself. Both food diaries must be complete. An overlapping episode on the comparison day excludes the pair. The report shows a percentage-point difference from five usable pairs onward.

Open the paired counts for an ingredient to see how many pairs contain it only before onset, only in the control window, in both windows or in neither. To share the comparison with an MCP client, choose **Vergelijking voor dit ingrediënt vrijgeven**. The preview includes that ingredient, the period, counts and exclusions. For a named symptom, select the checkbox to include the name if desired. Approving the preview gives the selected client one use of `compare_periods`.

The entry picker includes ratings for concentration, perceived stress, motivation, fatigue, pain and workload, as well as supplements and special events. Start an illness or vacation with the date it began. The timeline carries it forward until its optional last local day, inclusive. Open it from any covered day to correct or close it.

The journal shows the time zone beside the event time. New entries from **Vandaag** use the device zone. Entries added to a selected timeline date and AI draft reviews use the installation zone. Corrections open in the saved entry zone and show the original registration time. During a clock change, choose the first or second occurrence of a repeated minute. A skipped minute requires another time. These controls also work offline.

Headache and symptom end times and custom timestamp fields use the same clock picker. Earlier timestamp fields that contain plain local text keep their original value until you choose **Opgeslagen tijdstip vervangen**. Repeating a symptom or headache starts a new episode with an open end.

The timeline shows a symptom, headache, energy or mood check-in on each platform calendar day it overlaps. **Begonnen op** identifies entries carried from a previous day. An end at midnight excludes the day beginning at that instant. An entry without an end stays on its start day. The same rules apply to pending offline check-ins. Repeating a check-in starts a fresh interval. For older local clock values, the server uses the recorded time zone, the later occurrence of a repeated hour and the actual size of a clock gap.

The resting-heart-rate question aligns daily measurements to each logged illness onset and reports seven preceding days plus the onset day. It compares each episode with its own prior median, requires at least 14 reference readings in days −35 through −8 and counts excluded episodes. Each relative day shows the median within-episode difference in bpm and the number of comparable observations.

In **Inzichten → Periodes vergelijken**, compare two non-overlapping date ranges of 1–366 days each. Shortcuts select the previous calendar week, month or year and its predecessor. Counts show usable and missing daily measurements. The server reports means and medians from five measured days and compares the medians in the original display units. The same period selection is available in the MCP preview. Period summaries contain four aggregate metric rows regardless of the number of dates selected.

## Optional AI and read-only reports

For a local text model, set `OLLAMA_URL` to the reachable Ollama server and `OLLAMA_MODEL` to an installed model. For optional external processing, set `GEMINI_KEY` and `GEMINI_MODEL`. Recreate the application service after editing environment settings. The input flow previews the exact payload, requests model processing, and lets the owner edit and confirm individual drafts. Journal, imports and statistical reports work with both providers disabled.

Each draft checks its clock against its own source excerpt. For example, *vanmiddag* suggests the calendar date and leaves the time for you to enter. *Om acht uur* offers two dated buttons, 08:00 and 20:00. You can change the date and time before confirming. Repeated clock minutes require an offset selection. An ambiguous excerpt stays available for manual review.

For meal recognition, configure `OLLAMA_VISION_MODEL` with `OLLAMA_URL`, or `GEMINI_VISION_MODEL` with `GEMINI_KEY`. Each setting enables photo input independently of text input. In **Vandaag → Maaltijd uit foto vastleggen**, select a JPEG, PNG or WebP of up to 16 MiB and optionally describe the meal. The browser resizes the image to at most 768 pixels on its longest edge and sends RGB pixels to Lifeline for preview. The server encodes those pixels as a PNG containing only the image header, pixel data and end marker. The original filename, camera metadata and GPS tags stay on the device.

Review the picture, note, provider and model before sending. The optional request details contain the entire provider payload. Review the resulting meal, ingredients, quantities and time, then confirm to save. Model-supplied weights are estimates. A photo alone leaves the time and meal occasion for the owner. The journal stores the edited meal with `photo-ai-confirmed` provenance. Select **Bewaar de foto bij deze maaltijd** during confirmation to retain the image. A failed local request can be retried on the selected provider.

To keep a photo without AI, choose **Vastleggen → Maaltijd of snack** and add it in the photo field. New meals and their images can be queued offline. Reopen the meal to view, replace or remove its photo. Saving a favorite or repeating an entry copies the meal values. Each attachment belongs to its original meal.

On the Windows test host on 2026-12-02, the installed `qwen3.6:27b` recognized a public coffee-cup photograph through the mobile form in 2.5 seconds with the model already loaded. The owner could edit and save the draft. In an earlier trial `gemma4:latest` proposed a cheese and tomato sandwich for the same picture. This is a one-image smoke test. To reproduce it, configure the local vision model on an isolated installation, point `LIFE_TEST_VISION_SAMPLE` at the original scikit-image v0.24.0 `coffee.png`, and run the Playwright photo test with the usual test URL and password. The test verifies the sample digest before uploading it. [Rachel Michetti's CC0 sample](https://scikit-image.org/docs/stable/api/skimage.data.html#skimage.data.coffee)

For private Dutch dictation, run [whisper.cpp's HTTP server](https://github.com/ggml-org/whisper.cpp/tree/master/examples/server) with a multilingual model on your own machine. For a native Lifeline host, for example, run `whisper-server --host 127.0.0.1 --port 5189 -m ggml-base.bin` and set `WHISPER_URL=http://127.0.0.1:5189` before starting Lifeline. For Compose, use a private address reachable from the app container. Use HTTPS on a phone or loopback on a computer to grant microphone access.

Open a note or **Uit tekst vastleggen**, record up to one minute and listen back. **Lokaal omzetten naar tekst** sends the recording to your configured Whisper server. Lifeline keeps the audio in memory and returns editable text. Dictating a note works with the text models disabled. For structured drafts, review the transcript before approving the separate model request, then confirm the entries you want to keep.

Each text draft shows the words it came from. Use **Registratietype** to correct its category, including choosing a custom type. Switching back restores the values you had entered for that category. Check the time and quantity before confirming. The journal saves the selected fields with the original capture time and confirmed AI provenance. Record day-completeness and symptom-free confirmations directly in the journal.

On the Windows test host on 2026-12-02, whisper.cpp build b5907 with the multilingual base model transcribed a 3.59-second synthetic Dutch recording through the authenticated API. It split one compound word. A CPU-only Gemma 4 run (model manifest `c6eb396dbd59`, 8,192-token context) passed the five synthetic Dutch text cases in 4.4–15.8 seconds per request. The cases cover explicit negation, planned events, relative times across the spring clock change, multiple events, and unknown quantities. Earlier runs produced a false alcohol draft and missed a decaf label. Each result still goes through owner review. Set the model and endpoint explicitly on your installation.

On 2026-12-03 the expanded nine-case Dutch corpus passed on the Windows host with the same model manifest running on GPU. Draft requests took 0.7–1.5 seconds with the model loaded. The additional cases cover correcting a quantity, recording two separate servings, mixing an affirmed drink with a denied symptom, and distinguishing the writer's drink from a partner's. The initial run on this corpus missed an explicit clock time and included a denied symptom and another person's drink. These examples measure the tested model and configuration. Accuracy on free-form notes and latency on another host can differ.

The MCP adapter is a separate **stdio client process** run by the owner's agent application. Install its dependencies with `npm ci --prefix src/Mcp`. Configure the agent to invoke `node` with the absolute path to `src/Mcp/server.mjs`, and set `LIFE_BASE_URL` to the private HTTPS deployment or loopback trial URL. The adapter exposes nine read-only report tools. The `get_coverage` report counts populated, empty, unsupported, excluded and unimported days for one selected source. Counts describe import windows. A live sensor update alone does not establish historical coverage. In **Beheer → Analyse delen met een agent**, review a bounded server result, create a one-time grant and pass that grant to the corresponding tool. Grants expire after ten minutes and can be revoked in the app. A remote model may retain results once shared.

### Private MCP over HTTPS

The optional ASP.NET endpoint uses the official C# SDK and stateless Streamable HTTP. It defaults to off. To enable it, first configure a private HTTPS route to Lifeline and a trusted OAuth authorization server with OIDC discovery and signing keys. Register each agent client with that issuer, its exact redirect URI and authorization code flow with PKCE S256. Permit only the owner's account. Configure the issuer to accept the MCP resource indicator and issue signed access tokens with the following profile. [MCP authorization specification](https://modelcontextprotocol.io/specification/2026-07-28/basic/authorization)

| Deployment setting | Value |
|---|---|
| `MCP_ENABLED` | `true` |
| `MCP_RESOURCE_URL` | Exact external HTTPS URL ending in `/mcp`, also used as the token audience |
| `MCP_ISSUER` | Exact HTTPS issuer identifier, reachable by the app container |
| `MCP_OWNER_SUBJECT` | Owner's stable `sub` claim at that issuer |
| `MCP_CLIENT_IDS` | Comma-separated pre-registered client IDs |

Use JWT access tokens with `typ=at+jwt`, a lifetime of at most 15 minutes, and `iss`, `aud`, `sub`, `client_id`, `scope`, `iat` and `exp` claims. Configure `lifeline.reports` for aggregate report tools. Sharing point values additionally requires `lifeline.series`. Sharing journal entries additionally requires both `lifeline.journal` and `lifeline.notes` because those entries can contain free text. Scope names use a space-delimited token claim. The HTTP client discovers the issuer through `/.well-known/oauth-protected-resource/mcp`. Keep the Compose port on loopback behind your private HTTPS proxy.

Recreate the app service, connect the agent to the resource URL, then choose its client ID under **Beheer → Analyse delen met een agent** before approving the report. The resulting code works once, for that tool and client. The local stdio adapter has a separate recipient option. **Alle vrijgaven intrekken** invalidates outstanding grants across transports. Removing a client ID and restarting the app also prevents subsequent HTTP use by that client. An HTTP tool returns the approved report snapshot and requires a fresh grant for another report.

## Storage and recovery

PostgreSQL stores versioned entry types, revisions, normalized observations, source windows, raw source records and the persistent sync queue. The app applies numbered SQL migrations at startup under a database lock. Npgsql and Dapper execute parameterized queries. The application stores encryption keys and a persistent erasure register in the `keys` volume. Restrict access to that volume and use encrypted disks on the host.

- **Meal photos.** One metadata-free image per meal lives in a separate table on the private PostgreSQL volume. The normalized RGB bitmap is bounded to 768 × 768 and uses at most 1,769,526 bytes before storage compression. A meal and its image share one database transaction and backup snapshot. Replacing or removing a photo records its immutable ID in the erasure register. The authenticated image endpoint reads one attachment on demand.
- **Portable export.** Download a ZIP of CSV tables, a manifest and directly viewable BMP pictures under `photos/` in **Beheer → Mijn gegevens**. The manifest links each picture to its meal and supplies a SHA-256 checksum. Restore it into an empty installation with space for the staged ZIP and restored database. The archive import limit is 32 GiB for both the upload and its expanded contents. The ZIP includes exact synchronized route points and erased route periods. The importer accepts archive versions 1 through 8. Sources start paused and require fresh credentials. A JSON export of normalized data is also available.
- **Operational backup.** Install restic on the host and initialize a dedicated encrypted repository for this installation. Set `RESTIC_REPOSITORY` and `RESTIC_PASSWORD_FILE` using absolute paths for local files. Run `sh deploy/backup.sh` after deployment and schedule it daily. Each snapshot contains a consistent database dump, the key volume and a Docker archive of the exact running application image with its SHA-256 ID. Allow temporary disk space for all three on backup and recovery. Restic applies daily, weekly and monthly retention.
- **Restore drill.** With the same restic settings and access to the required Compose configuration, set a fresh `COMPOSE_PROJECT_NAME` and unused `LIFE_PORT`. Run `sh deploy/restore.sh SNAPSHOT_ID`. Restore merges the latest **backed-up** erasures into the selected snapshot before launching the app. Take a new backup after erasing records. If the original host contains newer deletion markers, preserve that register before relying on an older backup. Verify journal counts, a known night, deletion markers and paused sources before reopening access. Old encrypted backups can contain deleted records until their retention period expires and restic pruning reclaims the data.
- **Recovery version.** On a compatible Docker host, the restore script loads the archived application and checks its image ID before creating database volumes. Keep the printed `LIFELINE_IMAGE=lifeline-recovery:…` setting in the recovery project's configuration for subsequent Compose commands. The PostgreSQL image comes from Compose. For older snapshots containing only the dump and keys, set `LIFELINE_IMAGE` to the corresponding release before restoring.

### Nightly backups on Linux

On Unraid, `deploy/unraid-backup.sh` uses the running Lifeline Compose project and copies its Compose file and owner environment into the same encrypted snapshot as the database, keys and image. The defaults are `/mnt/user/appdata/lifeline` for the deployment, `/mnt/user/system/lifeline-backup` for root-only credentials, temporary files and cache, and `/mnt/user/backup/lifeline/repository` for restic. Install restic on the host PATH or in the state directory's `bin` folder. Provision `restic-password` in the state directory with mode 0600, initialize the repository once and keep a separately recoverable encrypted copy of that password.

Copy `backup.sh` and `unraid-backup.sh` together into the state directory's `deploy` folder and run `sh /mnt/user/system/lifeline-backup/deploy/unraid-backup.sh` for the first backup. After checking that snapshot, install `deploy/lifeline-backup.cron` under `/boot/config/plugins/dynamix/` and run `update_cron`. The hourly check takes the first backup after 02:00 host time and retries failed or missed runs. A manual run can take an additional snapshot the same day. To recover the configuration, restore `/owner.env` and `/compose.yaml` from the chosen snapshot into a private directory and review host paths before starting Compose. Keep an independent copy of the encrypted repository for recovery after losing the array.

**Beheer → Mijn gegevens → Back-ups en herstelproeven** shows the capture time and age of the last successful encrypted backup reported by this installation. A successful restore drill is listed separately with the capture time of the snapshot it tested. Older scripts and external backup tools do not report these timestamps. An empty field means that no result has been reported.

To record a drill, use a fresh recovery project, an unused loopback port and the source project's restic settings. Run `COMPOSE_PROJECT_NAME=lifeline-drill LIFE_PORT=5081 LIFE_DRILL_SOURCE_PROJECT=lifeline sh deploy/restore.sh SNAPSHOT_ID`, substituting your actual project names, port and snapshot ID. When running on a separate recovery host, set `LIFE_DRILL_SOURCE_CONTEXT` to an existing Docker context for the source host. Use a snapshot made with the status-aware app and backup script. The drill uses this repository's Compose file, fresh named volumes and the source project's PostgreSQL image. It checks the recovered app image, readiness, installation identity, paused integrations and absence of mobile credentials before recording the result on the source. The recovered installation starts with empty operational timestamps. Allow disk space for the separate copy and keep it private. The source's backup schedule is independent of the drill.

The supplied systemd user timer runs at 02:00 UTC. A missed run starts when the timer becomes active again. A failed service retries after 15 minutes, up to three starts in six hours. Run it as the account that manages the Compose project and has access to Docker, the initialized restic repository and its password file. [systemd timer behavior](https://www.freedesktop.org/software/systemd/man/latest/systemd.timer.html#Persistent=)

From the repository, install the units and open the backup settings:

```sh
install -d -m 700 ~/.config/lifeline ~/.config/systemd/user
install -m 644 deploy/systemd/lifeline-backup.service deploy/systemd/lifeline-backup.timer ~/.config/systemd/user/
umask 077
"${EDITOR:-vi}" ~/.config/lifeline/backup.env
```

Set `RESTIC_REPOSITORY` and `RESTIC_PASSWORD_FILE` in that file to the same values used for manual backups, one `NAME=value` per line. Include `COMPOSE_PROJECT_NAME` if you override the project name. The service defaults to `~/lifeline`. For another checkout, set `WorkingDirectory=/absolute/path/to/checkout` under `[Service]` with `systemctl --user edit lifeline-backup.service`.

```sh
systemctl --user daemon-reload
systemctl --user start lifeline-backup.service
systemctl --user enable --now lifeline-backup.timer
systemctl --user list-timers lifeline-backup.timer
journalctl --user -u lifeline-backup.service -n 25
```

For unattended operation across logout and reboot, enable lingering for the installation account with `loginctl enable-linger "$(id -un)"`. Check the latest successful snapshot in the configured repository after setup and after a missed night.

## Development and verification

The application is an ASP.NET Core modular monolith with an in-process background worker, a React/TypeScript PWA and PostgreSQL. The stdio adapter runs only when invoked. SQL migrations are under `src/Host/Migrations`. UI copy is in `src/Web/src/locales/nl.json` and persisted built-in choice labels are in `src/Host/Locales/nl.json`. Preserve the meaning of existing journal choices when adding translations.

Build the web bundle **before** building the host. Vite generates the static assets and service-worker cache in `src/Host/wwwroot`.

```sh
npm ci --prefix src/Web
npm run build --prefix src/Web
dotnet build src/Host/Life.csproj -c Release
```

To run the native host, provide `ConnectionStrings__Database` (an Npgsql connection string), `OWNER_PASSWORD`, a persistent `KEY_DIRECTORY` and `LIFE_ZONE`. For a private local development instance, use `ASPNETCORE_URLS=http://127.0.0.1:5080` and `LOCAL_HTTP=true`, then run `dotnet run --project src/Host`.

The signed-in owner can download the OpenAPI document at `/api/v1/openapi/v1.json`. To regenerate the web client types after a route change, set `LIFE_TEST_OPENAPI` to an absolute output filename in an existing temporary directory and run the API checks below. In `src/Web`, run `npm run api:generate -- <absolute-path-to-json>`. The release test regenerates the declaration from the running container and checks it against the committed version. Session handling, offline journal submission, receipt verification, revision-checked correction and erasure, Garmin account settings, source status and measurement series use the generated contract. Some older report handlers still return SQL-generated JSON with the shape documented by their integration tests.

| Check | How to run |
| --- | --- |
| API, imports and retention | Set `LIFE_TEST_DB` to a test PostgreSQL server where the role can create databases. Run `dotnet run --project tests/Checks -c Release`. It creates and removes a separate test database. Set `LIFE_BENCHMARK=1` for the optional five-year fixture. |
| Target-host benchmark and recovery | Build with `dotnet build tests/Checks -c Release -p:UseAppHost=false -o /path/to/checks`. On the Linux Docker host run `bash tests/benchmark-host.sh /path/to/checks /path/to/scratch` as root with Docker Compose, restic, nsenter, curl, jq and openssl. The scratch directory needs at least 16 GiB on the disk under test. Select matching local images with `LIFELINE_IMAGE` and `BENCHMARK_POSTGRES_IMAGE`. Use a build and application image from the same revision. |
| Mobile offline queue | On an isolated running installation set `LIFE_TEST_URL` and `LIFE_TEST_PASSWORD`. In `src/Web`, run `npx playwright install chromium` and `npx playwright test`. Set `LIFE_BROWSER_CHANNEL=msedge` to use an installed Edge browser. |
| Dutch AI input | The API suite checks the Whisper HTTP contract against a local fixture. To exercise a real server, set `LIFE_TEST_WHISPER_URL`, `LIFE_TEST_WHISPER_WAV` (synthetic 16 kHz mono PCM, canonical 44-byte WAV header) and `LIFE_TEST_WHISPER_EXPECTED` (expected phrase). Set `LIFE_TEST_OLLAMA_MODEL` and optionally `LIFE_TEST_OLLAMA_URL` for the Dutch text corpus. It uses only synthetic input, a loopback model server, authenticated preview and draft routes, and verifies that unconfirmed drafts create zero entries. |
| MCP protocol | Install `src/Mcp` dependencies. Provide the same test URL on loopback and owner password, then run `node src/Mcp/test.mjs`. |

## Roadmap status

The five-year benchmark seeds 20 independent five-minute sensor histories. While the normal synchronization worker imports a synthetic Home Assistant history, the suite measures 20 warm loopback HTTP requests per report and checks each response. The goals are p95 below two seconds for a day and below three seconds for a year.

| Test host | Stored points including fixtures | Point storage including indexes | Day overview p95 | 365-day trend p95 | Import days committed during each measurement |
|---|---:|---:|---:|---:|---:|
| Windows, 2026-12-02 | 10,519,800 | 3,342,876,672 bytes | 20.7 ms | 19.1 ms | 5 |
| Unraid, PostgreSQL 19 on local NVMe cache, 2026-12-03 | 10,519,836 | 3,395,788,800 bytes | 11.5 ms | 9.6 ms | 5 |

On Unraid the bedroom-temperature report paired 365 nights in 131 ms. These measurements cover server responses with warm caches. The phone trial measures end-to-end entry and rendering latency separately.

The same Unraid run backed up the 3,414,391,327-byte synthetic database, application image and keys through the operational restic script in 8 seconds. The repository occupied 101,376,014 bytes with this repetitive fixture. Restic read and verified every pack. With the original installation offline, recovery on empty volumes took 57 seconds including checks. The original owner session opened the same 365-day report, the sensor count and sum matched and all sources were paused. Both installations used the same physical host and storage pool. Recovery after losing that pool requires an independently stored copy.

The implemented vertical slice spans offline entry, correction, source ingestion, the combined day view, descriptive analysis and export. Release acceptance still requires comparing real account and sensor records and completing the seven-day phone trial.

The Linux release workflow exercises an encrypted restic backup and restore on fresh volumes. It verifies an original session key, a journal hash, a known night, a later erasure and paused integrations. The Garmin importer accepts uploads up to 1 GiB and individual FIT files up to 64 MiB. It inventories unrelated and invalid files, retains selected measurements by source digest and excludes erased days on replay. Keep the original export for future decoders.

Later work includes a community adapter if a real data gap warrants one and open-ended natural-language analysis. MCP supports per-report grants over stdio and private OAuth-protected HTTP. See the [implementation plan](docs/plan/README.md) and [roadmap acceptance criteria](docs/plan/06-roadmap-en-tests.md).

## Native Android app

Open **Dagboek → Mijn dagoverzicht** to record energy, mood or headache severity on this phone. Choose the day at the top to review earlier check-ins. The form defaults to the current time on the selected day. Use **Begintijd aanpassen** to backdate a record and **Eindtijd invoeren** to enter a completed interval. A headache started here can be closed later using **Eindtijd toevoegen**. The device shows an episode that crosses midnight on both days, with its total duration. Point ratings and older observations without a recorded end stay on their original day. The device queues changes offline and synchronizes them when paired. The web diary includes completed overlapping intervals in its daily view.

The Android client stores one-tap favorites and its journal queue on the device. Open **Dagboek → Favorieten instellen** to add a named action such as a 330 ml glass of water. Coffee and water are available before pairing. Once paired, opening the favorite settings refreshes the available journal types from the server, including custom definitions. Saved favorites retain their original version and values offline. The editor supports text, numbers, scales, choices and booleans. Optional dates, end times and ingredients are left open. Types requiring one of those fields use the web form.

Select **Op vergrendelscherm** for up to three favorites and tap **Toon gekozen snelknoppen**. Expand the silent **Snel vastleggen** notification on the lock screen to see the actions. On Pixel, enable silent lock-screen notifications if the notification is hidden. Editing or removing a favorite invalidates its old action. The unlocked app lists the ten latest device entries with values, times and upload status. [Pixel lock-screen notification settings](https://support.google.com/pixelphone/answer/16520562)

On the web, open **Beheer → Gekoppelde telefoons**, name the phone and generate a single-use code. On Android, enter the installation's HTTPS origin and the code, then confirm **Toestel koppelen en wachtrij versturen**. This sends existing queued entries as well as future ones to the selected installation. Codes expire after ten minutes. WorkManager retries when connected, including after process death. A lost receipt is safe to replay. Revoking the phone in the web app stops future uploads; queued entries remain on the device until it pairs again with that installation. The standard encrypted backup excludes device grants and pairing codes, so pair the phone again after a restore. Tracking, screen time, places and release distribution are on the [Android roadmap](docs/plan/06-roadmap-en-tests.md#native-android-voor-de-eigenaar).

Use **Registratie corrigeren** on a recent device entry to change its values or event time while offline. The phone retains the original recording time and sends the original entry before its correction. Wait for acknowledgment before editing the same entry again. If the owner changed it on the web, the phone keeps the local proposal and shows a conflict. Review the current entry and finish the change in the web app. A successful correction creates one journal revision even if the device retries after losing the response.

Open **Dagboek → Schermtijd → Gebruikstoegang instellen**, grant Lifeline usage access in Android, return to Lifeline and select **Schermtijd opnemen**. The app records intervals when the screen is interactive or non-interactive, including transitions at the lock screen. It stores completed intervals in the phone's private database. The panel shows the five latest intervals and the time examined. Use **Nu uitlezen** to request a refresh or **Schermtijd pauzeren** to stop. After pausing, **Lokale schermtijd wissen** removes the intervals. Android keeps usage events for a limited time. Lifeline leaves gaps across restarts, detected wall-clock changes, and collection delays over 24 hours. Application names and individual app events are never stored. [Android screen events](https://developer.android.com/reference/android/app/usage/UsageEvents.Event#SCREEN_INTERACTIVE) · [Android usage history](https://developer.android.com/reference/android/app/usage/UsageStatsManager#queryEvents(long,long))

To compare screen time with sleep, pair the phone and select **Schermtijd synchroniseren**. Confirm the displayed server address. The phone can queue intervals offline. In **Inzichten → Schermtijd vóór het slapen**, choose a phone if several have uploaded. For each Garmin night, the server clips intervals to the hour before its measured sleep start. Overlapping records of the same state count once. Conflicting states reduce coverage. A fully covered hour with the screen off shows zero minutes. A night counts toward the total when both the full hour and its score are available. If Garmin sources disagree, select a sleep source.

Use **Beheer → Schermtijd op de server** to review and erase a date range in the installation time zone. This removes every interval overlapping the period across all phones and excludes it from later uploads and restores. Local copies can be erased independently in the Android app. The portable archive includes intervals and exclusions from version 5 onward.

Open **Activiteit → Routes → Routeopname starten** to start a local route. Android asks for location access on first use. The foreground service continues recording with the screen off. **Opname pauzeren** is available in both the app and its separate notification. Each fix keeps its timestamp, receipt time, time zone, coordinates, accuracy, provider and sampling profile. The latest ten sessions show point counts and gaps. After an interruption, start a new session to continue. **Lokale routes wissen** removes all finished sessions and their points after confirmation. Routes stay in the phone's private database until you enable route synchronization separately.

Open **Routes → Routekaart openen** and tap the date to view the points for a day in the phone's current time zone. You can pan, zoom and fit the whole track. Recording gaps, deleted periods and separate sessions appear as breaks. The track is available offline before pairing or installing a base map. In **Regiokaart**, a paired phone can choose **Downloaden van Lifeline** when its own server offers a map. The app shows the region and download size, checks the length and SHA-256, and replaces the previous map after validation. If the download is interrupted or cancelled, the current map remains available. You can also use **Kaartbestand kiezen** to import a Mapsforge `.map` file from the phone. Lifeline renders the stored map offline and can hide or remove it independently of recorded routes. [Regional downloads](https://download.mapsforge.org/maps/v5/) · [OpenStreetMap attribution](https://www.openstreetmap.org/copyright) · [Mapsforge source and license](https://github.com/mapsforge/mapsforge/tree/0.25.0#license)

To offer one Android map from Compose, put the verified Mapsforge archive in the mounted map directory as `android-region.map` and add a sibling `android-region.json` with `name` and the file's `sha256` in hex. Set `ANDROID_MAP_DIR` when running the host directly with a map directory other than `/maps`. Publish the descriptor after the map is in place. Lifeline accepts maps up to 2 GiB and requires an active pairing for download. The map contains public basemap data and can be kept outside Git and the encrypted data backup.

On a paired phone, select **Routes → Routesynchronisatie inschakelen** and confirm the HTTPS destination. Existing and future points upload in batches with stable observation IDs. **Nu synchroniseren** sends pending points when the server is reachable. The app also schedules synchronization at session end and periodically. Re-pairing with the same installation rechecks previously acknowledged points. Disabling route synchronization stops future batches. An upload already in flight may finish.

On the route map, choose **Bezoeken en ritten → Plek op kaart kiezen**, pan to the location, then save its name and radius. The selected day's visits are calculated offline from this phone's retained fixes. A transition between consecutive samples gives a time window for arrival or departure. Adjacent fixes inside the same place give an estimated observed duration. A single fix shows unknown duration. Changing a radius or erasing route points updates the history. Named places are stored on this device. Removing a place removes its visit view and keeps the recorded route.

Choose **Bezoeken en ritten → Verplaatsingen** to see travel estimates for the selected day. Version 1 uses distance, elapsed time and the reported horizontal accuracy to estimate walking, cycling or vehicle travel. The thresholds are heuristics. For example, a slow car can resemble a bicycle. Tap **Vervoer aanpassen** to mark a train, car or another mode. Select part of a trip for a transfer. The app keeps the choice on the phone against the pair of observations for each selected leg. Recalculation preserves it, and **Schatting herstellen** restores the estimate. Erasing a period also removes corrections for legs that cross it.

In the web app, use **Beheer → Telefoonroutes** to review a date range in the server time zone. Download its GPX or confirm permanent erasure across all phones for the entire range, including later offline uploads. Enabled phones apply the exclusion to their local history on their next synchronization. GPX starts a new track segment at a measurement gap or an erased interval. Downloads containing exact coordinates require an owner session.

Use **Meetinstellingen** while paused to set each interval and the two battery thresholds. Defaults request a fix every 30 seconds in motion, every two minutes at 15–30% battery, every ten minutes after two minutes of observed stillness and every 15 minutes below 15% battery or in system power saver. Charging bypasses the percentage thresholds. Android controls when fixes arrive and their accuracy. [Android location requests](https://developer.android.com/reference/android/location/LocationRequest)

### Record the location timeline automatically

Open **Activiteit → Routes → Automatische opname instellen**. Grant location access, open Android's app settings to allow Lifeline to use location all the time, and allow its recording notifications. Return to Lifeline and choose **Automatische opname aanzetten**. Lifeline records with the screen off and requests a new recording session after the first unlock following reboot. **Opname pauzeren** in the app or notification stops the recording and disables automatic restart. You can turn it back on from the same screen. Route synchronization has its own opt-in. [Android background location](https://developer.android.com/develop/sensors-and-location/location/permissions/background)

If Android location goes offline mid-recording, Lifeline shows a waiting notification and retries. The next valid fix after recovery starts a new map segment. A forced stop through Android requires you to open Lifeline and resume manually, even if the device has rebooted since. If an initial boot attempt is blocked by disabled location or permissions, the app offers the settings or resume action when you return to Routes. Short trips can be sparsely sampled with the stationary and power saver intervals. [Android behavior after a forced stop](https://developer.android.com/about/versions/15/behavior-changes-all#stopped-state)

Build from `src/Android` with JDK 17, Android SDK Platform 35 and `./gradlew :app:assembleDebug` (Windows: `.\gradlew.bat :app:assembleDebug`). The APK is written to `app/build/outputs/apk/debug/app-debug.apk` and uses a separate debug application ID. Run `./gradlew :app:connectedDebugAndroidTest` on a disposable Android 12+ emulator to verify two independent notification actions. These tests write synthetic entries to the test device.

### Import Google Maps Timeline

On the phone that holds the history, open Android **Instellingen → Locatie → Locatieservices → Tijdlijn** and export the Timeline data to a file. In Lifeline, open **Beheer → Google Maps-tijdlijn importeren**, select that JSON file and choose **Voorvertoning maken**. Review the date range and counts before confirming. The importer accepts the Android device format with `semanticSegments` and `rawSignals`. [Google Timeline export instructions](https://support.google.com/maps/answer/6258979?co=GENIE.Platform%3DAndroid&hl=nl)

You can also select an older Google Takeout ZIP with Location History, or a standalone `Records.json`, `Location History.json` or monthly **Semantic Location History** JSON file. The preview identifies the formats by their JSON collections, such as `locations` and `timelineObjects`. The ZIP importer processes recognized location files and counts unrelated files without reading their content. Select the location history product if it is still offered in your Takeout account. [Google Takeout instructions](https://support.google.com/accounts/answer/3024190?hl=nl)

The preview identifies exact duplicates and conflicting visits or trips with the same times. Confirmation writes the eligible records to your Lifeline server in one transaction. Google place and activity classifications remain source estimates. Route points and reported coordinates are stored separately from trip endpoints. Historic estimated waypoints with no time per point retain their sequence as route geometry. Wi-Fi scan records are skipped. Portable archive version 9 includes location records and version 10 includes the untimed route geometry. **Beheer → Telefoonroutes → Periode wissen** also removes Google records in that period, including any visits or trips that overlap it. The exclusion applies to subsequent imports and restores.

### Web location timeline and basemap

Open **Tijdlijn** and select a day. **Locatietijdlijn** combines imported visits and trips with synchronized phone tracks in time order. Select a list item to center the map, or tap a marker or line to see its time and source. An imported trip with endpoints alone shows two markers. Estimated Takeout waypoints without times per point use a dashed line. Phone tracks break at detected gaps and across erasures.

Open **Locatiekalender** in the web timeline or tap the calendar icon on the Android **Lifeline-server** map to find days with location history. The markers identify Google data, phone measurements and erasures in the shared timeline time zone. Tap a date to open its map. The marks indicate available evidence and the day view shows the details.

Lifeline also estimates unnamed visits and trips from synchronized phone fixes. A stop needs at least five minutes of consecutive accurate measurements within the same small area. The report shows the time between the first and last fix and shows arrival or departure windows when there is an adjacent measurement. A **Meetgat** row marks a break in a recording. The estimates split at session boundaries, large time discrepancies and erased periods. Simulated fixes and fixes with accuracy worse than 50 m stay in the raw history. Trip distances follow the observed points. Both clients read the same estimates from the Lifeline server.

Select a phone trip and open **Vervoersschatting** to inspect its estimated legs. The server uses displacement, the location accuracy of both fixes and elapsed device time. It can suggest walking, cycling or motorized transport. An interval over three minutes between fixes or a speed range crossing a threshold leaves the leg unknown. A single mode is shown for the whole trip only when every leg supports that mode. Manual choices and the calculated legs remain separately visible.

Open **Plek zoeken** in the web location timeline or on the Android **Lifeline-server** map. Enter part of a place name to search imported Google visits, manually named stops and automatically recognized returns. Leave the dates empty to search the whole timeline. Use **Verder terug zoeken** if the current part of the timeline has no matches, or **Meer bezoeken** after results. Select a result to open the corresponding day and center the map on that visit when it has coordinates. Searches use your own Lifeline server and the same location read permission as the day view.

Select an imported visit or an estimated phone stop and choose **Bezoek benoemen** to give that visit a name. The name appears in both clients and in **Plek zoeken**. **Oorspronkelijke naam herstellen** returns to the imported name or an unnamed stop. Enable **Plaatsnamen laten wijzigen** in **Beheer → Gekoppelde telefoons** for a phone you want to edit from. This is separate from location read access. Portable archive version 11 includes these visit names. Erasing a period also removes the associated names.

Check **Naam hergebruiken bij nieuwe bezoeken** while naming a visit. Lifeline shows **Herkende plek** on later visits that match. Google visits require the same Google place ID. For phone visits the location fixes, including their accuracy margins, must fall within 100 meters of the saved pin. Visits that may belong to more than one named place keep their existing label. An explicit name on a visit takes precedence. Edit the original visit to turn reuse off. Erasing it also removes the rule. Portable archive version 14 preserves these rules and their source references.

Select a visit and choose **Tijden aanpassen** to correct its arrival and departure in the timeline's time zone. A visit can move to another calendar day. The timeline shows the original timestamps under the correction. Select a trip and choose **Vervoerswijze aanpassen** to set a mode while keeping the route evidence. **Oorspronkelijke gegevens herstellen** removes that correction. Enable **Bezoeken en ritten laten corrigeren** for phones that may edit these fields. Portable archive version 12 includes timings and travel modes. Erasing a period removes corrections overlapping either their source or their corrected times.

To move a visit on the map, select it and choose **Plek aanpassen**. Pan until the crosshair marks the desired location and choose **Plek opslaan**. Both clients show the chosen pin and disclose the source coordinates. **Oorspronkelijke plek herstellen** resets just the pin. The same mobile correction permission applies. Portable archive version 13 includes the corrected coordinates.

The built-in Natural Earth world map uses bundled data. To add streets, place names and buildings, save a Protomaps vector extract as `maps/basemap.pmtiles` next to `compose.yaml`. Compose mounts that directory read-only at `/maps`. Set `LIFE_BASEMAP_DIR` in `.env` to use a different local directory. When running directly without Compose, set `BASEMAP_FILE` to the absolute path of the archive. Lifeline serves requested byte ranges from its own origin behind the owner session. Keep the public map file outside Git and the encrypted data backup. [Protomaps basemap downloads](https://docs.protomaps.com/basemaps/downloads) · [Natural Earth](https://www.naturalearthdata.com/about/terms-of-use/)

Choose a build from the Protomaps catalog and extract just the area you need with `pmtiles extract <build-url> basemap.new.pmtiles --bbox=<west,south,east,north> --minzoom=5 --maxzoom=14`. Run `pmtiles verify basemap.new.pmtiles`, then move it into the mounted directory as `basemap.pmtiles`. Outside the regional coverage, the world map still shows the recorded locations. Android can display streets offline after you import a Mapsforge region through **Regiokaart**. [PMTiles CLI](https://docs.protomaps.com/pmtiles/cli) · [Mapsforge regions](https://download.mapsforge.org/maps/v5/)

### View the shared location timeline on Android

In the web app, open **Beheer → Gekoppelde telefoons** and enable **Locatiegeschiedenis laten lezen** for the paired phone. This gives that phone read access to imported Google visits and routes and synchronized tracks from all phones. You can turn it off independently of pairing and uploads. The permission is disabled for new and existing devices until you enable it.

In the Android app, open **Activiteit → Routes → Routekaart openen → Lifeline-server** and choose a day. The map and list show the same server history and time zone as the web app. Tap a row to fit its shapes or tap a shape to see its time. Android draws the data over its installed Mapsforge region, when available. It keeps the server report in memory while the screen is active. **Vernieuwen** rechecks access and reloads the day. **Dit toestel** opens the offline route history and local place visits.

### Signed Android releases

The installable package is `ink.roes.lifeline`. Android asks you to confirm installation when opening its APK on your phone. The preview package `ink.roes.lifeline.debug` has its own journal and pairing. A production update uses the same package and signing certificate as the previous production version. [Android app signing](https://developer.android.com/studio/publish/app-signing)

Release tags use `android-vMAJOR.MINOR.PATCH`, for example `android-v0.1.1`. Gradle derives the version code as `major × 1,000,000 + minor × 1,000 + patch`. Minor and patch each range from 0 to 999. The build rejects values outside Android's version code range. Push a higher version tag at the tested commit to publish the APK and its SHA-256 checksum. [Android versioning](https://developer.android.com/studio/publish/versioning) [Lifeline Android downloads](https://github.com/sjroesink/Lifeline/releases)

The tag workflow uses the GitHub environment `android-release`. Configure its secrets `ANDROID_KEYSTORE_BASE64`, `ANDROID_STORE_PASSWORD` and `ANDROID_KEY_PASSWORD`, and variables `ANDROID_KEY_ALIAS` and `ANDROID_CERT_SHA256`. Keep the original encrypted signing keystore and recovery credentials in owner-controlled storage. The workflow verifies the certificate against the expected SHA-256 fingerprint before publishing. To verify a download, run `sha256sum --check lifeline-VERSION.apk.sha256` in the download directory and use `apksigner verify --print-certs lifeline-VERSION.apk`. The Lifeline release certificate fingerprint is `5677384aadaa3b50e751ca71d540e5db25a48b59e97ae2e02a3a37621cf47eef`. [APK signature verification](https://developer.android.com/tools/apksigner)

The optional `ServerUploadTest` also exercises Keystore and real WorkManager delivery over HTTPS. On a disposable emulator with an empty debug app, forward an unused device TCP port with `adb reverse` to an isolated Lifeline HTTPS server whose certificate covers localhost. Pass the test instrumentation arguments `serverPort`, `certificate` (base64 DER public certificate) and `pairingCode` (fresh code from that server). The test trusts the supplied certificate only inside the instrumentation process. It simulates lost receipts for both creation and correction. The isolated server should contain one entry for two cups, observed 45 minutes before recording, and one prior revision for a single cup. Dispose of the test installation afterward.
