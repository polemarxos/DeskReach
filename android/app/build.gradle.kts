plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
    id("org.jetbrains.kotlin.plugin.compose")
}

// one version for Windows and Android: the one in the Windows project
val appVersion = Regex("<Version>([0-9.]+)</Version>").find(rootProject.file("../DeskReach/DeskReach.vbproj").readText())!!.groupValues[1]
val appVersionCode = appVersion.split('.').map { it.toInt() }.let { it[0] * 10000 + it[1] * 100 + it[2] }

// the signing key is not in the repository (this app can control a phone): file + password come from outside
val keyFile = System.getenv("DR_KEYSTORE")?.let { file(it) }?.takeIf { it.exists() }

android {
    namespace = "com.polemarxos.deskreach"
    compileSdk = 36

    defaultConfig {
        applicationId = "com.polemarxos.deskreach"
        minSdk = 26
        targetSdk = 36
        versionCode = appVersionCode
        versionName = appVersion
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }
    signingConfigs {
        if (keyFile != null) create("release") {
            storeFile = keyFile
            storePassword = System.getenv("DR_KEYSTORE_PASSWORD")
            keyAlias = "deskreach"
            keyPassword = System.getenv("DR_KEYSTORE_PASSWORD")
        }
    }
    buildTypes {
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(getDefaultProguardFile("proguard-android-optimize.txt"))
            signingConfig = signingConfigs.findByName("release") ?: signingConfigs.getByName("debug")
        }
    }
    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions { jvmTarget = "17" }
    buildFeatures { compose = true; buildConfig = true }
    testOptions {
        unitTests.isIncludeAndroidResources = true
        unitTests.all {
            it.systemProperty("outDir", layout.buildDirectory.dir("screens").get().asFile.absolutePath)
            System.getenv("DR_INTEROP")?.let { v -> it.systemProperty("interop", v) }
            it.systemProperty("robolectric.dependency.repo.url", "https://maven-central.storage-download.googleapis.com/maven2")
            it.systemProperty("robolectric.dependency.repo.id", "central-copy")
            // a folder with the android-all-instrumented jar, for machines without Maven access
            System.getenv("ROBOLECTRIC_JARS")?.let { v -> it.systemProperty("robolectric.offline", "true"); it.systemProperty("robolectric.dependency.dir", v) }
            it.maxHeapSize = "2g"
        }
    }
    packaging { resources.excludes += setOf("META-INF/*.kotlin_module", "META-INF/AL2.0", "META-INF/LGPL2.1") }
}

dependencies {
    implementation(platform("androidx.compose:compose-bom:2025.06.00"))
    implementation("androidx.compose.ui:ui")
    implementation("androidx.compose.material3:material3")
    implementation("androidx.compose.material:material-icons-extended")
    implementation("androidx.activity:activity-compose:1.10.1")
    implementation("androidx.core:core-ktx:1.16.0")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.10.2")
    implementation("io.github.jaredmdobson:concentus:1.0.2")

    testImplementation("junit:junit:4.13.2")
    testImplementation("org.robolectric:robolectric:4.15.1")
    testImplementation("androidx.test:core:1.6.1")
    testImplementation("androidx.test.ext:junit:1.2.1")
    testImplementation(platform("androidx.compose:compose-bom:2025.06.00"))
    testImplementation("androidx.compose.ui:ui-test-junit4")
    debugImplementation("androidx.compose.ui:ui-test-manifest")
    androidTestImplementation("androidx.test:runner:1.6.2")
    androidTestImplementation("androidx.test.ext:junit:1.2.1")
    androidTestImplementation("androidx.test.uiautomator:uiautomator:2.3.0")
}
