package ink.roes.lifeline

import android.Manifest
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.compose.setContent
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.launch

class JournalActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val queue = JournalDatabase.open(this).queue()
        JournalUpload.schedule(this)
        setContent {
            MaterialTheme {
                val count by remember { queue.count() }.collectAsState(initial = 0)
                val latest by remember { queue.latest() }.collectAsState(initial = null)
                val rejected by remember { queue.rejectedCount() }.collectAsState(initial = 0)
                val scope = rememberCoroutineScope()
                var notice by remember { mutableIntStateOf(0) }
                fun enableShortcut() {
                    notice = if (QuickCoffee.show(this)) 0 else R.string.notification_disabled
                }
                val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { allowed ->
                    if (allowed) enableShortcut() else notice = R.string.notification_disabled
                }

                Surface(modifier = Modifier.fillMaxSize()) {
                    Column(modifier = Modifier.safeDrawingPadding().verticalScroll(rememberScrollState()).padding(24.dp),
                        verticalArrangement = Arrangement.spacedBy(12.dp)) {
                        Text(stringResource(R.string.today), style = MaterialTheme.typography.headlineMedium)
                        Button(onClick = {
                            val entry = PendingEntry.coffee(this@JournalActivity)
                            scope.launch {
                                try {
                                    queue.insert(entry)
                                    notice = R.string.saved
                                    JournalUpload.schedule(this@JournalActivity)
                                } catch (_: android.database.SQLException) {
                                    notice = R.string.save_failed
                                }
                            }
                        }) { Text(stringResource(R.string.record_coffee)) }
                        Text(stringResource(R.string.pending_coffees, count))
                        if (rejected > 0) Text(stringResource(R.string.rejected_entries, rejected))
                        latest?.let { entry ->
                            val local = Instant.parse(entry.observedAt).atZone(ZoneId.of(entry.zone))
                            Text(stringResource(R.string.last_entry,
                                DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT).format(local)))
                        }
                        OutlinedButton(onClick = {
                            if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                                != PackageManager.PERMISSION_GRANTED) permission.launch(Manifest.permission.POST_NOTIFICATIONS)
                            else enableShortcut()
                        }) { Text(stringResource(R.string.enable_shortcut)) }
                        OutlinedButton(onClick = { QuickCoffee.hide(this@JournalActivity); notice = 0 }) {
                            Text(stringResource(R.string.disable_shortcut))
                        }
                        if (notice != 0) Text(stringResource(notice))
                        PhonePanel()
                    }
                }
            }
        }
    }
}
