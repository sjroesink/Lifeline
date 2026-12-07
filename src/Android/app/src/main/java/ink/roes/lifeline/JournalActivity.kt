package ink.roes.lifeline

import android.content.Intent
import android.content.SharedPreferences
import android.database.SQLException
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.activity.enableEdgeToEdge
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.launch
import kotlinx.serialization.json.Json

private enum class AppTab(val labelRes: Int, val iconRes: Int) {
    TODAY(R.string.nav_today, R.drawable.ic_lifeline_mark),
    CHECKINS(R.string.nav_checkins, R.drawable.ic_journal),
    ACTIVITY(R.string.nav_activity, R.drawable.ic_route),
    SETTINGS(R.string.nav_settings, R.drawable.ic_settings),
}

class JournalActivity : ComponentActivity() {
    private var incomingPairingQr by mutableStateOf<PairingQrPayload?>(null)

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        enableEdgeToEdge()
        handlePairingIntent(intent)
        val database = JournalDatabase.open(this)
        val queue = database.queue()
        val routes = database.routes()
        val screens = database.screens()
        JournalUpload.schedule(this)
        RouteUpload.schedule(this)
        ScreenUpload.schedule(this)
        QuickActions.refresh(this)
        LockScreenTiles.refreshAll(this)
        LockScreenWidget.refreshAll(this)

        setContent {
            LifelineTheme {
                LifelineApp(
                    queue = queue,
                    routes = routes,
                    screens = screens,
                    incomingQr = incomingPairingQr,
                    onConsumeQr = { incomingPairingQr = null },
                )
            }
        }
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        handlePairingIntent(intent)
    }

    private fun handlePairingIntent(intent: Intent?) {
        val raw = intent?.dataString ?: return
        PairingQr.parse(raw)?.let { incomingPairingQr = it }
    }
}

