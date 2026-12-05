package ink.roes.lifeline

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.repeatOnLifecycle
import java.time.DayOfWeek
import java.time.LocalDate
import java.time.format.DateTimeFormatter
import java.time.format.FormatStyle
import java.time.format.TextStyle
import java.util.Locale
import kotlinx.coroutines.awaitCancellation

internal val firstLocationMonth: LocalDate = LocalDate.of(1970, 1, 1)
internal val lastLocationMonth: LocalDate = LocalDate.of(9998, 12, 1)
private val googleMark = Color(0xFF7051A9)
private val phoneMark = Color(0xFF176451)
private val erasedMark = Color(0xFFB2431D)
private val manualMark = Color(0xFF8A671B)

@Composable
internal fun ServerLocationCalendar(
    phone: PhoneConnection, day: LocalDate, lifecycle: Lifecycle,
    previousRecordedDay: LocalDate?, nextRecordedDay: LocalDate?,
    onDay: (LocalDate) -> Unit, onDismiss: () -> Unit, onAccessLost: (ServerLocationState<Nothing>) -> Unit,
) {
    var month by remember { mutableStateOf(day.withDayOfMonth(1).coerceIn(firstLocationMonth, lastLocationMonth)) }
    var reload by remember { mutableIntStateOf(0) }
    var coverage by remember(month, reload) { mutableStateOf<ServerLocationState<List<LocationCalendarDay>>>(ServerLocationState.Loading) }
    LaunchedEffect(month, reload, lifecycle) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.STARTED) {
            try {
                val data = loadServerLocationMonth(phone, month)
                coverage = data
                when (data) {
                    ServerLocationState.Forbidden -> onAccessLost(ServerLocationState.Forbidden)
                    ServerLocationState.Unpaired -> onAccessLost(ServerLocationState.Unpaired)
                    else -> awaitCancellation()
                }
            } finally {
                coverage = ServerLocationState.Loading
            }
        }
    }

    LocationCalendarDialog(day, month, (coverage as? ServerLocationState.Data)?.report,
        previousRecordedDay, nextRecordedDay, onMonth = { month = it }, onDay = onDay, onDismiss = onDismiss) {
        when (coverage) {
            ServerLocationState.Loading -> LinearProgressIndicator(Modifier.fillMaxWidth())
            is ServerLocationState.Data -> Unit
            else -> TextButton(onClick = { reload++ }) {
                Text(stringResource(R.string.server_location_calendar_failed))
            }
        }
    }
}

@Composable
internal fun LocationCalendarDialog(
    day: LocalDate, month: LocalDate, report: List<LocationCalendarDay>?,
    previousRecordedDay: LocalDate?, nextRecordedDay: LocalDate?,
    onMonth: (LocalDate) -> Unit, onDay: (LocalDate) -> Unit, onDismiss: () -> Unit,
    local: Boolean = false, footer: @Composable () -> Unit,
) {
    val locale = Locale.getDefault()
    val dayFormat = DateTimeFormatter.ofLocalizedDate(FormatStyle.FULL)
    val heading = month.format(DateTimeFormatter.ofPattern("LLLL yyyy", locale))
    val google = stringResource(R.string.server_location_google)
    val phoneLabel = stringResource(R.string.server_location_calendar_phone)
    val erased = stringResource(R.string.server_location_calendar_erased)
    val manual = stringResource(R.string.server_location_manual_location)
    val empty = stringResource(R.string.server_location_calendar_empty)

    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(if (local) R.string.route_local_calendar else R.string.server_location_calendar)) },
        text = {
            Column(Modifier.fillMaxWidth().verticalScroll(rememberScrollState()),
                verticalArrangement = Arrangement.spacedBy(4.dp)) {
                val destinationFormat = DateTimeFormatter.ofLocalizedDate(FormatStyle.MEDIUM)
                if (previousRecordedDay != null) OutlinedButton(onClick = { onDay(previousRecordedDay) }) {
                    Text(stringResource(R.string.server_location_previous_recorded_day, previousRecordedDay.format(destinationFormat)))
                }
                if (nextRecordedDay != null) OutlinedButton(onClick = { onDay(nextRecordedDay) }) {
                    Text(stringResource(R.string.server_location_next_recorded_day, nextRecordedDay.format(destinationFormat)))
                }
                Row(Modifier.fillMaxWidth(), verticalAlignment = Alignment.CenterVertically) {
                    IconButton(onClick = { onMonth(month.minusMonths(1)) }, enabled = month > firstLocationMonth) {
                        Icon(painterResource(R.drawable.ic_chevron_left),
                            contentDescription = stringResource(R.string.server_location_calendar_previous))
                    }
                    Text(heading, Modifier.weight(1f), textAlign = TextAlign.Center)
                    IconButton(onClick = { onMonth(month.plusMonths(1)) }, enabled = month < lastLocationMonth) {
                        Icon(painterResource(R.drawable.ic_chevron_right),
                            contentDescription = stringResource(R.string.server_location_calendar_next))
                    }
                }
                Row(Modifier.fillMaxWidth()) {
                    for (weekday in DayOfWeek.values())
                        Text(weekday.getDisplayName(TextStyle.SHORT, locale), Modifier.weight(1f),
                            textAlign = TextAlign.Center, style = MaterialTheme.typography.labelSmall)
                }
                val first = month.dayOfWeek.value - 1
                val weeks = (first + month.lengthOfMonth() + 6) / 7
                repeat(weeks) { week ->
                    Row(Modifier.fillMaxWidth()) {
                        repeat(7) { column ->
                            val number = week * 7 + column - first + 1
                            if (number !in 1..month.lengthOfMonth()) {
                                Spacer(Modifier.weight(1f))
                            } else {
                                val date = month.withDayOfMonth(number)
                                val entry = report?.get(number - 1)
                                val sources = buildList {
                                    if (entry?.google == true) add(google to googleMark)
                                    if (entry?.phone == true) add(phoneLabel to phoneMark)
                                    if (entry?.erased == true) add(erased to erasedMark)
                                    if (entry?.manual == true) add(manual to manualMark)
                                }
                                val description = buildList {
                                    add(date.format(dayFormat))
                                    addAll(sources.map { it.first })
                                    if (entry != null && sources.isEmpty()) add(empty)
                                }.joinToString(", ")
                                val background = if (date == day) MaterialTheme.colorScheme.primaryContainer else Color.Transparent
                                Box(Modifier.weight(1f).heightIn(min = 40.dp).background(background, CircleShape)
                                    .semantics { contentDescription = description; selected = date == day }
                                    .clickable(role = Role.Button, onClick = { onDay(date) }), contentAlignment = Alignment.Center) {
                                    Column(horizontalAlignment = Alignment.CenterHorizontally) {
                                        Text(number.toString(), style = MaterialTheme.typography.bodyMedium)
                                        Row(Modifier.height(6.dp), horizontalArrangement = Arrangement.spacedBy(2.dp)) {
                                            for ((_, color) in sources) CalendarMark(color)
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                val legend = if (local) listOf(phoneLabel to phoneMark, erased to erasedMark)
                    else listOf(google to googleMark, phoneLabel to phoneMark, erased to erasedMark, manual to manualMark)
                for ((name, color) in legend) {
                    Row(horizontalArrangement = Arrangement.spacedBy(5.dp), verticalAlignment = Alignment.CenterVertically) {
                        CalendarMark(color)
                        Text(name, style = MaterialTheme.typography.labelSmall)
                    }
                }
                footer()
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.map_done)) } },
    )
}

@Composable
private fun CalendarMark(color: Color) {
    Spacer(Modifier.size(5.dp).background(color, CircleShape))
}
