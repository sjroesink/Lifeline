package ink.roes.lifeline

import android.content.Context
import android.content.Intent
import android.content.pm.PackageInfo
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.provider.Settings
import androidx.core.content.FileProvider
import java.io.File
import java.io.IOException
import java.net.URI
import java.net.URL
import java.security.MessageDigest
import javax.net.ssl.HttpsURLConnection
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import org.json.JSONArray

@Serializable
internal data class ReleaseUpdate(
    val tag: String,
    val versionName: String,
    val versionCode: Long,
    val apkUrl: String,
    val sha256Url: String,
    val sizeBytes: Long,
    val releaseUrl: String,
    val notes: String,
)

internal sealed class UpdateVerificationResult {
    data class Verified(val file: File) : UpdateVerificationResult()
    data class Failed(val reason: UpdateFailureReason) : UpdateVerificationResult()
}

internal enum class UpdateFailureReason {
    NETWORK,
    CHECKSUM_MISMATCH,
    SIGNATURE_MISMATCH,
    PACKAGE_MISMATCH,
}

internal object AppUpdater {
    const val RELEASES_API = "https://api.github.com/repos/sjroesink/Lifeline/releases?per_page=10"
    const val RELEASES_PAGE = "https://github.com/sjroesink/Lifeline/releases"
    const val PRODUCTION_PACKAGE = "ink.roes.lifeline"
    const val RELEASE_CERT_SHA256 = "5677384aadaa3b50e751ca71d540e5db25a48b59e97ae2e02a3a37621cf47eef"
    private const val AUTO_CHECK_INTERVAL_MS = 12 * 60 * 60 * 1000L
    private const val MAX_APK_BYTES = 64L * 1024L * 1024L
    private const val MAX_JSON_CHARS = 512 * 1024
    private const val MAX_REDIRECTS = 5

    private val tagRegex = Regex("""^android-v(0|[1-9]\d{0,3})\.(0|[1-9]\d{0,2})\.(0|[1-9]\d{0,2})$""")
    private val sha256LineRegex = Regex("""^\s*([A-Fa-f0-9]{64})(?:\s+.*)?$""")
    private val json = Json { ignoreUnknownKeys = true }

    fun preferences(context: Context) = context.getSharedPreferences("app_updates", Context.MODE_PRIVATE)

    fun autoCheckEnabled(context: Context): Boolean = preferences(context).getBoolean("auto_check", true)

    fun setAutoCheckEnabled(context: Context, enabled: Boolean) {
        preferences(context).edit().putBoolean("auto_check", enabled).apply()
    }

    fun lastCheckedAt(context: Context): Long = preferences(context).getLong("last_checked_at", 0L)

    fun dismissedVersionCode(context: Context): Long = preferences(context).getLong("dismissed_code", 0L)

    fun dismissBanner(context: Context, versionCode: Long) {
        preferences(context).edit().putLong("dismissed_code", versionCode).apply()
    }

    fun cachedUpdate(context: Context): ReleaseUpdate? {
        val raw = preferences(context).getString("cached_release", null) ?: return null
        return runCatching { json.decodeFromString<ReleaseUpdate>(raw) }.getOrNull()
    }

    fun installedVersion(context: Context): Pair<String, Long> {
        val info = packageInfo(context)
        return (info?.versionName ?: "1.0.0") to (info?.longVersionCode ?: 0L)
    }

    fun shouldAutoCheck(context: Context, nowMs: Long = System.currentTimeMillis()): Boolean {
        if (!autoCheckEnabled(context)) return false
        return nowMs - lastCheckedAt(context) >= AUTO_CHECK_INTERVAL_MS
    }

    fun parseVersionCode(tag: String): Pair<String, Long>? {
        val match = tagRegex.matchEntire(tag.trim()) ?: return null
        val (major, minor, patch) = match.destructured
        val code = major.toLong() * 1_000_000L + minor.toInt() * 1_000L + patch.toInt()
        if (code !in 1L..2_100_000_000L) return null
        return "$major.$minor.$patch" to code
    }

    fun parseSha256(text: String): String? {
        val firstLine = text.lineSequence().firstOrNull { it.isNotBlank() } ?: return null
        val match = sha256LineRegex.matchEntire(firstLine) ?: return null
        return match.groupValues[1].lowercase()
    }

    fun isAllowedHttpsUrl(url: String): Boolean {
        val uri = runCatching { URI(url) }.getOrNull() ?: return false
        return uri.scheme.equals("https", ignoreCase = true) && !uri.host.isNullOrBlank()
    }

