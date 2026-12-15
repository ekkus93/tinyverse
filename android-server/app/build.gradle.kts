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
        versionCode = 1
        versionName = "0.1.0"
        ndk { abiFilters += "arm64-v8a" }
    }

    buildTypes {
        release {
            // Left unsigned: scripts/package-android-server.sh aligns and signs it.
            isMinifyEnabled = false
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

}

dependencies {
    // org.json is a stub in JVM unit tests; the real one is the platform's.
    testImplementation("junit:junit:4.13.2")
    testImplementation("org.json:json:20240303")
}
