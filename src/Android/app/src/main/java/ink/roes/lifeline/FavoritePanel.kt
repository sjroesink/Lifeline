package ink.roes.lifeline

import android.Manifest
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.os.Build
import android.provider.Settings
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import org.json.JSONObject

@Composable
internal fun rememberFavoritesState(): Triple<List<Favorite>, List<FavoriteType>, Boolean> {
    val context = LocalContext.current
    val store = remember(context) { Favorites(context.applicationContext) }
    var items by remember { mutableStateOf(store.list()) }
    var types by remember { mutableStateOf(store.types()) }
    var enabled by remember { mutableStateOf(store.enabled) }
    DisposableEffect(store) {
        val listener = SharedPreferences.OnSharedPreferenceChangeListener { _, _ ->
            items = store.list()
            types = store.types()
            enabled = store.enabled
        }
        store.preferences.registerOnSharedPreferenceChangeListener(listener)
        items = store.list()
        types = store.types()
        enabled = store.enabled
        onDispose { store.preferences.unregisterOnSharedPreferenceChangeListener(listener) }
    }
    return Triple(items, types, enabled)
}

@Composable
internal fun QuickCaptureSection(
    onRecord: (Favorite) -> Unit,
    onOpenLockScreenStudio: () -> Unit,
) {
    val context = LocalContext.current
    val haptics = LocalHapticFeedback.current
    val (items, _, enabled) = rememberFavoritesState()
    val pinnedCount = items.count { it.pinned }

    Column(verticalArrangement = Arrangement.spacedBy(12.dp)) {
        SectionHeader(
            title = stringResource(R.string.quick_capture_title),
            subtitle = stringResource(R.string.quick_capture_subtitle),
            actionLabel = stringResource(R.string.lockscreen_manage_cta),
            onAction = onOpenLockScreenStudio,
        )

        if (items.isEmpty()) {
            LifelineCard(
                modifier = Modifier.fillMaxWidth(),
                onClick = onOpenLockScreenStudio,
            ) {
                Row(
                    modifier = Modifier.padding(16.dp),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    TintedIconBadge(R.drawable.ic_add)
                    Text(
                        stringResource(R.string.quick_capture_empty),
                        style = MaterialTheme.typography.bodyMedium,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
            }
        } else {
            val rows = items.chunked(2)
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                for (row in rows) {
                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                    ) {
                        for (favorite in row) {
                            QuickCaptureCard(
                                favorite = favorite,
                                summary = remember(favorite) { favorite.summary(context) },
                                modifier = Modifier.weight(1f),
                                onClick = {
                                    haptics.performHapticFeedback(HapticFeedbackType.LongPress)
                                    onRecord(favorite)
                                },
                            )
                        }
                        if (row.size == 1) {
                            Spacer(Modifier.weight(1f))
                        }
                    }
                }
            }
        }

        // Compact lock-screen status bar linking straight to the Lock Screen Studio.
        val bannerTone = when {
            enabled && pinnedCount > 0 -> StatusTone.Positive
            pinnedCount > 0 -> StatusTone.Warning
            else -> StatusTone.Neutral
        }
        val (badgeBg, badgeFg) = statusColors(bannerTone)
        val bannerText = when {
            enabled && pinnedCount > 0 -> stringResource(R.string.lockscreen_banner_active, pinnedCount)
            pinnedCount > 0 -> stringResource(R.string.lockscreen_banner_paused, pinnedCount)
            else -> stringResource(R.string.lockscreen_banner_setup)
        }
        LifelineCard(
            modifier = Modifier.fillMaxWidth(),
            containerColor = MaterialTheme.colorScheme.surfaceContainerLow,
            onClick = onOpenLockScreenStudio,
        ) {
            Row(
                modifier = Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 12.dp),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                TintedIconBadge(
                    iconRes = R.drawable.ic_lock,
                    size = 36.dp,
                    iconSize = 18.dp,
                    containerColor = badgeBg,
                    tint = badgeFg,
                )
                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(1.dp)) {
                    Text(
                        stringResource(R.string.lockscreen_section_title),
                        style = MaterialTheme.typography.titleSmall,
                    )
                    Text(
                        bannerText,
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
}

@Composable
private fun QuickCaptureCard(
    favorite: Favorite,
    summary: String,
    modifier: Modifier = Modifier,
    onClick: () -> Unit,
) {
    LifelineCard(
        modifier = modifier,
        containerColor = MaterialTheme.colorScheme.surface,
        borderColor = if (favorite.pinned) MaterialTheme.colorScheme.primary.copy(alpha = 0.28f)
            else MaterialTheme.colorScheme.outlineVariant,
        onClick = onClick,
    ) {
        Column(
            modifier = Modifier.fillMaxWidth().padding(14.dp),
            verticalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.Top,
            ) {
                TintedIconBadge(
                    iconRes = iconForEntryType(favorite.type.key),
                    size = 38.dp,
                    iconSize = 19.dp,
                )
                if (favorite.pinned) {
                    Surface(
                        color = MaterialTheme.colorScheme.primaryContainer.copy(alpha = 0.7f),
                        shape = CircleShape,
                    ) {
                        Icon(
                            painterResource(R.drawable.ic_lock),
                            contentDescription = stringResource(R.string.pin_favorite),
                            tint = MaterialTheme.colorScheme.onPrimaryContainer,
                            modifier = Modifier.padding(5.dp).size(12.dp),
                        )
                    }
                }
            }
            Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(
                    favorite.name,
                    style = MaterialTheme.typography.titleMedium,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Text(
                    summary,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
        }
    }
}

@Composable
internal fun LockScreenStudio(
    onMessage: (String) -> Unit,
) {
    val context = LocalContext.current
    val store = remember(context) { Favorites(context.applicationContext) }
    val (items, types, enabled) = rememberFavoritesState()
    val pinned = remember(items) { items.filter { it.pinned } }
    val scope = rememberCoroutineScope()
    val owner = LocalLifecycleOwner.current

    var diagnostics by remember { mutableStateOf(QuickActions.diagnostics(context)) }
    var loadingTypes by remember { mutableStateOf(false) }
    var editingId by rememberSaveable { mutableStateOf<String?>(null) }
    var draftTemplate by remember { mutableStateOf<FavoriteTemplate?>(null) }
    var draftPrefersPin by rememberSaveable { mutableStateOf(false) }
    var showEditor by rememberSaveable { mutableStateOf(false) }
    var showPixelTip by rememberSaveable { mutableStateOf(false) }

    DisposableEffect(owner, context) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME) {
                diagnostics = QuickActions.diagnostics(context)
            }
        }
        owner.lifecycle.addObserver(observer)
        onDispose { owner.lifecycle.removeObserver(observer) }
    }

    LaunchedEffect(Unit) {
        if (PhoneConnection(context).isPaired) {
            loadingTypes = true
            try {
                withContext(Dispatchers.IO) { store.refreshTypes() }
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                // Keep cached journal definitions offline.
            } finally {
                loadingTypes = false
            }
        }
    }

    fun tryEnableLockScreen() {
        val ok = store.enable()
        diagnostics = QuickActions.diagnostics(context)
        if (!ok) {
            onMessage(context.getString(R.string.notification_disabled))
        }
    }

    val notificationPermission = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { allowed ->
        diagnostics = QuickActions.diagnostics(context)
        if (allowed) tryEnableLockScreen()
        else onMessage(context.getString(R.string.notification_disabled))
    }

    fun requestEnable() {
        if (Build.VERSION.SDK_INT >= 33 &&
            context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
        ) {
            notificationPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
        } else {
            tryEnableLockScreen()
        }
    }

    fun openNewFavorite(template: FavoriteTemplate? = null, preferPin: Boolean = pinned.size < Favorites.MAX_LOCKSCREEN_PINS) {
        editingId = null
        draftTemplate = template
        draftPrefersPin = preferPin
        showEditor = true
    }

    fun openEditFavorite(favorite: Favorite) {
        editingId = favorite.id
        draftTemplate = null
        draftPrefersPin = favorite.pinned
        showEditor = true
    }

    fun openNotificationSettings(channelOnly: Boolean) {
        val intent = if (channelOnly) {
            Intent(Settings.ACTION_CHANNEL_NOTIFICATION_SETTINGS)
                .putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)
                .putExtra(Settings.EXTRA_CHANNEL_ID, QuickActions.channel)
        } else {
            Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS)
                .putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)
        }
        runCatching { context.startActivity(intent) }.onFailure {
            runCatching {
                context.startActivity(
                    Intent(Settings.ACTION_APP_NOTIFICATION_SETTINGS)
                        .putExtra(Settings.EXTRA_APP_PACKAGE, context.packageName)
                )
            }
        }
    }

    Column(verticalArrangement = Arrangement.spacedBy(16.dp)) {
        // 1. Live interactive lock-screen preview card
        LockScreenPreviewCard(
            pinned = pinned,
            enabled = enabled,
            onTapSlot = { favorite ->
                if (favorite != null) openEditFavorite(favorite)
                else openNewFavorite(template = null, preferPin = true)
            },
        )

        // 2. Master switch + live system health diagnostics
        LifelineCard(modifier = Modifier.fillMaxWidth()) {
            Column(
                modifier = Modifier.padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(12.dp),
                ) {
                    Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                        Text(
                            stringResource(R.string.lockscreen_switch_title),
                            style = MaterialTheme.typography.titleMedium,
                        )
                        Text(
                            stringResource(
                                when {
                                    pinned.isEmpty() -> R.string.lockscreen_switch_need_pin
                                    enabled -> R.string.lockscreen_switch_active
                                    else -> R.string.lockscreen_switch_inactive
                                }
                            ),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    Switch(
                        checked = enabled && pinned.isNotEmpty(),
                        enabled = pinned.isNotEmpty(),
                        onCheckedChange = { turnOn ->
                            if (turnOn) requestEnable() else store.disable()
                        },
                    )
                }

                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)

                // Health checklist
                DiagnosticRow(
                    ok = diagnostics.notificationsEnabled,
                    label = stringResource(
                        if (diagnostics.notificationsEnabled) R.string.lockscreen_check_permission_ok
                        else R.string.lockscreen_check_permission_missing
                    ),
                    actionLabel = if (!diagnostics.notificationsEnabled) stringResource(R.string.lockscreen_fix_action) else null,
                    onAction = {
                        if (Build.VERSION.SDK_INT >= 33 &&
                            context.checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED
                        ) {
                            notificationPermission.launch(Manifest.permission.POST_NOTIFICATIONS)
                        } else {
                            openNotificationSettings(channelOnly = false)
                        }
                    },
                )

                DiagnosticRow(
                    ok = diagnostics.channelEnabled,
                    label = stringResource(
                        if (diagnostics.channelEnabled) R.string.lockscreen_check_channel_ok
                        else R.string.lockscreen_check_channel_blocked
                    ),
                    actionLabel = if (!diagnostics.channelEnabled) stringResource(R.string.lockscreen_channel_settings) else null,
                    onAction = { openNotificationSettings(channelOnly = true) },
                )

                DiagnosticRow(
                    ok = pinned.isNotEmpty(),
                    label = stringResource(R.string.lockscreen_slots_count, pinned.size),
                    actionLabel = if (pinned.size < Favorites.MAX_LOCKSCREEN_PINS) stringResource(R.string.add_favorite) else null,
                    onAction = { openNewFavorite(preferPin = true) },
                )

                // Privacy + Pixel tip footer
                Surface(
                    color = MaterialTheme.colorScheme.surfaceContainerLow,
                    shape = MaterialTheme.shapes.medium,
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Column(
                        modifier = Modifier.padding(12.dp),
                        verticalArrangement = Arrangement.spacedBy(6.dp),
                    ) {
                        Text(
                            stringResource(R.string.lock_hint),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                        Row(
                            modifier = Modifier.fillMaxWidth(),
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                            verticalAlignment = Alignment.CenterVertically,
                        ) {
                            TextButton(
                                onClick = { showPixelTip = !showPixelTip },
                                contentPadding = PaddingValues(horizontal = 6.dp, vertical = 0.dp),
                            ) {
                                Text(stringResource(R.string.lockscreen_pixel_tip_title), style = MaterialTheme.typography.labelMedium)
                            }
                            Spacer(Modifier.weight(1f))
                            TextButton(
                                onClick = { openNotificationSettings(channelOnly = false) },
                                contentPadding = PaddingValues(horizontal = 6.dp, vertical = 0.dp),
                            ) {
                                Text(
                                    stringResource(R.string.android_notification_settings),
                                    style = MaterialTheme.typography.labelMedium,
                                    maxLines = 1,
                                    overflow = TextOverflow.Ellipsis,
                                )
                            }
                        }
                        if (showPixelTip) {
                            Text(
                                stringResource(R.string.lock_instructions),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurface,
                            )
                        }
                    }
                }
            }
        }

        // 3. One-tap starter templates
        val templates = remember(types) { store.starterTemplates(types) }
        Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
            SectionHeader(
                title = stringResource(R.string.lockscreen_templates_title),
                subtitle = stringResource(R.string.lockscreen_templates_subtitle),
                actionLabel = stringResource(R.string.lockscreen_custom_button),
                onAction = { openNewFavorite(template = null) },
            )
            Row(
                modifier = Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
            ) {
                for (template in templates) {
                    LifelineCard(
                        onClick = { openNewFavorite(template = template) },
                        shape = MaterialTheme.shapes.medium,
                    ) {
                        Row(
                            modifier = Modifier.padding(horizontal = 12.dp, vertical = 10.dp),
                            verticalAlignment = Alignment.CenterVertically,
                            horizontalArrangement = Arrangement.spacedBy(8.dp),
                        ) {
                            Icon(
                                painterResource(iconForEntryType(template.type.key)),
                                contentDescription = null,
                                tint = MaterialTheme.colorScheme.primary,
                                modifier = Modifier.size(18.dp),
                            )
                            Column {
                                Text(template.name, style = MaterialTheme.typography.labelLarge)
                                Text(
                                    template.previewSummary,
                                    style = MaterialTheme.typography.labelSmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                )
                            }
                        }
                    }
                }
            }
        }

        // 4. All saved favorites with quick pin toggle, reorder arrows, and edit
        Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
            SectionHeader(
                title = stringResource(R.string.favorites_list_title),
                subtitle = stringResource(R.string.favorites_list_subtitle),
                actionLabel = if (PhoneConnection(context).isPaired) stringResource(R.string.refresh_types) else null,
                onAction = if (PhoneConnection(context).isPaired && !loadingTypes) {
                    {
                        scope.launch {
                            loadingTypes = true
                            try {
                                withContext(Dispatchers.IO) { store.refreshTypes() }
                            } catch (e: CancellationException) {
                                throw e
                            } catch (_: Exception) {
                                onMessage(context.getString(R.string.types_unavailable))
                            } finally {
                                loadingTypes = false
                            }
                        }
                    }
                } else null,
            )

            items.forEachIndexed { index, favorite ->
                FavoriteManageRow(
                    favorite = favorite,
                    summary = remember(favorite) { favorite.summary(context) },
                    canPin = favorite.pinned || pinned.size < Favorites.MAX_LOCKSCREEN_PINS,
                    canMoveUp = index > 0,
                    canMoveDown = index < items.lastIndex,
                    onTogglePin = {
                        if (!store.togglePin(favorite.id)) {
                            onMessage(context.getString(R.string.lockscreen_slots_full))
                        }
                    },
                    onMoveUp = { store.move(favorite.id, -1) },
                    onMoveDown = { store.move(favorite.id, 1) },
                    onEdit = { openEditFavorite(favorite) },
                )
            }

            OutlinedButton(
                onClick = { openNewFavorite(template = null) },
                modifier = Modifier.fillMaxWidth(),
                shape = MaterialTheme.shapes.medium,
            ) {
                Icon(painterResource(R.drawable.ic_add), contentDescription = null, modifier = Modifier.size(18.dp))
                Spacer(Modifier.width(8.dp))
                Text(stringResource(R.string.add_favorite))
            }
        }

        // 5. Extra access: Quick Settings Tiles + Home/Lock Screen Widget
        LifelineCard(modifier = Modifier.fillMaxWidth()) {
            Column(
                modifier = Modifier.padding(16.dp),
                verticalArrangement = Arrangement.spacedBy(14.dp),
            ) {
                Column(verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text(stringResource(R.string.lockscreen_extras_title), style = MaterialTheme.typography.titleMedium)
                    Text(
                        stringResource(R.string.lockscreen_extras_subtitle),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }

                // Quick Settings Tiles section
                Column(verticalArrangement = Arrangement.spacedBy(8.dp)) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                    ) {
                        TintedIconBadge(R.drawable.ic_tile, size = 34.dp, iconSize = 17.dp)
                        Column(modifier = Modifier.weight(1f)) {
                            Text(stringResource(R.string.lockscreen_tiles_title), style = MaterialTheme.typography.titleSmall)
                            Text(
                                stringResource(R.string.lockscreen_tiles_body),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                            )
                        }
                    }

                    if (pinned.isNotEmpty()) {
                        Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                            pinned.forEachIndexed { slotIndex, favorite ->
                                Surface(
                                    color = MaterialTheme.colorScheme.surfaceContainerLow,
                                    shape = MaterialTheme.shapes.small,
                                    modifier = Modifier.fillMaxWidth(),
                                ) {
                                    Row(
                                        modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 8.dp),
                                        verticalAlignment = Alignment.CenterVertically,
                                        horizontalArrangement = Arrangement.spacedBy(10.dp),
                                    ) {
                                        Icon(
                                            painterResource(iconForEntryType(favorite.type.key)),
                                            contentDescription = null,
                                            tint = MaterialTheme.colorScheme.primary,
                                            modifier = Modifier.size(18.dp),
                                        )
                                        Text(
                                            favorite.name,
                                            style = MaterialTheme.typography.bodyMedium,
                                            fontWeight = FontWeight.Medium,
                                            modifier = Modifier.weight(1f),
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis,
                                        )
                                        FilledTonalButton(
                                            onClick = {
                                                LockScreenTiles.requestAddTile(context, slotIndex, favorite) { outcome ->
                                                    val message = when (outcome) {
                                                        TileAddOutcome.ADDED -> context.getString(R.string.lockscreen_tile_added)
                                                        TileAddOutcome.ALREADY_ADDED -> context.getString(R.string.lockscreen_tile_already_added)
                                                        TileAddOutcome.UNSUPPORTED -> context.getString(R.string.lockscreen_tile_fallback, favorite.name)
                                                        TileAddOutcome.DISMISSED -> null
                                                    }
                                                    if (message != null) onMessage(message)
                                                }
                                            },
                                            contentPadding = PaddingValues(horizontal = 12.dp, vertical = 4.dp),
                                        ) {
                                            Text(stringResource(R.string.lockscreen_tile_add), style = MaterialTheme.typography.labelMedium)
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                HorizontalDivider(color = MaterialTheme.colorScheme.outlineVariant)

                // Home & Lock Screen Widget section
                Row(
                    modifier = Modifier.fillMaxWidth(),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    TintedIconBadge(R.drawable.ic_widget, size = 34.dp, iconSize = 17.dp)
                    Column(modifier = Modifier.weight(1f)) {
                        Text(stringResource(R.string.lockscreen_widget_title), style = MaterialTheme.typography.titleSmall)
                        Text(
                            stringResource(R.string.lockscreen_widget_body),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                    OutlinedButton(
                        onClick = {
                            val requested = LockScreenWidget.requestPin(context)
                            onMessage(
                                context.getString(
                                    if (requested) R.string.lockscreen_widget_requested
                                    else R.string.lockscreen_widget_unsupported
                                )
                            )
                        },
                        contentPadding = PaddingValues(horizontal = 12.dp, vertical = 6.dp),
                    ) {
                        Text(stringResource(R.string.lockscreen_widget_pin), style = MaterialTheme.typography.labelMedium)
                    }
                }
            }
        }
    }

    if (showEditor) {
        val selected = items.find { it.id == editingId }
        val otherPins = items.count { it.pinned && it.id != selected?.id }
        FavoriteEditorDialog(
            existing = selected,
            template = if (selected == null) draftTemplate else null,
            preferPin = draftPrefersPin,
            types = types,
            otherPins = otherPins,
            onDismiss = { showEditor = false },
            onSave = { name, type, inputs, pin ->
                store.replace(selected?.id, name, type, inputs, pin)
                showEditor = false
                if (pin && !store.enabled) {
                    requestEnable()
                }
            },
            onRemove = {
                selected?.let { store.remove(it.id) }
                showEditor = false
            },
        )
    }
}

@Composable
private fun LockScreenPreviewCard(
    pinned: List<Favorite>,
    enabled: Boolean,
    onTapSlot: (Favorite?) -> Unit,
) {
    val now = remember { LocalDateTime.now() }
    val clockText = remember(now) { now.format(DateTimeFormatter.ofPattern("HH:mm")) }
    val dateText = remember(now) { now.format(DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)) }

    Box(
        modifier = Modifier
            .fillMaxWidth()
            .clip(MaterialTheme.shapes.extraLarge)
            .background(
                Brush.linearGradient(
                    listOf(Color(0xFF132A22), Color(0xFF1E3E33), Color(0xFF284B3C))
                )
            )
            .padding(18.dp),
    ) {
        Column(
            modifier = Modifier.fillMaxWidth(),
            horizontalAlignment = Alignment.CenterHorizontally,
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Row(
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(6.dp),
                ) {
                    Icon(
                        painterResource(R.drawable.ic_lock),
                        contentDescription = null,
                        tint = Color(0xFFD8E6C6),
                        modifier = Modifier.size(14.dp),
                    )
                    Text(
                        stringResource(R.string.lockscreen_preview_title),
                        style = MaterialTheme.typography.labelMedium,
                        color = Color(0xFFD8E6C6),
                    )
                }
                Surface(
                    color = if (enabled && pinned.isNotEmpty()) Color(0xFF3E7C4E) else Color.White.copy(alpha = 0.14f),
                    shape = CircleShape,
                ) {
                    Text(
                        stringResource(R.string.lockscreen_slots_count, pinned.size),
                        style = MaterialTheme.typography.labelSmall,
                        color = Color.White,
                        modifier = Modifier.padding(horizontal = 8.dp, vertical = 3.dp),
                    )
                }
            }

            Column(horizontalAlignment = Alignment.CenterHorizontally) {
                Text(
                    clockText,
                    fontSize = 36.sp,
                    lineHeight = 40.sp,
                    fontWeight = FontWeight.Light,
                    color = Color.White,
                    letterSpacing = (-1).sp,
                )
                Text(
                    dateText,
                    style = MaterialTheme.typography.bodySmall,
                    color = Color.White.copy(alpha = 0.72f),
                )
            }

            // Realistic silent notification preview card
            Surface(
                color = Color(0xFFFCFCF7).copy(alpha = if (enabled && pinned.isNotEmpty()) 0.96f else 0.85f),
                shape = RoundedCornerShape(20.dp),
                modifier = Modifier.fillMaxWidth(),
            ) {
                Column(
                    modifier = Modifier.padding(14.dp),
                    verticalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    Row(
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        Surface(
                            color = Color(0xFFD8E6C6),
                            shape = CircleShape,
                            modifier = Modifier.size(22.dp),
                        ) {
                            Box(contentAlignment = Alignment.Center) {
                                Icon(
                                    painterResource(R.drawable.ic_lifeline_mark),
                                    contentDescription = null,
                                    tint = Color(0xFF19392F),
                                    modifier = Modifier.size(13.dp),
                                )
                            }
                        }
                        Text(
                            stringResource(R.string.app_name) + " · " + stringResource(R.string.quick_channel),
                            style = MaterialTheme.typography.labelMedium,
                            color = Color(0xFF19392F),
                        )
                    }

                    Row(
                        modifier = Modifier.fillMaxWidth(),
                        horizontalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        for (slot in 0 until Favorites.MAX_LOCKSCREEN_PINS) {
                            val fav = pinned.getOrNull(slot)
                            if (fav != null) {
                                Surface(
                                    onClick = { onTapSlot(fav) },
                                    color = Color(0xFFD8E6C6),
                                    shape = RoundedCornerShape(12.dp),
                                    modifier = Modifier.weight(1f),
                                ) {
                                    Row(
                                        modifier = Modifier.padding(horizontal = 8.dp, vertical = 9.dp),
                                        verticalAlignment = Alignment.CenterVertically,
                                        horizontalArrangement = Arrangement.Center,
                                    ) {
                                        Icon(
                                            painterResource(iconForEntryType(fav.type.key)),
                                            contentDescription = null,
                                            tint = Color(0xFF173527),
                                            modifier = Modifier.size(14.dp),
                                        )
                                        Spacer(Modifier.width(4.dp))
                                        Text(
                                            fav.name,
                                            style = MaterialTheme.typography.labelMedium,
                                            color = Color(0xFF173527),
                                            maxLines = 1,
                                            overflow = TextOverflow.Ellipsis,
                                        )
                                    }
                                }
                            } else {
                                Surface(
                                    onClick = { onTapSlot(null) },
                                    color = Color(0xFFF0F2E8),
                                    shape = RoundedCornerShape(12.dp),
                                    border = BorderStroke(1.dp, Color(0xFFC5CEBA)),
                                    modifier = Modifier.weight(1f),
                                ) {
                                    Row(
                                        modifier = Modifier.padding(horizontal = 8.dp, vertical = 9.dp),
                                        verticalAlignment = Alignment.CenterVertically,
                                        horizontalArrangement = Arrangement.Center,
                                    ) {
                                        Icon(
                                            painterResource(R.drawable.ic_add),
                                            contentDescription = stringResource(R.string.lockscreen_preview_add_slot),
                                            tint = Color(0xFF5D6D62),
                                            modifier = Modifier.size(14.dp),
                                        )
                                    }
                                }
                            }
                        }
                    }

                    Text(
                        stringResource(
                            if (pinned.isEmpty()) R.string.lockscreen_preview_empty_hint
                            else R.string.lockscreen_preview_sub
                        ),
                        style = MaterialTheme.typography.labelSmall,
                        color = Color(0xFF5D6D62),
                    )
                }
            }
        }
    }
}

@Composable
private fun DiagnosticRow(
    ok: Boolean,
    label: String,
    actionLabel: String? = null,
    onAction: (() -> Unit)? = null,
) {
    val (bg, fg) = statusColors(if (ok) StatusTone.Positive else StatusTone.Warning)
    Row(
        modifier = Modifier.fillMaxWidth(),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(10.dp),
    ) {
        Surface(color = bg, shape = CircleShape, modifier = Modifier.size(22.dp)) {
            Box(contentAlignment = Alignment.Center) {
                Icon(
                    painterResource(if (ok) R.drawable.ic_check else R.drawable.ic_warning),
                    contentDescription = null,
                    tint = fg,
                    modifier = Modifier.size(13.dp),
                )
            }
        }
        Text(
            label,
            style = MaterialTheme.typography.bodySmall,
            color = MaterialTheme.colorScheme.onSurface,
            modifier = Modifier.weight(1f),
        )
        if (actionLabel != null && onAction != null) {
            TextButton(
                onClick = onAction,
                contentPadding = PaddingValues(horizontal = 8.dp, vertical = 2.dp),
            ) {
                Text(actionLabel, style = MaterialTheme.typography.labelMedium)
            }
        }
    }
}

@Composable
private fun FavoriteManageRow(
    favorite: Favorite,
    summary: String,
    canPin: Boolean,
    canMoveUp: Boolean,
    canMoveDown: Boolean,
    onTogglePin: () -> Unit,
    onMoveUp: () -> Unit,
    onMoveDown: () -> Unit,
    onEdit: () -> Unit,
) {
    LifelineCard(
        modifier = Modifier.fillMaxWidth(),
        borderColor = if (favorite.pinned) MaterialTheme.colorScheme.primary.copy(alpha = 0.35f)
            else MaterialTheme.colorScheme.outlineVariant,
        onClick = onEdit,
    ) {
        Row(
            modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 10.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            TintedIconBadge(
                iconRes = iconForEntryType(favorite.type.key),
                size = 38.dp,
                iconSize = 19.dp,
                containerColor = if (favorite.pinned) MaterialTheme.colorScheme.primaryContainer
                    else MaterialTheme.colorScheme.surfaceVariant,
                tint = if (favorite.pinned) MaterialTheme.colorScheme.onPrimaryContainer
                    else MaterialTheme.colorScheme.onSurfaceVariant,
            )
            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(
                    favorite.name,
                    style = MaterialTheme.typography.titleMedium,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
                Text(
                    summary,
                    style = MaterialTheme.typography.bodySmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                    maxLines = 1,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            // Pin / Unpin toggle button
            val pinBg = if (favorite.pinned) MaterialTheme.colorScheme.primary
                else MaterialTheme.colorScheme.surfaceVariant
            val pinTint = if (favorite.pinned) MaterialTheme.colorScheme.onPrimary
                else if (canPin) MaterialTheme.colorScheme.onSurfaceVariant
                else MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = 0.4f)
            Surface(
                onClick = onTogglePin,
                color = pinBg,
                shape = CircleShape,
                modifier = Modifier.size(34.dp),
            ) {
                Box(contentAlignment = Alignment.Center) {
                    Icon(
                        painterResource(R.drawable.ic_lock),
                        contentDescription = stringResource(
                            if (favorite.pinned) R.string.lockscreen_unpin_action else R.string.lockscreen_pin_action
                        ),
                        tint = pinTint,
                        modifier = Modifier.size(16.dp),
                    )
                }
            }
            if (canMoveUp || canMoveDown) {
                Column(horizontalAlignment = Alignment.CenterHorizontally) {
                    Icon(
                        painterResource(R.drawable.ic_arrow_up),
                        contentDescription = stringResource(R.string.lockscreen_move_up),
                        tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = if (canMoveUp) 0.9f else 0.25f),
                        modifier = Modifier
                            .size(22.dp)
                            .clip(CircleShape)
                            .clickable(enabled = canMoveUp, onClick = onMoveUp),
                    )
                    Icon(
                        painterResource(R.drawable.ic_arrow_down),
                        contentDescription = stringResource(R.string.lockscreen_move_down),
                        tint = MaterialTheme.colorScheme.onSurfaceVariant.copy(alpha = if (canMoveDown) 0.9f else 0.25f),
                        modifier = Modifier
                            .size(22.dp)
                            .clip(CircleShape)
                            .clickable(enabled = canMoveDown, onClick = onMoveDown),
                    )
                }
            }
        }
    }
}

@Composable
private fun FavoriteEditorDialog(
    existing: Favorite?,
    template: FavoriteTemplate?,
    preferPin: Boolean,
    types: List<FavoriteType>,
    otherPins: Int,
    onDismiss: () -> Unit,
    onSave: (String, FavoriteType, Map<String, String>, Boolean) -> Unit,
    onRemove: () -> Unit,
) {
    val initialTypeKey = existing?.type?.key ?: template?.type?.key ?: types.first().key
    var typeKey by rememberSaveable(existing?.id, template?.name) { mutableStateOf(initialTypeKey) }
    val type = existing?.type ?: types.find { it.key == typeKey } ?: types.first()
    var name by rememberSaveable(existing?.id, template?.name) {
        mutableStateOf(existing?.name ?: template?.name ?: "")
    }
    var pinned by rememberSaveable(existing?.id, template?.name, preferPin) {
        mutableStateOf(existing?.pinned ?: (preferPin && otherPins < Favorites.MAX_LOCKSCREEN_PINS))
    }
    val initial = remember(existing, template, type.key, type.version) {
        when {
            existing != null -> {
                val obj = JSONObject(existing.valuesJson)
                HashMap(obj.keys().asSequence().associateWith { obj.get(it).toString() })
            }
            template != null && template.type.key == type.key -> HashMap(template.inputs)
            else -> HashMap(type.defaultInputs())
        }
    }
    var inputs by rememberSaveable(existing?.id, template?.name, type.key, type.version) { mutableStateOf(initial) }
    val valid = name.trim().length in 1..50 && type.values(inputs) != null

    AlertDialog(
        onDismissRequest = onDismiss,
        title = {
            Row(
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                TintedIconBadge(iconForEntryType(type.key), size = 34.dp, iconSize = 18.dp)
                Text(
                    stringResource(if (existing == null) R.string.favorite_editor_new else R.string.favorite_editor_edit),
                    style = MaterialTheme.typography.titleLarge,
                )
            }
        },
        text = {
            Column(
                modifier = Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                if (existing == null) {
                    ChoiceDropdown(
                        label = stringResource(R.string.entry_type),
                        current = type.label,
                        options = types.map { it.key to it.label },
                        onSelect = { typeKey = it },
                    )
                } else {
                    StatusBadge(text = type.label, tone = StatusTone.Neutral)
                }

                OutlinedTextField(
                    value = name,
                    onValueChange = { name = it },
                    singleLine = true,
                    modifier = Modifier.fillMaxWidth(),
                    label = { Text(stringResource(R.string.favorite_name)) },
                )

                JournalFields(type, inputs) { key, value ->
                    inputs = HashMap(inputs).apply { put(key, value) }
                }

                Surface(
                    color = MaterialTheme.colorScheme.surfaceContainerLow,
                    shape = MaterialTheme.shapes.medium,
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Row(
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 8.dp),
                        verticalAlignment = Alignment.CenterVertically,
                        horizontalArrangement = Arrangement.SpaceBetween,
                    ) {
                        Column(modifier = Modifier.weight(1f)) {
                            Text(stringResource(R.string.pin_favorite), style = MaterialTheme.typography.titleSmall)
                            if (!pinned && otherPins >= Favorites.MAX_LOCKSCREEN_PINS) {
                                Text(
                                    stringResource(R.string.lockscreen_slots_full),
                                    style = MaterialTheme.typography.bodySmall,
                                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                                )
                            }
                        }
                        Switch(
                            checked = pinned,
                            enabled = pinned || otherPins < Favorites.MAX_LOCKSCREEN_PINS,
                            onCheckedChange = { pinned = it },
                        )
                    }
                }

                if (existing != null) {
                    TextButton(
                        onClick = onRemove,
                        colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.error),
                    ) {
                        Icon(painterResource(R.drawable.ic_delete), contentDescription = null, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(6.dp))
                        Text(stringResource(R.string.remove_favorite))
                    }
                }
            }
        },
        confirmButton = {
            Button(
                enabled = valid,
                onClick = { onSave(name, type, inputs, pinned) },
            ) {
                Text(stringResource(R.string.save_favorite))
            }
        },
        dismissButton = {
            TextButton(onClick = onDismiss) {
                Text(stringResource(R.string.cancel))
            }
        },
    )
}

