package ink.roes.lifeline

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedCard
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.produceState
import androidx.compose.ui.Modifier
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import java.io.File
import kotlin.math.roundToInt
import kotlinx.coroutines.CancellationException

internal sealed interface OsmPlaceSearch {
    data object Loading : OsmPlaceSearch
    data object Failed : OsmPlaceSearch
    data class Matches(val places: List<OsmPlaceSuggestion>) : OsmPlaceSearch
}

@Composable
internal fun rememberOsmPlaceSearch(region: File, center: HistoryCoordinate): OsmPlaceSearch {
    val state by produceState<OsmPlaceSearch>(OsmPlaceSearch.Loading, region, center) {
        value = OsmPlaceSearch.Loading
        value = try {
            OsmPlaceSearch.Matches(findOfflineOsmPlaces(region, center))
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            OsmPlaceSearch.Failed
        }
    }
    return state
}

@Composable
internal fun NearbyOsmPlace(region: File, center: HistoryCoordinate, canReview: Boolean, review: (OsmPlaceSuggestion) -> Unit) {
    val search = rememberOsmPlaceSearch(region, center)
    val place = (search as? OsmPlaceSearch.Matches)?.places?.firstOrNull() ?: return
    val caption = stringResource(R.string.server_location_osm_nearby_visit, place.name, place.distanceMeters.roundToInt())
    if (canReview) {
        TextButton(onClick = { review(place) }, modifier = Modifier.padding(horizontal = 8.dp)) { Text(caption) }
    } else {
        Text(caption, Modifier.padding(horizontal = 16.dp, vertical = 6.dp), style = MaterialTheme.typography.bodyMedium)
    }
}

@Composable
internal fun OsmPlaceSuggestionsDialog(state: OsmPlaceSearch, manual: Boolean = false,
    onDismiss: () -> Unit, choose: (OsmPlaceSuggestion) -> Unit) {
    val distance = if (manual) R.string.server_location_osm_manual_distance else R.string.server_location_osm_distance
    AlertDialog(
        onDismissRequest = onDismiss,
        title = { Text(stringResource(R.string.server_location_osm_search)) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                when (val search = state) {
                    OsmPlaceSearch.Loading -> LinearProgressIndicator(Modifier.fillMaxWidth())
                    OsmPlaceSearch.Failed -> Text(stringResource(R.string.server_location_osm_failed))
                    is OsmPlaceSearch.Matches -> {
                        if (search.places.isEmpty()) Text(stringResource(R.string.server_location_osm_empty))
                        if (manual && search.places.isNotEmpty()) Text(stringResource(R.string.server_location_osm_manual_guide))
                        for (place in search.places) {
                            OutlinedCard(onClick = { choose(place) }, modifier = Modifier.fillMaxWidth()) {
                                Column(Modifier.padding(10.dp)) {
                                    Text(place.name, style = MaterialTheme.typography.titleSmall)
                                    Text(stringResource(distance, place.distanceMeters.roundToInt()),
                                        style = MaterialTheme.typography.bodySmall)
                                }
                            }
                        }
                        if (search.places.isNotEmpty()) Text(stringResource(R.string.map_credit),
                            style = MaterialTheme.typography.labelSmall)
                    }
                }
            }
        },
        confirmButton = { TextButton(onClick = onDismiss) { Text(stringResource(R.string.cancel)) } },
    )
}
