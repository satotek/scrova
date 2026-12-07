buildscript {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
    dependencies {
        // AGP's built-in Kotlin support brings its own KGP, and the Compose
        // compiler must match the Kotlin compiler, so pin KGP to the catalog's
        // Kotlin version. buildscript blocks cannot read version-catalog
        // accessors, hence the literal here.
        classpath("org.jetbrains.kotlin:kotlin-gradle-plugin:2.5.0")
    }
}

plugins {
    alias(libs.plugins.android.application) apply false
    alias(libs.plugins.kotlin.compose) apply false
}