@OptIn(ExperimentalLayoutApi::class)
@Composable
internal fun JournalFields(type: FavoriteType, inputs: Map<String, String>, onChange: (String, String) -> Unit) {
    val blank = stringResource(R.string.no_value)
    Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
        for (field in type.fields.filter { it.repeatable }) {
            val value = inputs[field.key].orEmpty()
            val label = listOfNotNull(field.label, field.unit).joinToString(" · ") + if (field.required) " *" else ""
            val update: (String) -> Unit = { onChange(field.key, it) }
            when (field.kind) {
                "scale" -> {
                    val min = field.min?.toInt()
                    val max = field.max?.toInt()
                    if (min != null && max != null && max - min in 1..6) {
                        Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                            Text(label, style = MaterialTheme.typography.labelLarge)
                            Row(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.spacedBy(6.dp),
                            ) {
                                for (score in min..max) {
                                    val token = score.toString()
                                    val selected = value == token || value.toDoubleOrNull()?.toInt() == score
                                    FilterChip(
                                        selected = selected,
                                        onClick = { update(token) },
                                        label = { Text(token) },
                                    )
                                }
                            }
                        }
                    } else {
                        NumericOrTextField(field, label, value, update)
                    }
                }
                "choice", "bool" -> {
                    val options = if (field.kind == "choice") field.options.orEmpty().map { it to it }
                        else listOf("true" to stringResource(R.string.yes), "false" to stringResource(R.string.no))
                    if (options.size <= 3 && field.required) {
                        Column(verticalArrangement = Arrangement.spacedBy(6.dp)) {
                            Text(label, style = MaterialTheme.typography.labelLarge)
                            FlowRow(
                                modifier = Modifier.fillMaxWidth(),
                                horizontalArrangement = Arrangement.spacedBy(6.dp),
                                verticalArrangement = Arrangement.spacedBy(2.dp),
                            ) {
                                for ((optionValue, optionLabel) in options) {
                                    FilterChip(
                                        selected = value == optionValue,
                                        onClick = { update(optionValue) },
                                        label = { Text(optionLabel) },
                                    )
                                }
                            }
                        }
                    } else {
                        ChoiceDropdown(
                            label = label,
                            current = options.find { it.first == value }?.second ?: blank,
                            options = if (field.required) options else listOf("" to blank) + options,
                            onSelect = update,
                        )
                    }
                }
                else -> NumericOrTextField(field, label, value, update)
            }
        }
    }
}

