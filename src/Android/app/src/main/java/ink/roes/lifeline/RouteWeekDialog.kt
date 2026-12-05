package ink.roes.lifeline

import android.database.SQLException
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

@Composable
internal fun RouteWeekDialog(history: RouteHistory, dismiss: () -> Unit, openDay: (LocalDate) -> Unit) {
    val context = LocalContext.current
    val zone = ZoneId.systemDefault()
    var refresh by remember { mutableIntStateOf(0) }
    var report by remember(zone, refresh) { mutableStateOf<List<RouteWeekDay>?>(null) }
    var battery by remember(refresh) { mutableStateOf<RouteBattery?>(null) }
    var failed by remember(zone, refresh) { mutableStateOf(false) }
    val formattedDay = remember { DateTimeFormatter.ofLocalizedDate(FormatStyle.FULL) }

    LaunchedEffect(history, zone, refresh) {
        battery = context.routeBattery()
        try {
            withContext(Dispatchers.IO) { RouteService.recover(context) }
            report = history.routeWeek(Instant.now(), zone)
        } catch (_: SQLException) {
            failed = true
        }
    }

    AlertDialog(
        onDismissRequest = dismiss,
        title = { Text(stringResource(R.string.route_week_title)) },
        text = {
            Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(12.dp)) {
                Text(stringResource(R.string.route_week_description))
                battery?.percent?.let { percent ->
                    Text(stringResource(if (battery?.charging == true) R.string.route_week_battery_charging
                        else R.string.route_week_battery, percent), style = MaterialTheme.typography.bodyMedium)
                }
                if (failed) Text(stringResource(R.string.route_week_failed))
                else if (report == null) LinearProgressIndicator(Modifier.fillMaxWidth())
                for (day in report.orEmpty()) {
                    HorizontalDivider()
                    Column(verticalArrangement = Arrangement.spacedBy(4.dp)) {
                        Text(day.day.format(formattedDay), style = MaterialTheme.typography.titleSmall)
                        Text(stringResource(R.string.route_week_recording, locationElapsed(day.recordingMs)))
                        if (day.points.points == 0) Text(stringResource(R.string.route_week_no_points))
                        else {
                            Text(stringResource(R.string.route_week_points, day.points.points, day.points.precise))
                            Text(stringResource(R.string.route_week_gaps, day.points.resumed))
                            TextButton(onClick = { openDay(day.day) }) { Text(stringResource(R.string.route_week_open_day)) }
                        }
                        if (day.erased) Text(stringResource(R.string.server_location_calendar_erased))
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = dismiss) { Text(stringResource(R.string.map_done)) } },
        dismissButton = {
            TextButton(onClick = { refresh++ }, enabled = report != null || failed) {
                Text(stringResource(R.string.server_location_reload))
            }
        },
    )
}
