package ink.roes.lifeline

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
                        Text(stringResource(R.string.pending_entries, count))
                        if (rejected > 0) Text(stringResource(R.string.rejected_entries, rejected))
                        if (recent.isNotEmpty()) Text(stringResource(R.string.recent_entries),
                            style = MaterialTheme.typography.titleMedium)
                        val types = remember(recent) { Favorites(this@JournalActivity).types().associateBy { it.key } }
                        for (entry in recent) {
                            val local = Instant.parse(entry.observedAt).atZone(ZoneId.of(entry.zone))
                            val at = DateTimeFormatter.ofLocalizedDateTime(FormatStyle.SHORT).format(local)
                            val state = stringResource(when (entry.syncState) {
                                "sent" -> R.string.entry_sent
                                "rejected" -> R.string.entry_rejected
                                else -> R.string.entry_pending
                            })
                            val type = types[entry.type]?.takeIf { it.version == entry.typeVersion }
                            val values = org.json.JSONObject(entry.valuesJson)
                            val detail = values.keys().asSequence().joinToString(" · ") { key ->
                                val field = type?.fields?.find { it.key == key }
                                listOfNotNull(field?.label ?: key, values.get(key).toString(), field?.unit).joinToString(" ")
                            }
                            Text(listOf(at, type?.label ?: entry.type, detail, state).filter { it.isNotBlank() }.joinToString(" · "))
                        }
                        PhonePanel()
                    }
                }
            }
        }
    }
}