@Composable
private fun NumericOrTextField(
    field: FavoriteField,
    label: String,
    value: String,
    onChange: (String) -> Unit,
) {
    val range = listOfNotNull(field.min?.toString(), field.max?.toString()).joinToString(" – ")
    val keyboard = when (field.kind) {
        "number" -> KeyboardOptions(keyboardType = KeyboardType.Decimal)
        "scale" -> KeyboardOptions(keyboardType = KeyboardType.Number)
        else -> KeyboardOptions.Default
    }
    OutlinedTextField(
        value = value,
        onValueChange = onChange,
        singleLine = field.kind != "text",
        modifier = Modifier.fillMaxWidth(),
        keyboardOptions = keyboard,
        label = { Text(label) },
        supportingText = if (range.isEmpty()) null else { { Text(range) } },
    )
}

@Composable
internal fun ChoiceDropdown(
    label: String,
    current: String,
    options: List<Pair<String, String>>,
    onSelect: (String) -> Unit,
) {
    var expanded by remember { mutableStateOf(false) }
    Box(modifier = Modifier.fillMaxWidth()) {
        OutlinedButton(
            onClick = { expanded = true },
            modifier = Modifier.fillMaxWidth(),
            shape = MaterialTheme.shapes.small,
            contentPadding = PaddingValues(horizontal = 14.dp, vertical = 12.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically,
            ) {
                Column(modifier = Modifier.weight(1f)) {
                    Text(label, style = MaterialTheme.typography.labelSmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
                    Text(current, style = MaterialTheme.typography.bodyMedium, color = MaterialTheme.colorScheme.onSurface)
                }
                Icon(
                    painterResource(R.drawable.ic_arrow_down),
                    contentDescription = null,
                    modifier = Modifier.size(18.dp),
                )
            }
        }
        DropdownMenu(expanded = expanded, onDismissRequest = { expanded = false }) {
            for ((value, text) in options) {
                DropdownMenuItem(
                    text = { Text(text) },
                    onClick = { onSelect(value); expanded = false },
                )
            }
        }
    }
}
