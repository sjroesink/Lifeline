package ink.roes.lifeline

import androidx.test.ext.junit.runners.AndroidJUnit4
import com.google.zxing.BarcodeFormat
import com.google.zxing.qrcode.QRCodeWriter
import java.net.URLEncoder
import java.nio.charset.StandardCharsets
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class PairingQrTest {
    @Test
    fun parsesValidPairingUrisAndRejectsUnsafeOrMalformedPayloads() {
        val encodedOrigin = URLEncoder.encode("https://Lifeline.Example.TS.Net:443/", StandardCharsets.UTF_8.name())
        val parsed = PairingQr.parse("lifeline://pair?origin=$encodedOrigin&code=ABCD1234EFGH")
        assertEquals(PairingQrPayload("https://lifeline.example.ts.net", "ABCD1234EFGH"), parsed)

        val customPort = URLEncoder.encode("https://lifeline.local:8443", StandardCharsets.UTF_8.name())
        assertEquals(
            PairingQrPayload("https://lifeline.local:8443", "1234567890AB"),
            PairingQr.parse("lifeline://pair?origin=$customPort&code=1234567890AB"),
        )

        // Reject HTTP, wrong scheme/host, paths, userinfo, and invalid code lengths.
        val httpOrigin = URLEncoder.encode("http://lifeline.local:5080", StandardCharsets.UTF_8.name())
        assertNull(PairingQr.parse("lifeline://pair?origin=$httpOrigin&code=ABCD1234EFGH"))
        assertNull(PairingQr.parse("https://pair?origin=$encodedOrigin&code=ABCD1234EFGH"))
        assertNull(PairingQr.parse("lifeline://other?origin=$encodedOrigin&code=ABCD1234EFGH"))
        assertNull(PairingQr.parse("lifeline://pair?origin=$encodedOrigin&code=SHORT"))
        val pathOrigin = URLEncoder.encode("https://lifeline.local/subpath", StandardCharsets.UTF_8.name())
        assertNull(PairingQr.parse("lifeline://pair?origin=$pathOrigin&code=ABCD1234EFGH"))
        val userOrigin = URLEncoder.encode("https://user@lifeline.local", StandardCharsets.UTF_8.name())
        assertNull(PairingQr.parse("lifeline://pair?origin=$userOrigin&code=ABCD1234EFGH"))
    }

    @Test
    fun decodesRenderedQrCodeFromPaddedCameraYuvPlane() {
        val origin = "https://lifeline.example.ts.net"
        val code = "ZXCV9876QWER"
        val payload = "lifeline://pair?origin=${URLEncoder.encode(origin, StandardCharsets.UTF_8.name())}&code=$code"

        val width = 240
        val height = 240
        val rowStride = 256 // Simulate CameraX stride padding > width.
        val matrix = QRCodeWriter().encode(payload, BarcodeFormat.QR_CODE, width, height)
        val yPlane = ByteArray(rowStride * height) { 0xFF.toByte() }
        for (y in 0 until height) {
            for (x in 0 until width) {
                yPlane[y * rowStride + x] = if (matrix.get(x, y)) 0x10.toByte() else 0xF5.toByte()
            }
        }

        val decoded = PairingQr.decodeYuv(yPlane, width, height, rowStride)
        assertEquals(payload, decoded)
        assertEquals(PairingQrPayload(origin, code), PairingQr.parse(requireNotNull(decoded)))
    }
}
