package ink.roes.lifeline

import androidx.test.ext.junit.runners.AndroidJUnit4
import org.junit.Assert.*
import org.junit.Test
import org.junit.runner.RunWith

@RunWith(AndroidJUnit4::class)
class AppUpdateTest {
    @Test
    fun parsesAndroidReleaseTagsAndVersionCodes() {
        assertEquals("0.1.1" to 1_001L, AppUpdater.parseVersionCode("android-v0.1.1"))
        assertEquals("1.0.0" to 1_000_000L, AppUpdater.parseVersionCode("android-v1.0.0"))
        assertEquals("2.15.3" to 2_015_003L, AppUpdater.parseVersionCode("android-v2.15.3"))
        assertNull(AppUpdater.parseVersionCode("v1.0.0"))
        assertNull(AppUpdater.parseVersionCode("android-v0.0.0"))
        assertNull(AppUpdater.parseVersionCode("android-v1.0.0-beta1"))
        assertNull(AppUpdater.parseVersionCode("android-v1.1000.0"))
    }

    @Test
    fun parsesSha256ChecksumsAndEnforcesHttps() {
        val digest = "a".repeat(64)
        assertEquals(digest, AppUpdater.parseSha256("$digest  lifeline-1.0.0.apk\n"))
        assertEquals(digest, AppUpdater.parseSha256("  ${digest.uppercase()} *lifeline-1.0.0.apk"))
        assertNull(AppUpdater.parseSha256("not-a-hash lifeline-1.0.0.apk"))
        assertNull(AppUpdater.parseSha256(""))

        assertTrue(AppUpdater.isAllowedHttpsUrl("https://github.com/sjroesink/Lifeline/releases"))
        assertFalse(AppUpdater.isAllowedHttpsUrl("http://github.com/sjroesink/Lifeline/releases"))
        assertFalse(AppUpdater.isAllowedHttpsUrl("file:///sdcard/update.apk"))
    }

    @Test
    fun selectsHighestVerifiedReleaseAndSkipsDraftsPrereleasesAndIncompleteAssets() {
        val payload = """
            [
              {
                "tag_name": "android-v2.0.0",
                "draft": true,
                "prerelease": false,
                "html_url": "https://github.com/sjroesink/Lifeline/releases/tag/android-v2.0.0",
                "body": "Draft",
                "assets": [
                  {"name": "lifeline-2.0.0.apk", "size": 1000, "browser_download_url": "https://github.com/x/lifeline-2.0.0.apk"},
                  {"name": "lifeline-2.0.0.apk.sha256", "size": 90, "browser_download_url": "https://github.com/x/lifeline-2.0.0.apk.sha256"}
                ]
              },
              {
                "tag_name": "android-v1.5.0",
                "draft": false,
                "prerelease": true,
                "html_url": "https://github.com/sjroesink/Lifeline/releases/tag/android-v1.5.0",
                "body": "Pre",
                "assets": [
                  {"name": "lifeline-1.5.0.apk", "size": 1000, "browser_download_url": "https://github.com/x/lifeline-1.5.0.apk"},
                  {"name": "lifeline-1.5.0.apk.sha256", "size": 90, "browser_download_url": "https://github.com/x/lifeline-1.5.0.apk.sha256"}
                ]
              },
              {
                "tag_name": "android-v1.3.0",
                "draft": false,
                "prerelease": false,
                "html_url": "https://github.com/sjroesink/Lifeline/releases/tag/android-v1.3.0",
                "body": "Missing checksum",
                "assets": [
                  {"name": "lifeline-1.3.0.apk", "size": 1000, "browser_download_url": "https://github.com/x/lifeline-1.3.0.apk"}
                ]
              },
              {
                "tag_name": "android-v1.0.0",
                "draft": false,
                "prerelease": false,
                "html_url": "https://github.com/sjroesink/Lifeline/releases/tag/android-v1.0.0",
                "body": "Polished v1",
                "assets": [
                  {"name": "lifeline-1.0.0.apk", "size": 12345678, "browser_download_url": "https://github.com/x/lifeline-1.0.0.apk"},
                  {"name": "lifeline-1.0.0.apk.sha256", "size": 90, "browser_download_url": "https://github.com/x/lifeline-1.0.0.apk.sha256"}
                ]
              },
              {
                "tag_name": "android-v0.1.1",
                "draft": false,
                "prerelease": false,
                "html_url": "https://github.com/sjroesink/Lifeline/releases/tag/android-v0.1.1",
                "body": "Older",
                "assets": [
                  {"name": "lifeline-0.1.1.apk", "size": 9000000, "browser_download_url": "https://github.com/x/lifeline-0.1.1.apk"},
                  {"name": "lifeline-0.1.1.apk.sha256", "size": 90, "browser_download_url": "https://github.com/x/lifeline-0.1.1.apk.sha256"}
                ]
              }
            ]
        """.trimIndent()

        val selected = AppUpdater.selectLatestRelease(payload)
        assertNotNull(selected)
        assertEquals("android-v1.0.0", selected!!.tag)
        assertEquals("1.0.0", selected.versionName)
        assertEquals(1_000_000L, selected.versionCode)
        assertEquals(12345678L, selected.sizeBytes)
        assertEquals("Polished v1", selected.notes)
    }
}
