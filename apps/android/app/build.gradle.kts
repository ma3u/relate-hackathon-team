plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.android)
    alias(libs.plugins.kotlin.compose)
}

android {
    namespace = "red.mabu.klarbefund"
    compileSdk = 36
    buildToolsVersion = "36.0.0"
    ndkVersion = "27.3.13750724"

    defaultConfig {
        applicationId = "red.mabu.klarbefund"
        minSdk = 28
        targetSdk = 35
        versionCode = (System.getenv("KLARBEFUND_VERSION_CODE")?.toIntOrNull()
            ?: providers.gradleProperty("klarbefundVersionCode").orNull?.toIntOrNull()
            ?: 2)
        versionName = (System.getenv("KLARBEFUND_VERSION_NAME")
            ?: providers.gradleProperty("klarbefundVersionName").orNull
            ?: "1.0.0-beta.1")

        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"

        ndk {
            abiFilters += listOf("arm64-v8a", "x86_64")
        }
    }

    val ksPath = System.getenv("KLARBEFUND_KEYSTORE_PATH")
        ?: providers.gradleProperty("klarbefundKeystorePath").orNull
    val ksPass = System.getenv("KLARBEFUND_KEYSTORE_PASSWORD")
        ?: providers.gradleProperty("klarbefundKeystorePassword").orNull
    val keyAliasVal = System.getenv("KLARBEFUND_KEY_ALIAS")
        ?: providers.gradleProperty("klarbefundKeyAlias").orNull
    val keyPass = System.getenv("KLARBEFUND_KEY_PASSWORD")
        ?: providers.gradleProperty("klarbefundKeyPassword").orNull
        ?: ksPass

    val releaseSigningReady = !ksPath.isNullOrBlank() &&
        file(ksPath).isFile &&
        !ksPass.isNullOrBlank() &&
        !keyAliasVal.isNullOrBlank() &&
        !keyPass.isNullOrBlank()

    signingConfigs {
        if (releaseSigningReady) {
            create("release") {
                storeFile = file(ksPath!!)
                storePassword = ksPass
                keyAlias = keyAliasVal
                keyPassword = keyPass
                enableV1Signing = true
                enableV2Signing = true
                enableV3Signing = true
            }
        }
    }

    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            if (releaseSigningReady) {
                signingConfig = signingConfigs.getByName("release")
            }
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro"
            )
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    kotlinOptions {
        jvmTarget = "17"
    }

    buildFeatures {
        compose = true
    }

    sourceSets {
        getByName("main") {
            assets.srcDir(layout.buildDirectory.dir("generated/synthetic-assets"))
        }
    }

    packaging {
        jniLibs {
            useLegacyPackaging = false
        }
    }
}

dependencies {
    implementation(project(":relate-android"))
    implementation(project(":health-graph"))
    implementation(project(":sync"))
    implementation(project(":ingest"))
    implementation(libs.androidx.core.ktx)
    implementation(libs.androidx.lifecycle.runtime.ktx)
    implementation(libs.androidx.activity.compose)
    implementation(platform(libs.androidx.compose.bom))
    implementation(libs.androidx.ui)
    implementation(libs.androidx.ui.graphics)
    implementation(libs.androidx.ui.tooling.preview)
    implementation(libs.androidx.material3)
    implementation(libs.androidx.camera.core)
    implementation(libs.androidx.camera.camera2)
    implementation(libs.androidx.camera.lifecycle)
    implementation(libs.androidx.camera.view)
    implementation(libs.guava.android)

    testImplementation(libs.junit)
    androidTestImplementation(libs.androidx.junit)
    androidTestImplementation(libs.androidx.espresso.core)
    androidTestImplementation(libs.androidx.test.runner)
}

val syncSyntheticFixtures = tasks.register<Copy>("syncSyntheticFixtures") {
    from(rootProject.file("../../fixtures")) {
        include("*.json", "fhir/*.json")
    }
    into(layout.buildDirectory.dir("generated/synthetic-assets/fixtures"))
}

tasks.matching {
    it.name == "preBuild" ||
        (it.name.startsWith("generate") && it.name.endsWith("Assets")) ||
        (it.name.startsWith("merge") && it.name.endsWith("Assets"))
}.configureEach {
    dependsOn(syncSyntheticFixtures)
}
