import org.jetbrains.kotlin.gradle.dsl.JvmTarget

// The Kotlin client generated from the API's OpenAPI document by scripts/generate-api-client.sh. Never edit
// src/main by hand: regenerate it.
plugins {
    alias(libs.plugins.kotlin.jvm)
    alias(libs.plugins.kotlin.serialization)
}

// Java 17 bytecode, which the Android app's D8 takes as it is.
java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}

kotlin {
    compilerOptions {
        jvmTarget.set(JvmTarget.JVM_17)
    }
}

dependencies {
    api(libs.okhttp)
    api(libs.kotlinx.serialization.json)
}
