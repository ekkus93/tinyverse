plugins {
    id("com.android.application")
}

android {
    namespace = "net.tinyverse.server"
    compileSdk = 36
    buildToolsVersion = "36.0.0"

    defaultConfig {
        applicationId = "net.tinyverse.server"
        minSdk = 26
        targetSdk = 36
        versionCode = 300
        versionName = "0.3.0"
        ndk { abiFilters += "arm64-v8a" }
    }

    buildTypes {
        release {
            // Left unsigned: scripts/package-android-server.sh aligns and signs it.
            isMinifyEnabled = false
        }
    }

    testOptions {
        unitTests.all { test ->
            // The test JVM's temp files go to the repo's tmp/ (TMPDIR), not the small system /tmp.
            System.getenv("TMPDIR")?.let { test.systemProperty("java.io.tmpdir", it) }
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

}

dependencies {
    implementation("com.google.android.material:material:1.13.0")
    implementation("com.google.zxing:core:3.5.3")
    // org.json is a stub in JVM unit tests; the real one is the platform's.
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.json:json:20240303")
}
