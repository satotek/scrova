import java.util.Properties
import org.gradle.api.file.DirectoryProperty
import org.gradle.api.file.RegularFileProperty
import org.gradle.api.provider.Property

plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
}

// Last.fm credentials stay out of git, like Config/Secrets.xcconfig on Apple.
// A secret shipped in an app cannot be hidden; this only keeps it out of the
// repository. Missing values build fine and disable sign-in.
val localProperties = Properties().apply {
    val file = rootProject.file("local.properties")
    if (file.isFile) file.inputStream().use(::load)
}
fun lastfmProperty(name: String): String = localProperties.getProperty("lastfm.$name", "")

// CI overrides the version from the pushed tag; local builds keep these
// defaults so no Gradle property is required.
fun buildProperty(name: String, default: String): String =
    (findProperty(name) as String?)?.takeIf { it.isNotBlank() } ?: default

// The release key can come from -P properties or environment variables, so the
// same file serves local signed builds and the release workflow.
fun signingProperty(property: String, environment: String): String? =
    (findProperty(property) as String?)?.takeIf { it.isNotBlank() }
        ?: System.getenv(environment)?.takeIf { it.isNotBlank() }

val releaseKeystorePath = signingProperty("keystorePath", "ANDROID_KEYSTORE_PATH")
val releaseKeystorePassword = signingProperty("keystorePassword", "ANDROID_KEYSTORE_PASSWORD")
val releaseKeyAlias = signingProperty("keyAlias", "ANDROID_KEY_ALIAS")
val releaseKeyPassword = signingProperty("keyPassword", "ANDROID_KEY_PASSWORD")
val hasReleaseSigning =
    releaseKeystorePath != null &&
        releaseKeystorePassword != null &&
        releaseKeyAlias != null &&
        releaseKeyPassword != null &&
        file(releaseKeystorePath).isFile

