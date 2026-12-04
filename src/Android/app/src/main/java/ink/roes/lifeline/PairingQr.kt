package ink.roes.lifeline

import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.LuminanceSource
import com.google.zxing.NotFoundException
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.ReaderException
import com.google.zxing.common.GlobalHistogramBinarizer
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeReader
import java.net.URI
import java.net.URLDecoder
import java.nio.charset.StandardCharsets

internal data class PairingQrPayload(val origin: String, val code: String)

internal object PairingQr {
    const val SCHEME = "lifeline"
    const val HOST = "pair"

    private val hints = mapOf(
        DecodeHintType.CHARACTER_SET to "UTF-8",
        DecodeHintType.TRY_HARDER to true,
    )

    fun parse(raw: String): PairingQrPayload? {
        val trimmed = raw.trim()
        val uri = runCatching { URI(trimmed) }.getOrNull() ?: return null
        if (!SCHEME.equals(uri.scheme, ignoreCase = true) || !HOST.equals(uri.host, ignoreCase = true)) return null
        if (!uri.path.isNullOrEmpty() && uri.path != "/") return null
        val rawQuery = uri.rawQuery ?: return null

        val params = mutableMapOf<String, String>()
        for (part in rawQuery.split('&')) {
            if (part.isEmpty()) continue
            val eq = part.indexOf('=')
            if (eq <= 0) continue
            val key = decodeParam(part.substring(0, eq)) ?: return null
            val value = decodeParam(part.substring(eq + 1)) ?: return null
            params[key] = value
        }

        val origin = normalizeHttpsOrigin(params["origin"] ?: return null) ?: return null
        val code = params["code"]?.trim() ?: return null
        if (code.length != 12 || code.any { it.isWhitespace() }) return null
        return PairingQrPayload(origin, code)
    }

    fun normalizeHttpsOrigin(address: String): String? {
        val uri = runCatching { URI(address.trim()) }.getOrNull() ?: return null
        if (!uri.scheme.equals("https", ignoreCase = true) || uri.host == null ||
            uri.userInfo != null || uri.query != null || uri.fragment != null ||
            uri.path !in listOf("", "/")
        ) return null
        return runCatching {
            URI("https", null, uri.host.lowercase(), if (uri.port == 443) -1 else uri.port, null, null, null)
                .toASCIIString()
        }.getOrNull()
    }

    fun decodeYuv(yPlane: ByteArray, width: Int, height: Int, rowStride: Int): String? {
        if (width <= 0 || height <= 0 || rowStride < width) return null
        if (yPlane.size < rowStride * (height - 1) + width) return null
        val source = PlanarYUVLuminanceSource(yPlane, rowStride, height, 0, 0, width, height, false)
        return decodeSource(source)
    }

    internal fun decodeSource(source: LuminanceSource): String? {
        val reader = QRCodeReader()
        for (bitmap in listOf(
            BinaryBitmap(HybridBinarizer(source)),
            BinaryBitmap(GlobalHistogramBinarizer(source)),
        )) {
            try {
                return reader.decode(bitmap, hints).text
            } catch (_: NotFoundException) {
                reader.reset()
            } catch (_: ReaderException) {
                reader.reset()
            }
        }
        return null
    }

    private fun decodeParam(encoded: String): String? = runCatching {
        URLDecoder.decode(encoded, StandardCharsets.UTF_8.name())
    }.getOrNull()
}
