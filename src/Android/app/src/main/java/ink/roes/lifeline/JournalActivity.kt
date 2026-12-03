package ink.roes.lifeline

import android.content.Intent
import android.os.Bundle
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.collectAsState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.launch
import kotlinx.serialization.json.Json

class JournalActivity : ComponentActivity() {
    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        val queue = JournalDatabase.open(this).queue()
        JournalUpload.schedule(this)
        RouteUpload.schedule(this)
        ScreenUpload.schedule(this)
        QuickActions.refresh(this)
        setContent {
            MaterialTheme {
                val count by remember { queue.count() }.collectAsState(initial = 0)
                val recent by remember { queue.recent() }.collectAsState(initial = emptyList())
                val rejected by remember { queue.rejectedCount() }.collectAsState(initial = 0)
                val scope = rememberCoroutineScope()
                var notice by remember { mutableIntStateOf(0) }

                Surface(modifier = Modifier.fillMaxSize()) {
                    Column(modifier = Modifier.safeDrawingPadding().verticalScroll(rememberScrollState()).padding(24.dp),
                        verticalArrangement = Arrangement.spacedBy(12.dp)) {
                        Text(stringResource(R.string.today), style = MaterialTheme.typography.headlineMedium)
                        FavoritePanel { entry ->
                            scope.launch {
                                try {
                                    queue.insert(entry)
                                    notice = R.string.saved
                                    JournalUpload.schedule(this@JournalActivity)
                                } catch (_: android.database.SQLException) {
                                    notice = R.string.save_failed
                                }
                            }
                        }
                        if (notice != 0) Text(stringResource(notice))
                        OutlinedButton(onClick = {
                            startActivity(Intent(this@JournalActivity, CheckInActivity::class.java))
                        }) { Text(stringResource(R.string.checkin_day)) }
                        RoutePanel()
                        ScreenPanel()
                        Text(stringResource(R.string.pending_entries, count))
                        if (rejected > 0) Text(stringResource(R.string.rejected_entries, rejected))
                        if (recent.isNotEmpty()) Text(stringResource(R.string.recent_entries),
                            style = MaterialTheme.typography.titleMedium)
                        val types = remember(recent) {
                            val store = Favorites(this@JournalActivity)
                            (store.types() + store.list().map { it.type }).associateBy { it.key to it.version }
                        }
                        for (entry in recent) key(entry.id) {
                            val type = remember(entry.schemaJson, types) {
                                entry.schemaJson?.let { Json.decodeFromString<FavoriteType>(it) }
                                    ?: types[entry.type to entry.typeVersion]
                            }
                            RecentEntry(entry, type) { at, values ->
                                scope.launch {
                                    try {
                                        val updated = queue.correct(entry.id, entry.serverVersion, at, values)
                                        notice = if (updated == 1) R.string.saved else R.string.correction_stale
                                        if (updated == 1) JournalUpload.schedule(this@JournalActivity)
                                    } catch (_: android.database.SQLException) {
                                        notice = R.string.save_failed
                                    }
                                }
                            }
                        }
                        PhonePanel()
                    }
                }
            }
        }
    }
}
