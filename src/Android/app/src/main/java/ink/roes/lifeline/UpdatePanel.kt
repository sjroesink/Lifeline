package ink.roes.lifeline

import android.content.ActivityNotFoundException
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.layout.*
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleEventObserver
import androidx.lifecycle.compose.LocalLifecycleOwner
import java.io.File
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

internal class AppUpdateController(
    val installedName: String,
    val installedCode: Long,
    initialAutoCheck: Boolean,
    initialLastChecked: Long,
    initialLatest: ReleaseUpdate?,
    initialDismissedCode: Long,
) {
    var autoCheck by mutableStateOf(initialAutoCheck)
    var lastCheckedAt by mutableLongStateOf(initialLastChecked)
    var latestRelease by mutableStateOf(initialLatest)
    var dismissedCode by mutableLongStateOf(initialDismissedCode)
    var checking by mutableStateOf(false)
    var downloading by mutableStateOf(false)
    var verifying by mutableStateOf(false)
    var progress by mutableFloatStateOf(0f)
    var errorRes by mutableIntStateOf(0)
    var pendingInstallFile by mutableStateOf<File?>(null)
    var awaitingInstallPermission by mutableStateOf(false)

    val availableUpdate: ReleaseUpdate?
        get() = latestRelease?.takeIf { it.versionCode > installedCode }

    val showHomeBanner: Boolean
        get() = availableUpdate?.let { it.versionCode > dismissedCode } == true
}

@Composable
internal fun rememberAppUpdateController(onMessage: (String) -> Unit): AppUpdateController {
    val context = LocalContext.current
    val app = context.applicationContext
    val (installedName, installedCode) = remember(app) { AppUpdater.installedVersion(app) }
    val controller = remember(app) {
        AppUpdateController(
            installedName = installedName,
            installedCode = installedCode,
            initialAutoCheck = AppUpdater.autoCheckEnabled(app),
            initialLastChecked = AppUpdater.lastCheckedAt(app),
            initialLatest = AppUpdater.cachedUpdate(app),
            initialDismissedCode = AppUpdater.dismissedVersionCode(app),
        )
    }
    val owner = LocalLifecycleOwner.current

    // Resume installation automatically once the user grants "Install unknown apps" and returns.
    DisposableEffect(owner, controller) {
        val observer = LifecycleEventObserver { _, event ->
            if (event == Lifecycle.Event.ON_RESUME && controller.awaitingInstallPermission) {
                val apk = controller.pendingInstallFile
                if (apk != null && apk.isFile && AppUpdater.canInstallPackages(app)) {
                    controller.awaitingInstallPermission = false
                    AppUpdater.launchInstaller(app, apk)
                }
            }
        }
        owner.lifecycle.addObserver(observer)
        onDispose { owner.lifecycle.removeObserver(observer) }
    }

    // Automatic background check (throttled to at most once per 12 hours).
    LaunchedEffect(controller) {
        if (AppUpdater.shouldAutoCheck(app)) {
            controller.checking = true
            try {
                val latest = withContext(Dispatchers.IO) { AppUpdater.checkForUpdate(app) }
                controller.latestRelease = latest
                controller.lastCheckedAt = AppUpdater.lastCheckedAt(app)
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                // Stay silent on background check failures when offline.
            } finally {
                controller.checking = false
            }
        }
    }

    return controller
}

@Composable
internal fun UpdateAvailableBanner(
    controller: AppUpdateController,
    onOpenSettings: () -> Unit,
) {
    val context = LocalContext.current
    val update = controller.availableUpdate ?: return
    if (!controller.showHomeBanner) return
    val (bg, fg) = statusColors(StatusTone.Warning)

    LifelineCard(
        modifier = Modifier.fillMaxWidth(),
        containerColor = bg,
        borderColor = fg.copy(alpha = 0.25f),
    ) {
        Row(
            modifier = Modifier.fillMaxWidth().padding(horizontal = 14.dp, vertical = 12.dp),
            verticalAlignment = Alignment.CenterVertically,
            horizontalArrangement = Arrangement.spacedBy(10.dp),
        ) {
            Icon(painterResource(R.drawable.ic_download), contentDescription = null, tint = fg, modifier = Modifier.size(20.dp))
            Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                Text(
                    stringResource(R.string.update_banner_title, update.versionName),
                    style = MaterialTheme.typography.titleSmall,
                    color = fg,
                )
                Text(
                    stringResource(R.string.update_banner_body),
                    style = MaterialTheme.typography.bodySmall,
                    color = fg.copy(alpha = 0.85f),
                    maxLines = 2,
                    overflow = TextOverflow.Ellipsis,
                )
            }
            TextButton(
                onClick = {
                    AppUpdater.dismissBanner(context, update.versionCode)
                    controller.dismissedCode = update.versionCode
                },
                contentPadding = PaddingValues(horizontal = 6.dp, vertical = 2.dp),
            ) {
                Text(stringResource(R.string.update_action_later), color = fg, style = MaterialTheme.typography.labelMedium)
            }
            FilledTonalButton(
                onClick = onOpenSettings,
                contentPadding = PaddingValues(horizontal = 12.dp, vertical = 4.dp),
            ) {
                Text(stringResource(R.string.update_action_now), style = MaterialTheme.typography.labelMedium)
            }
        }
    }
}