    fun selectLatestRelease(releasesJson: String): ReleaseUpdate? {
        val array = JSONArray(releasesJson)
        var best: ReleaseUpdate? = null
        for (i in 0 until array.length()) {
            val item = array.optJSONObject(i) ?: continue
            if (item.optBoolean("draft", false) || item.optBoolean("prerelease", false)) continue
            val tag = item.optString("tag_name", "")
            val (versionName, versionCode) = parseVersionCode(tag) ?: continue
            val assets = item.optJSONArray("assets") ?: continue
            val expectedApk = "lifeline-$versionName.apk"
            val expectedSha = "$expectedApk.sha256"
            var apkUrl: String? = null
            var shaUrl: String? = null
            var apkSize = 0L
            for (j in 0 until assets.length()) {
                val asset = assets.optJSONObject(j) ?: continue
                val name = asset.optString("name", "")
                val downloadUrl = asset.optString("browser_download_url", "")
                if (!isAllowedHttpsUrl(downloadUrl)) continue
                when (name) {
                    expectedApk -> {
                        apkUrl = downloadUrl
                        apkSize = asset.optLong("size", 0L)
                    }
                    expectedSha -> shaUrl = downloadUrl
                }
            }
            if (apkUrl == null || shaUrl == null) continue
            val releaseUrl = item.optString("html_url", RELEASES_PAGE).takeIf(::isAllowedHttpsUrl) ?: RELEASES_PAGE
            val notes = item.optString("body", "").trim()
            val candidate = ReleaseUpdate(tag, versionName, versionCode, apkUrl, shaUrl, apkSize, releaseUrl, notes)
            if (best == null || candidate.versionCode > best.versionCode) {
                best = candidate
            }
        }
        return best
    }

    fun checkForUpdate(context: Context): ReleaseUpdate? {
        val body = readHttpsText(RELEASES_API, MAX_JSON_CHARS, acceptHeader = "application/vnd.github+json")
        val latest = selectLatestRelease(body)
        val editor = preferences(context).edit().putLong("last_checked_at", System.currentTimeMillis())
        if (latest != null) editor.putString("cached_release", json.encodeToString(latest))
        else editor.remove("cached_release")
        editor.apply()
        return latest
    }

    fun downloadAndVerify(
        context: Context,
        update: ReleaseUpdate,
        onProgress: (Float) -> Unit,
    ): UpdateVerificationResult {
        val updatesDir = File(context.cacheDir, "updates").apply { mkdirs() }
        // Clean previous cached APKs so cache stays bounded.
        updatesDir.listFiles()?.forEach { it.delete() }
        val tempFile = File(updatesDir, "lifeline-${update.versionName}.apk.part")
        val finalFile = File(updatesDir, "lifeline-${update.versionName}.apk")

        try {
            val expectedHash = parseSha256(readHttpsText(update.sha256Url, 4096))
                ?: return UpdateVerificationResult.Failed(UpdateFailureReason.CHECKSUM_MISMATCH)

            val actualHash = downloadHttpsFile(update.apkUrl, tempFile, update.sizeBytes, onProgress)
            if (!actualHash.equals(expectedHash, ignoreCase = true)) {
                tempFile.delete()
                return UpdateVerificationResult.Failed(UpdateFailureReason.CHECKSUM_MISMATCH)
            }

            if (!tempFile.renameTo(finalFile)) {
                tempFile.copyTo(finalFile, overwrite = true)
                tempFile.delete()
            }

            val archiveReason = verifyArchive(context, finalFile, update.versionCode)
            if (archiveReason != null) {
                finalFile.delete()
                return UpdateVerificationResult.Failed(archiveReason)
            }

            return UpdateVerificationResult.Verified(finalFile)
        } catch (_: IOException) {
            tempFile.delete()
            finalFile.delete()
            return UpdateVerificationResult.Failed(UpdateFailureReason.NETWORK)
        } catch (_: Exception) {
            tempFile.delete()
            finalFile.delete()
            return UpdateVerificationResult.Failed(UpdateFailureReason.NETWORK)
        }
    }

    fun verifyArchive(context: Context, apkFile: File, expectedVersionCode: Long): UpdateFailureReason? {
        val pm = context.packageManager
        val flags = PackageManager.GET_SIGNING_CERTIFICATES
        val archive = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            pm.getPackageArchiveInfo(apkFile.path, PackageManager.PackageInfoFlags.of(flags.toLong()))
        } else {
            @Suppress("DEPRECATION")
            pm.getPackageArchiveInfo(apkFile.path, flags)
        } ?: return UpdateFailureReason.PACKAGE_MISMATCH

        if (archive.packageName != PRODUCTION_PACKAGE || archive.longVersionCode != expectedVersionCode) {
            return UpdateFailureReason.PACKAGE_MISMATCH
        }