android {
    namespace = "dev.satotek.scrova"

    compileSdk {
        version = release(37) {
            minorApiLevel = 1
        }
    }

    defaultConfig {
        applicationId = "dev.satotek.scrova.android"
        minSdk = 26
        targetSdk = 37
        versionCode = buildProperty("versionCode", "1").toInt()
        versionName = buildProperty("versionName", "0.1.0")

        // scripts/build-android.sh produces these two ABIs; packaging others
        // would advertise support without the matching Rust library.
        ndk {
            abiFilters += listOf("arm64-v8a", "x86_64")
        }

        buildConfigField("String", "LASTFM_API_KEY", "\"${lastfmProperty("apiKey")}\"")
        buildConfigField("String", "LASTFM_SHARED_SECRET", "\"${lastfmProperty("sharedSecret")}\"")
    }

    signingConfigs {
        create("release") {
            if (hasReleaseSigning) {
                storeFile = file(releaseKeystorePath!!)
                storePassword = releaseKeystorePassword
                keyAlias = releaseKeyAlias
                keyPassword = releaseKeyPassword
            }
        }
    }

    buildTypes {
        release {
            // Without an upload key the release still has to produce an
            // installable APK, so fall back to the debug key. Those installs
            // can never be upgraded to a real-key build; the release workflow
            // states this in its summary and draft release notes.
            signingConfig = if (hasReleaseSigning) {
                signingConfigs.getByName("release")
            } else {
                logger.warn(
                    "No release keystore configured; signing release with the debug key. " +
                        "See docs/release.md before publishing this artifact.",
                )
                signingConfigs.getByName("debug")
            }
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro",
            )
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures {
        compose = true
        buildConfig = true
    }

    sourceSets {
        getByName("main") {
            kotlin.directories += "src/main/generated/kotlin"
        }
    }

    packaging {
        resources {
            excludes += "/META-INF/{AL2.0,LGPL2.1}"
        }
    }
}

// The generated bindings are produced outside Gradle by scripts/build-android.sh.
// Fail before Kotlin compilation so a missing generation step is obvious.
val generatedBindings = layout.projectDirectory.dir("src/main/generated/kotlin")
val checkUniffiBindings = tasks.register("checkUniffiBindings") {
    doLast {
        val root = generatedBindings.asFile
        val hasKotlin = root.isDirectory &&
            root.walkTopDown().any { it.isFile && it.extension == "kt" }
        if (!hasKotlin) {
            throw GradleException(
                "UniFFI Kotlin bindings are missing from ${root.path}. " +
                    "Run scripts/build-android.sh from the repository root, then rebuild.",
            )
        }
    }
}
tasks.named("preBuild") {
    dependsOn(checkUniffiBindings)
}

// Both phone apps ship the same policy and Rust inventory, without a second
// checked-in copy that could silently drift from the source documents.
abstract class BundleSharedAssets : DefaultTask() {
    @get:InputFile abstract val privacy: RegularFileProperty
    @get:InputFile abstract val rustLicenses: RegularFileProperty
    @get:Input abstract val androidLicenses: Property<String>
    @get:OutputDirectory abstract val outputDirectory: DirectoryProperty

    @TaskAction fun generate() {
        check(groovy.json.JsonSlurper().parse(rustLicenses.get().asFile) is List<*>) {
            "The Rust license inventory must be a JSON array."
        }
        val directory = outputDirectory.get().asFile.apply { mkdirs() }
        privacy.get().asFile.copyTo(directory.resolve("privacy-policy.md"), overwrite = true)
        rustLicenses.get().asFile.copyTo(directory.resolve("licenses-rust.json"), overwrite = true)
        directory.resolve("licenses-android.json").writeText(androidLicenses.get())
    }
}

// The platform inventory deliberately covers direct runtime dependencies only.
// Resolve versions from Gradle rather than duplicating pins in a hand-edited
// JSON; new vendors must have their license reviewed here before they ship.
androidComponents.onVariants { variant ->
    val runtimeLibraries = variant.runtimeConfiguration
    val bundleSharedAssets = tasks.register<BundleSharedAssets>("bundle${variant.name.replaceFirstChar { it.uppercase() }}SharedAssets") {
        privacy.set(rootProject.layout.projectDirectory.file("../../docs/privacy-policy.md"))
        rustLicenses.set(rootProject.layout.projectDirectory.file("../common/licenses-rust.json"))
        outputDirectory.set(layout.buildDirectory.dir("generated/sharedAssets/${variant.name}"))
        inputs.files(runtimeLibraries)
        androidLicenses.set(providers.provider {
            val entries = runtimeLibraries.resolvedConfiguration.firstLevelModuleDependencies
                .filter { it.moduleName != "compose-bom" }
                .map { dependency ->
                    val group = dependency.moduleGroup
                    val (license, repository) = when {
                        group.startsWith("androidx.") -> "Apache-2.0" to "https://android.googlesource.com/platform/frameworks/support"
                        group.startsWith("org.jetbrains.kotlinx") -> "Apache-2.0" to "https://github.com/Kotlin/kotlinx.coroutines"
                        group.startsWith("org.jetbrains.kotlin") -> "Apache-2.0" to "https://github.com/JetBrains/kotlin"
                        group == "net.java.dev.jna" -> "LGPL-2.1-or-later OR Apache-2.0" to "https://github.com/java-native-access/jna"
                        else -> error("Review the Android license for $group:${dependency.moduleName}")
                    }
                    mapOf("name" to "$group:${dependency.moduleName}", "version" to dependency.moduleVersion, "license" to license, "repository" to repository)
                }.sortedBy { it["name"] }
            groovy.json.JsonOutput.prettyPrint(groovy.json.JsonOutput.toJson(entries))
        })
    }
    variant.sources.assets?.addGeneratedSourceDirectory(bundleSharedAssets) { it.outputDirectory }
}

dependencies {
    implementation(libs.androidx.datastore.core)
    testImplementation(libs.junit)
    implementation(platform(libs.androidx.compose.bom))
    implementation(libs.androidx.compose.ui)
    implementation(libs.androidx.compose.material3)
    implementation(libs.androidx.navigation.compose)
    implementation(libs.androidx.compose.material.icons.core)
    implementation(libs.androidx.compose.ui.tooling.preview)
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.runtime.ktx)
    implementation(libs.androidx.lifecycle.viewmodel.compose)
    implementation(libs.androidx.browser)
    implementation(libs.androidx.work.runtime.ktx)
    implementation(libs.androidx.datastore.preferences)
    implementation(libs.kotlinx.coroutines.android)

    // UniFFI's generated Kotlin and JNA need the AAR variant, not the desktop JAR.
    implementation("net.java.dev.jna:jna:${libs.versions.jna.get()}@aar")

    debugImplementation(libs.androidx.compose.ui.tooling)
}