@Composable
internal fun AppUpdateCard(
    controller: AppUpdateController,
    onMessage: (String) -> Unit,
) {
    val context = LocalContext.current
    val app = context.applicationContext
    val scope = rememberCoroutineScope()
    val available = controller.availableUpdate
    val timeFormatter = remember {
        DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT).withZone(ZoneId.systemDefault())
    }

    fun checkNow() {
        if (controller.checking || controller.downloading) return
        controller.checking = true
        controller.errorRes = 0
        scope.launch {
            try {
                val latest = withContext(Dispatchers.IO) { AppUpdater.checkForUpdate(app) }
                controller.latestRelease = latest
                controller.lastCheckedAt = AppUpdater.lastCheckedAt(app)
                if (latest == null || latest.versionCode <= controller.installedCode) {
                    onMessage(context.getString(R.string.update_up_to_date_msg, controller.installedName))
                }
            } catch (e: CancellationException) {
                throw e
            } catch (_: Exception) {
                controller.errorRes = R.string.update_check_failed
            } finally {
                controller.checking = false
            }
        }
    }

    fun startInstall(apkFile: File) {
        controller.pendingInstallFile = apkFile
        if (AppUpdater.canInstallPackages(app)) {
            controller.awaitingInstallPermission = false
            if (!AppUpdater.launchInstaller(app, apkFile)) {
                controller.errorRes = R.string.update_error_network
            }
        } else {
            controller.awaitingInstallPermission = true
        }
    }

    fun downloadAndInstall(update: ReleaseUpdate) {
        if (controller.downloading) return
        val existing = AppUpdater.cachedVerifiedApk(app, update)
        if (existing != null) {
            startInstall(existing)
            return
        }
        controller.downloading = true
        controller.verifying = false
        controller.progress = 0f
        controller.errorRes = 0
        scope.launch {
            try {
                val result = withContext(Dispatchers.IO) {
                    AppUpdater.downloadAndVerify(app, update) { ratio ->
                        controller.progress = ratio
                        if (ratio >= 1f) controller.verifying = true
                    }
                }
                when (result) {
                    is UpdateVerificationResult.Verified -> startInstall(result.file)
                    is UpdateVerificationResult.Failed -> {
                        controller.errorRes = when (result.reason) {
                            UpdateFailureReason.NETWORK -> R.string.update_error_network
                            UpdateFailureReason.CHECKSUM_MISMATCH -> R.string.update_error_checksum
                            UpdateFailureReason.SIGNATURE_MISMATCH -> R.string.update_error_signature
                            UpdateFailureReason.PACKAGE_MISMATCH -> R.string.update_error_package
                        }
                    }
                }
            } catch (e: CancellationException) {
                throw e
            } finally {
                controller.downloading = false
                controller.verifying = false
            }
        }
    }

    LifelineCard(modifier = Modifier.fillMaxWidth()) {
        Column(
            modifier = Modifier.padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp),
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(10.dp),
            ) {
                Row(
                    modifier = Modifier.weight(1f),
                    verticalAlignment = Alignment.CenterVertically,
                    horizontalArrangement = Arrangement.spacedBy(10.dp),
                ) {
                    TintedIconBadge(R.drawable.ic_download, size = 38.dp, iconSize = 19.dp)
                    Column {
                        Text(stringResource(R.string.update_section_title), style = MaterialTheme.typography.titleMedium)
                        Text(
                            stringResource(R.string.settings_version, controller.installedName),
                            style = MaterialTheme.typography.bodySmall,
                            color = MaterialTheme.colorScheme.onSurfaceVariant,
                        )
                    }
                }
                StatusBadge(
                    text = if (available != null) stringResource(R.string.update_badge_available, available.versionName)
                        else stringResource(R.string.update_badge_current),
                    tone = if (available != null) StatusTone.Warning else StatusTone.Positive,
                )
            }

            // Auto-check toggle
            Row(
                modifier = Modifier.fillMaxWidth(),
                verticalAlignment = Alignment.CenterVertically,
                horizontalArrangement = Arrangement.spacedBy(12.dp),
            ) {
                Column(modifier = Modifier.weight(1f), verticalArrangement = Arrangement.spacedBy(2.dp)) {
                    Text(stringResource(R.string.update_auto_check), style = MaterialTheme.typography.titleSmall)
                    Text(
                        stringResource(R.string.update_auto_check_hint),
                        style = MaterialTheme.typography.bodySmall,
                        color = MaterialTheme.colorScheme.onSurfaceVariant,
                    )
                }
                Switch(
                    checked = controller.autoCheck,
                    onCheckedChange = { enabled ->
                        controller.autoCheck = enabled
                        AppUpdater.setAutoCheckEnabled(app, enabled)
                    },
                )
            }

            if (controller.lastCheckedAt > 0L) {
                Text(
                    stringResource(
                        R.string.update_last_checked,
                        timeFormatter.format(Instant.ofEpochMilli(controller.lastCheckedAt)),
                    ),
                    style = MaterialTheme.typography.labelSmall,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }

            if (available != null) {
                Surface(
                    color = MaterialTheme.colorScheme.surfaceContainerLow,
                    shape = MaterialTheme.shapes.medium,
                    modifier = Modifier.fillMaxWidth(),
                ) {
                    Column(
                        modifier = Modifier.padding(12.dp),
                        verticalArrangement = Arrangement.spacedBy(8.dp),
                    ) {
                        val sizeMb = available.sizeBytes / (1024.0 * 1024.0)
                        Text(
                            if (available.sizeBytes > 0L) stringResource(R.string.update_size_mb, available.versionName, sizeMb)
                            else stringResource(R.string.update_banner_title, available.versionName),
                            style = MaterialTheme.typography.titleSmall,
                        )
                        if (available.notes.isNotBlank()) {
                            Text(
                                available.notes.take(280),
                                style = MaterialTheme.typography.bodySmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                                maxLines = 5,
                                overflow = TextOverflow.Ellipsis,
                            )
                        }
                        if (controller.downloading) {
                            LinearProgressIndicator(
                                progress = { controller.progress },
                                modifier = Modifier.fillMaxWidth(),
                            )
                            Text(
                                if (controller.verifying) stringResource(R.string.update_verifying)
                                else stringResource(R.string.update_downloading, (controller.progress * 100).toInt()),
                                style = MaterialTheme.typography.labelSmall,
                                color = MaterialTheme.colorScheme.onSurfaceVariant,
                            )
                        } else {
                            Button(
                                onClick = { downloadAndInstall(available) },
                                modifier = Modifier.fillMaxWidth(),
                                shape = MaterialTheme.shapes.medium,
                            ) {
                                Icon(painterResource(R.drawable.ic_download), contentDescription = null, modifier = Modifier.size(18.dp))
                                Spacer(Modifier.width(8.dp))
                                Text(stringResource(R.string.update_download_install))
                            }
                        }
                    }
                }
            }

            if (controller.errorRes != 0) {
                val (bg, fg) = statusColors(StatusTone.Danger)
                Surface(color = bg, shape = MaterialTheme.shapes.small, modifier = Modifier.fillMaxWidth()) {
                    Text(
                        stringResource(controller.errorRes),
                        style = MaterialTheme.typography.bodySmall,
                        color = fg,
                        modifier = Modifier.padding(10.dp),
                    )
                }
            }

            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.spacedBy(8.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                OutlinedButton(
                    enabled = !controller.checking && !controller.downloading,
                    onClick = ::checkNow,
                    modifier = Modifier.weight(1f),
                    shape = MaterialTheme.shapes.medium,
                ) {
                    if (controller.checking) {
                        CircularProgressIndicator(modifier = Modifier.size(16.dp), strokeWidth = 2.dp)
                        Spacer(Modifier.width(8.dp))
                        Text(stringResource(R.string.update_checking))
                    } else {
                        Icon(painterResource(R.drawable.ic_sync), contentDescription = null, modifier = Modifier.size(16.dp))
                        Spacer(Modifier.width(6.dp))
                        Text(stringResource(R.string.update_check_now))
                    }
                }
                TextButton(
                    onClick = {
                        val url = available?.releaseUrl ?: AppUpdater.RELEASES_PAGE
                        try {
                            context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)))
                        } catch (_: ActivityNotFoundException) {
                            onMessage(context.getString(R.string.map_browser_missing))
                        }
                    },
                ) {
                    Text(stringResource(R.string.update_view_github))
                }
            }
        }
    }

    if (controller.awaitingInstallPermission) {
        AlertDialog(
            onDismissRequest = { controller.awaitingInstallPermission = false },
            title = { Text(stringResource(R.string.update_allow_install_title)) },
            text = { Text(stringResource(R.string.update_allow_install_body)) },
            confirmButton = {
                Button(onClick = {
                    runCatching { context.startActivity(AppUpdater.installPermissionIntent(app)) }
                }) {
                    Text(stringResource(R.string.update_allow_install_action))
                }
            },
            dismissButton = {
                TextButton(onClick = { controller.awaitingInstallPermission = false }) {
                    Text(stringResource(R.string.cancel))
                }
            },
        )
    }
}
