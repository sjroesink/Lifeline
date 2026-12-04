package ink.roes.lifeline

import android.app.StatusBarManager
import android.content.ComponentName
import android.content.Context
import android.database.SQLException
import android.graphics.drawable.Icon
import android.os.Build
import android.service.quicksettings.Tile
import android.service.quicksettings.TileService
import android.widget.Toast
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

internal enum class TileAddOutcome { ADDED, ALREADY_ADDED, UNSUPPORTED, DISMISSED }

internal object LockScreenTiles {
    private val services = listOf(
        LockScreenSlot1Tile::class.java,
        LockScreenSlot2Tile::class.java,
        LockScreenSlot3Tile::class.java,
    )

    fun component(context: Context, slotIndex: Int): ComponentName? =
        services.getOrNull(slotIndex)?.let { ComponentName(context, it) }

    fun refreshAll(context: Context) {
        for (service in services) {
            runCatching { TileService.requestListeningState(context, ComponentName(context, service)) }
        }
    }

    fun requestAddTile(
        context: Context,
        slotIndex: Int,
        favorite: Favorite,
        onResult: (TileAddOutcome) -> Unit,
    ) {
        val component = component(context, slotIndex)
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU || component == null) {
            onResult(TileAddOutcome.UNSUPPORTED)
            return
        }
        val manager = context.getSystemService(StatusBarManager::class.java)
        if (manager == null) {
            onResult(TileAddOutcome.UNSUPPORTED)
            return
        }
        val icon = Icon.createWithResource(context, iconForEntryType(favorite.type.key))
        runCatching {
            manager.requestAddTileService(
                component,
                favorite.name,
                icon,
                context.mainExecutor,
            ) { resultCode ->
                val outcome = when (resultCode) {
                    StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ADDED -> TileAddOutcome.ADDED
                    StatusBarManager.TILE_ADD_REQUEST_RESULT_TILE_ALREADY_ADDED -> TileAddOutcome.ALREADY_ADDED
                    else -> TileAddOutcome.DISMISSED
                }
                onResult(outcome)
            }
        }.onFailure {
            onResult(TileAddOutcome.UNSUPPORTED)
        }
    }
}

abstract class LifelineSlotTileService(private val slotIndex: Int) : TileService() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)

    override fun onStartListening() {
        super.onStartListening()
        syncTile(recorded = false)
    }

    override fun onClick() {
        super.onClick()
        val app = applicationContext
        val favorite = Favorites(app).pinned().getOrNull(slotIndex)
        if (favorite == null) {
            syncTile(recorded = false)
            return
        }
        val entry = favorite.entry()
        scope.launch {
            try {
                withContext(Dispatchers.IO) {
                    JournalDatabase.open(app).queue().insert(entry)
                }
                JournalUpload.schedule(app)
                Toast.makeText(app, app.getString(R.string.quick_recorded, favorite.name), Toast.LENGTH_SHORT).show()
                syncTile(recorded = true)
                delay(1500)
                syncTile(recorded = false)
            } catch (_: SQLException) {
                Toast.makeText(app, R.string.save_failed, Toast.LENGTH_LONG).show()
                syncTile(recorded = false)
            }
        }
    }

    override fun onDestroy() {
        scope.cancel()
        super.onDestroy()
    }

    private fun syncTile(recorded: Boolean) {
        val tile = qsTile ?: return
        val favorite = Favorites(applicationContext).pinned().getOrNull(slotIndex)
        if (favorite == null) {
            tile.label = getString(R.string.lockscreen_tile_slot_empty, slotIndex + 1)
            tile.subtitle = ""
            tile.icon = Icon.createWithResource(this, R.drawable.ic_lifeline_mark)
            tile.state = Tile.STATE_UNAVAILABLE
        } else {
            tile.label = favorite.name
            tile.subtitle = getString(if (recorded) R.string.lockscreen_tile_recorded else R.string.lockscreen_tile_tap_hint)
            tile.icon = Icon.createWithResource(this, iconForEntryType(favorite.type.key))
            tile.state = if (recorded) Tile.STATE_ACTIVE else Tile.STATE_INACTIVE
        }
        tile.updateTile()
    }
}

class LockScreenSlot1Tile : LifelineSlotTileService(0)
class LockScreenSlot2Tile : LifelineSlotTileService(1)
class LockScreenSlot3Tile : LifelineSlotTileService(2)