@Composable
private fun LifelineApp(
    queue: JournalQueue,
    routes: RouteHistory,
    screens: ScreenHistory,
    incomingQr: PairingQrPayload?,
    onConsumeQr: () -> Unit,
) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val snackbar = remember { SnackbarHostState() }
    var currentTab by rememberSaveable { mutableStateOf(AppTab.TODAY) }

    LaunchedEffect(incomingQr) {
        if (incomingQr != null) currentTab = AppTab.SETTINGS
    }

    val pendingCount by remember { queue.count() }.collectAsState(initial = 0)
    val recentEntries by remember { queue.recent() }.collectAsState(initial = emptyList())
    val rejectedCount by remember { queue.rejectedCount() }.collectAsState(initial = 0)
    val recentRoutes by remember { routes.recent() }.collectAsState(initial = emptyList())
    val routeActive = recentRoutes.any { it.endedAt == null }
    val screenCursor by remember { screens.status() }.collectAsState(initial = null)
    val screenActive = screenCursor != null

    val phone = remember(context) { PhoneConnection(context.applicationContext) }
    var paired by remember { mutableStateOf(phone.isPaired) }
    DisposableEffect(phone) {
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ -> paired = phone.isPaired }
        phone.preferences.registerOnSharedPreferenceChangeListener(listener)
        paired = phone.isPaired
        onDispose { phone.preferences.unregisterOnSharedPreferenceChangeListener(listener) }
    }

    fun showMessage(text: String) {
        scope.launch {
            snackbar.currentSnackbarData?.dismiss()
            snackbar.showSnackbar(text, duration = SnackbarDuration.Short)
        }
    }

    val updateController = rememberAppUpdateController(::showMessage)

    Scaffold(
        containerColor = MaterialTheme.colorScheme.background,
        snackbarHost = { SnackbarHost(snackbar) },
        bottomBar = {
            NavigationBar(
                containerColor = MaterialTheme.colorScheme.surfaceContainer,
                tonalElevation = 0.dp,
            ) {
                for (tab in AppTab.entries) {
                    val selected = currentTab == tab
                    NavigationBarItem(
                        selected = selected,
                        onClick = { currentTab = tab },
                        icon = {
                            BadgedBox(
                                badge = {
                                    if (tab == AppTab.ACTIVITY && (routeActive || screenActive)) {
                                        Badge(containerColor = MaterialTheme.colorScheme.primary)
                                    } else if (tab == AppTab.SETTINGS && (rejectedCount > 0 || updateController.availableUpdate != null)) {
                                        Badge(
                                            containerColor = if (rejectedCount > 0) MaterialTheme.colorScheme.error
                                                else MaterialTheme.colorScheme.tertiary
                                        )
                                    }
                                }
                            ) {
                                Icon(
                                    painterResource(tab.iconRes),
                                    contentDescription = stringResource(tab.labelRes),
                                    modifier = Modifier.size(22.dp),
                                )
                            }
                        },
                        label = {
                            Text(
                                stringResource(tab.labelRes),
                                style = MaterialTheme.typography.labelSmall,
                                maxLines = 1,
                                overflow = TextOverflow.Ellipsis,
                            )
                        },
                        colors = NavigationBarItemDefaults.colors(
                            selectedIconColor = MaterialTheme.colorScheme.onPrimaryContainer,
                            selectedTextColor = MaterialTheme.colorScheme.onBackground,
                            indicatorColor = MaterialTheme.colorScheme.primaryContainer,
                            unselectedIconColor = MaterialTheme.colorScheme.onSurfaceVariant,
                            unselectedTextColor = MaterialTheme.colorScheme.onSurfaceVariant,
                        ),
                    )
                }
            }
        },
    ) { padding ->
        Box(modifier = Modifier.fillMaxSize().padding(padding)) {
            when (currentTab) {
                AppTab.TODAY -> TodayTab(
                    paired = paired,
                    pendingCount = pendingCount,
                    rejectedCount = rejectedCount,
                    routeActive = routeActive,
                    recent = recentEntries,
                    queue = queue,
                    onManualSaved = { showMessage(context.getString(R.string.saved)) },
                    updateController = updateController,
                    onRecordFavorite = { favorite ->
                        scope.launch {
                            try {
                                queue.insert(favorite.entry())
                                showMessage(context.getString(R.string.quick_recorded, favorite.name))
                                JournalUpload.schedule(context)
                            } catch (_: SQLException) {
                                showMessage(context.getString(R.string.save_failed))
                            }
                        }
                    },
                    onCorrectEntry = { entry, at, values ->
                        scope.launch {
                            try {
                                val updated = queue.correct(entry.id, entry.serverVersion, at, values)
                                showMessage(context.getString(if (updated == 1) R.string.saved else R.string.correction_stale))
                                if (updated == 1) JournalUpload.schedule(context)
                            } catch (_: SQLException) {
                                showMessage(context.getString(R.string.save_failed))
                            }
                        }
                    },
                    onDeleteEntry = { entry ->
                        scope.launch {
                            try {
                                val deleted = queue.requestDelete(entry.id, entry.serverVersion)
                                if (deleted == 1) {
                                    val msg = if (entry.syncState == "sent") R.string.entry_delete_queued else R.string.entry_deleted
                                    showMessage(context.getString(msg))
                                    if (entry.syncState == "sent") JournalUpload.schedule(context)
                                } else {
                                    showMessage(context.getString(R.string.correction_stale))
                                }
                            } catch (_: SQLException) {
                                showMessage(context.getString(R.string.save_failed))
                            }
                        }
                    },
                    onOpenLockScreenStudio = { currentTab = AppTab.SETTINGS },
                    onOpenCheckIns = { currentTab = AppTab.CHECKINS },
                    onOpenActivity = { currentTab = AppTab.ACTIVITY },
                    onTapSyncPill = {
                        if (paired) {
                            JournalUpload.schedule(context)
                            RouteUpload.schedule(context)
                            ScreenUpload.schedule(context)
                            showMessage(context.getString(R.string.sync_now))
                        } else {
                            currentTab = AppTab.SETTINGS
                        }
                    },
                )
                AppTab.CHECKINS -> CheckInScreen(
                    queue = queue,
                    showBack = false,
                    onMessage = ::showMessage,
                )
                AppTab.ACTIVITY -> ActivityTab(
                    routeActive = routeActive,
                    screenActive = screenActive,
                )
                AppTab.SETTINGS -> SettingsTab(
                    pendingCount = pendingCount,
                    rejectedCount = rejectedCount,
                    updateController = updateController,
                    incomingQr = incomingQr,
                    onConsumeQr = onConsumeQr,
                    onMessage = ::showMessage,
                )
            }
        }
    }
}