        val signers = archive.signingInfo?.apkContentsSigners
        if (signers.isNullOrEmpty()) return UpdateFailureReason.SIGNATURE_MISMATCH

        val matchesPinnedCert = signers.any { sig ->
            sha256Hex(sig.toByteArray()).equals(RELEASE_CERT_SHA256, ignoreCase = true)
        }
        return if (matchesPinnedCert) null else UpdateFailureReason.SIGNATURE_MISMATCH
    }

    fun canInstallPackages(context: Context): Boolean = context.packageManager.canRequestPackageInstalls()

    fun installPermissionIntent(context: Context): Intent =
        Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:${context.packageName}"))

    fun launchInstaller(context: Context, apkFile: File): Boolean {
        val uri = FileProvider.getUriForFile(context, "${context.packageName}.updates", apkFile)
        val intent = Intent(Intent.ACTION_VIEW).apply {
            setDataAndType(uri, "application/vnd.android.package-archive")
            addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
            addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        }
        return runCatching { context.startActivity(intent); true }.getOrDefault(false)
    }

    fun cachedVerifiedApk(context: Context, update: ReleaseUpdate): File? {
        val candidate = File(File(context.cacheDir, "updates"), "lifeline-${update.versionName}.apk")
        if (!candidate.isFile) return null
        return if (verifyArchive(context, candidate, update.versionCode) == null) candidate else null
    }

    private fun packageInfo(context: Context): PackageInfo? = runCatching {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            context.packageManager.getPackageInfo(context.packageName, PackageManager.PackageInfoFlags.of(0))
        } else {
            @Suppress("DEPRECATION")
            context.packageManager.getPackageInfo(context.packageName, 0)
        }
    }.getOrNull()

    private fun openHttpsConnection(startUrl: String, acceptHeader: String? = null): HttpsURLConnection {
        var current = startUrl
        repeat(MAX_REDIRECTS + 1) {
            if (!isAllowedHttpsUrl(current)) throw IOException("Refusing non-HTTPS update URL.")
            val conn = (URL(current).openConnection() as? HttpsURLConnection)
                ?: throw IOException("Expected HTTPS connection.")
            conn.instanceFollowRedirects = false
            conn.useCaches = false
            conn.connectTimeout = 10_000
            conn.readTimeout = 25_000
            conn.setRequestProperty("User-Agent", "Lifeline-Android")
            if (acceptHeader != null) conn.setRequestProperty("Accept", acceptHeader)
            val code = conn.responseCode
            if (code in listOf(301, 302, 303, 307, 308)) {
                val location = conn.getHeaderField("Location")
                conn.disconnect()
                if (location.isNullOrBlank()) throw IOException("Empty redirect location.")
                current = URI(current).resolve(location).toASCIIString()
            } else if (code == 200) {
                return conn
            } else {
                conn.disconnect()
                throw IOException("Unexpected HTTP status $code.")
            }
        }
        throw IOException("Too many redirects.")
    }

    private fun readHttpsText(url: String, maxChars: Int, acceptHeader: String? = null): String {
        val conn = openHttpsConnection(url, acceptHeader)
        try {
            return conn.inputStream.bufferedReader().use { reader ->
                val out = StringBuilder()
                val buf = CharArray(2048)
                while (true) {
                    val read = reader.read(buf)
                    if (read < 0) break
                    if (out.length + read > maxChars) throw IOException("Oversized update metadata.")
                    out.append(buf, 0, read)
                }
                out.toString()
            }
        } finally {
            conn.disconnect()
        }
    }

    private fun downloadHttpsFile(
        url: String,
        target: File,
        expectedSize: Long,
        onProgress: (Float) -> Unit,
    ): String {
        val conn = openHttpsConnection(url)
        try {
            val total = conn.contentLengthLong.takeIf { it > 0L } ?: expectedSize
            val digest = MessageDigest.getInstance("SHA-256")
            var written = 0L
            conn.inputStream.use { input ->
                target.outputStream().use { output ->
                    val buffer = ByteArray(16 * 1024)
                    while (true) {
                        val read = input.read(buffer)
                        if (read < 0) break
                        written += read
                        if (written > MAX_APK_BYTES) throw IOException("APK exceeds size limit.")
                        digest.update(buffer, 0, read)
                        output.write(buffer, 0, read)
                        if (total > 0L) {
                            onProgress((written.toFloat() / total.toFloat()).coerceIn(0f, 1f))
                        }
                    }
                }
            }
            onProgress(1f)
            return digest.digest().joinToString("") { "%02x".format(it) }
        } finally {
            conn.disconnect()
        }
    }

    private fun sha256Hex(bytes: ByteArray): String =
        MessageDigest.getInstance("SHA-256").digest(bytes).joinToString("") { "%02x".format(it) }
}
