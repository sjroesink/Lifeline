plugins {
    id("com.android.application") version "8.13.2"
    id("org.jetbrains.kotlin.android") version "2.1.21"
    id("org.jetbrains.kotlin.plugin.compose") version "2.1.21"
    id("org.jetbrains.kotlin.plugin.serialization") version "2.1.21"
    id("com.google.devtools.ksp") version "2.1.21-2.0.2"
}

val releaseVersion = providers.gradleProperty("lifelineVersion").orElse("1.0.0").get()
val parts = Regex("""(0|[1-9]\d{0,3})\.(0|[1-9]\d{0,2})\.(0|[1-9]\d{0,2})""")
    .matchEntire(releaseVersion)?.destructured ?: error("Use a numeric major.minor.patch Android version.")
val (major, minor, patch) = parts
val releaseCode = major.toLong() * 1_000_000 + minor.toInt() * 1_000 + patch.toInt()
require(releaseCode in 1..2_100_000_000L) { "Android version code is outside the supported range." }

android {
    namespace = "ink.roes.lifeline"
    compileSdk = 35
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    defaultConfig {
        applicationId = "ink.roes.lifeline"
        minSdk = 31
        targetSdk = 35
        versionCode = releaseCode.toInt()
        versionName = releaseVersion
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }
    buildTypes {
        debug { applicationIdSuffix = ".debug" }
    }
    buildFeatures { compose = true }
    sourceSets["androidTest"].assets.srcDir("schemas")
}
kotlin { jvmToolchain(17) }
dependencies {
    implementation("org.mapsforge:mapsforge-map-android:0.25.0")
    implementation("org.mapsforge:mapsforge-themes:0.25.0")
    implementation("org.jetbrains.kotlinx:kotlinx-serialization-json:1.8.1")
    implementation("androidx.activity:activity-compose:1.10.1")
    implementation("androidx.compose.material3:material3:1.3.2")
    implementation("androidx.room:room-runtime:2.7.2")
    implementation("androidx.room:room-ktx:2.7.2")
    implementation("androidx.work:work-runtime-ktx:2.10.1")
    implementation("androidx.camera:camera-camera2:1.4.2")
    implementation("androidx.camera:camera-lifecycle:1.4.2")
    implementation("androidx.camera:camera-view:1.4.2")
    implementation("com.google.zxing:core:3.5.3")
    ksp("androidx.room:room-compiler:2.7.2")
    androidTestImplementation("androidx.test.ext:junit:1.2.1")
    androidTestImplementation("androidx.test:runner:1.6.2")
}
ksp { arg("room.schemaLocation", "$projectDir/schemas") }