@Composable
private fun TodayTab(
    paired: Boolean,
    pendingCount: Int,
    rejectedCount: Int,
    routeActive: Boolean,
    recent: List<PendingEntry>,
    queue: JournalQueue,
    onManualSaved: () -> Unit,
    updateController: AppUpdateController,
    onRecordFavorite: (Favorite) -> Unit,
    onCorrectEntry: (PendingEntry, String, String) -> Unit,
    onDeleteEntry: (PendingEntry) -> Unit,
    onOpenLockScreenStudio: () -> Unit,
    onOpenCheckIns: () -> Unit,
    onOpenActivity: () -> Unit,
    onTapSyncPill: () -> Unit,
) {
    val context = LocalContext.current
    var recording by rememberSaveable { mutableStateOf(false) }
    val todayLabel = remember { LocalDate.now().format(DateTimeFormatter.ofLocalizedDate(FormatStyle.FULL)) }
    val types = remember(recent) {
        val store = Favorites(context.applicationContext)
        (store.manualTypes() + store.list().map { it.type }).associateBy { it.key to it.version }
    }
    if (recording) {
        ManualJournalDialog(queue, onDismiss = { recording = false }, onSaved = {
            recording = false
            onManualSaved()
        })
    }

    LazyColumn(
        modifier = Modifier.fillMaxSize(),
        contentPadding = PaddingValues(horizontal = 18.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(18.dp),
    ) {
        // Branded header + live sync status pill
        item {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.SpaceBetween,
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                    modifier = Modifier.weight(1f),
                ) {
                    TintedIconBadge(
                        iconRes = R.drawable.ic_lifeline_mark,
                        size = 42.dp,
                        iconSize = 22.dp,
                    )
                    Column {
                        Text(stringResource(R.string.app_name), style = MaterialTheme.typography.headlineMedium)
                        Text(
                            todayLabel,
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                            maxLines = 1,
                            overflow = TextOverflow.Ellipsis,
                        )
                    }
                }
                val (syncText, syncTone) = when {
                    rejectedCount > 0 -> stringResource(R.string.entry_rejected) to StatusTone.Danger
                    !paired -> stringResource(R.string.sync_status_offline) to StatusTone.Neutral
                    pendingCount > 0 -> stringResource(R.string.sync_status_queue, pendingCount) to StatusTone.Warning
                    else -> stringResource(R.string.sync_status_paired_synced) to StatusTone.Positive
                }
                val (pillBg, pillFg) = statusColors(syncTone)
                Surface(
                    onClick = onTapSyncPill,
                    color = pillBg,
                    shape = CircleShape,
                ) {
                    Row(
                        modifier = Modifier.padding(horizontal = 10.dp, vertical = 6.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(5.dp),
                    ) {
                        Icon(
                            painterResource(R.drawable.ic_sync),
                            contentDescription = null,
                            tint = pillFg,
                            modifier = Modifier.size(13.dp),
                        )
                        Text(syncText, style = MaterialTheme.typography.labelMedium, color = pillFg, maxLines = 1)
                    }
                }
            }
        }

        // Update banner when a newer verified GitHub release is available
        if (updateController.showHomeBanner) {
            item {
                UpdateAvailableBanner(
                    controller = updateController,
                    onOpenSettings = onOpenLockScreenStudio,
                )
            }
        }

        // Active route recording banner (visible immediately from Home if GPS is running)
        if (routeActive) {
            item {
                val (bg, fg) = statusColors(StatusTone.Positive)
                Surface(
                    onClick = onOpenActivity,
                    color = bg,
                    shape = MaterialTheme.shapes.large,
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 12.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                    ) {
                        Icon(painterResource(R.drawable.ic_route), contentDescription = null, tint = fg, modifier = Modifier.size(20.dp))
                        Text(
                            stringResource(R.string.route_active),
                            style = MaterialTheme.typography.titleSmall,
                            color = fg,
                            modifier = Modifier.weight(1f),
                        )
                        Icon(painterResource(R.drawable.ic_chevron_right), contentDescription = null, tint = fg, modifier = Modifier.size(18.dp))
                    }
                }
            }
        }

        item {
            Button(onClick = { recording = true }, modifier = Modifier.fillMaxWidth()) {
                Icon(painterResource(R.drawable.ic_add), contentDescription = null, modifier = Modifier.size(18.dp))
                Spacer(Modifier.width(6.dp))
                Text(stringResource(R.string.journal_new_entry))
            }
        }

        // Tactile quick-capture favorites grid + Lock Screen status bar
        item {
            QuickCaptureSection(
                onRecord = onRecordFavorite,
                onOpenLockScreenStudio = onOpenLockScreenStudio,
            )
        }

        // Daily check-in launcher card
        item {
            LifelineCard(
                modifier = Modifier.fillMaxWidth(),
                onClick = onOpenCheckIns,
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth().padding(14.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    TintedIconBadge(R.drawable.ic_energy, size = 40.dp, iconSize = 20.dp)
                    Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                        Text(stringResource(R.string.checkin_quick_title), style = MaterialTheme.typography.titleMedium)
                        Text(
                            stringResource(R.string.checkin_quick_subtitle),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    Icon(
                        painterResource(R.drawable.ic_chevron_right),
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.onSurfaceVariant,
                        modifier = Modifier.size(20.dp),
                    )
                }
            }
        }

        // Recent entries header
        item {
            SectionHeader(
                title = stringResource(R.string.recent_entries),
                subtitle = if (pendingCount > 0) stringResource(R.string.pending_entries, pendingCount) else null,
            )
        }

        if (recent.isEmpty()) {
            item {
                LifelineCard(
                    modifier = Modifier.fillMaxWidth(),
                    containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
                ) {
                    Column(
                        modifier = Modifier.fillMaxWidth().padding(20.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(6.dp),
                    ) {
                        TintedIconBadge(R.drawable.ic_coffee, size = 44.dp, iconSize = 22.dp)
                        Text(stringResource(R.string.recent_empty_title), style = MaterialTheme.typography.titleMedium)
                        Text(
                            stringResource(R.string.recent_empty_body),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }
            }
        } else {
            items(recent, key = { it.id }) { entry ->
                val type = remember(entry.schemaJson, types) {
                    entry.schemaJson?.let { Json.decodeFromString<FavoriteType>(it) }
                        ?: types[entry.type to entry.typeVersion]
                }
                LifelineCard(modifier = Modifier.fillMaxWidth()) {
                    Box(modifier = Modifier.padding(14.dp)) {
                        RecentEntry(
                            entry = entry,
                            type = type,
                            onDelete = { onDeleteEntry(entry) },
                        ) { at, values ->
                            onCorrectEntry(entry, at, values)
                        }
                    }
                }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun ActivityTab(
    routeActive: Boolean,
    screenActive: Boolean,
) {
    var selectedSection by rememberSaveable { mutableIntStateOf(0) }

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 18.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(16.dp),
    ) {
        Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(stringResource(R.string.nav_activity), style = MaterialTheme.typography.headlineMedium)
            Text(
                stringResource(R.string.activity_subtitle),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }

        SingleChoiceSegmentedButtonRow(modifier = Modifier.fillMaxWidth()) {
            SegmentedButton(
                selected = selectedSection == 0,
                onClick = { selectedSection = 0 },
                shape = SegmentedButtonDefaults.itemShape(0, 2),
                icon = {
                    Icon(painterResource(R.drawable.ic_route), contentDescription = null, modifier = Modifier.size(16.dp))
                },
                label = {
                    Text(stringResource(if (routeActive) R.string.route_active else R.string.routes), maxLines = 1, overflow = TextOverflow.Ellipsis)
                },
            )
            SegmentedButton(
                selected = selectedSection == 1,
                onClick = { selectedSection = 1 },
                shape = SegmentedButtonDefaults.itemShape(1, 2),
                icon = {
                    Icon(painterResource(R.drawable.ic_screen), contentDescription = null, modifier = Modifier.size(16.dp))
                },
                label = {
                    Text(stringResource(R.string.screen_title) + if (screenActive) " · ●" else "", maxLines = 1, overflow = TextOverflow.Ellipsis)
                },
            )
        }

        if (selectedSection == 0) RoutePanel() else ScreenPanel()
    }
}

@Composable
private fun SettingsTab(
    pendingCount: Int,
    rejectedCount: Int,
    updateController: AppUpdateController,
    incomingQr: PairingQrPayload?,
    onConsumeQr: () -> Unit,
    onMessage: (String) -> Unit,
) {
    val context = LocalContext.current
    val versionName = updateController.installedName

    Column(
        modifier = Modifier
            .fillMaxSize()
            .verticalScroll(rememberScrollState())
            .padding(horizontal = 18.dp, vertical = 16.dp),
        verticalArrangement = Arrangement.spacedBy(18.dp),
    ) {
        Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
            Text(stringResource(R.string.lockscreen_section_title), style = MaterialTheme.typography.headlineMedium)
            Text(
                stringResource(R.string.lockscreen_section_subtitle),
                style = MaterialTheme.typography.bodySmall,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }

        LockScreenStudio(onMessage = onMessage)

        HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)

        PhonePanel(
            pendingCount = pendingCount,
            rejectedCount = rejectedCount,
            incomingQr = incomingQr,
            onConsumeQr = onConsumeQr,
            onMessage = onMessage,
            onSynced = { onMessage(context.getString(R.string.sync_now)) },
        )

        AppUpdateCard(
            controller = updateController,
            onMessage = onMessage,
        )

        LifelineCard(
            modifier = Modifier.fillMaxWidth(),
            containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
        ) {
            Column(
                modifier = Modifier.padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(6.dp),
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(8.dp),
                ) {
                    Icon(
                        painterResource(R.drawable.ic_lifeline_mark),
                        contentDescription = null,
                        tint = MaterialTheme.colorScheme.primary,
                        modifier = Modifier.size(18.dp),
                    )
                    Text(stringResource(R.string.settings_about_title), style = MaterialTheme.typography.titleSmall)
                }
                Text(
                    stringResource(R.string.settings_version, versionName),
                    style = MaterialTheme.typography.labelMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
                Text(
                    stringResource(R.string.settings_privacy_note),
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
        }
    }
}
