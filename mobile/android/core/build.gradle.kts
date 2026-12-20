import org.jetbrains.kotlin.gradle.dsl.JvmTarget

// Everything the Android app does that needs no Android: sign-in, the shelf's rules, plan budgeting, the upload
// protocol and playback decisions. Plain Kotlin/JVM, so its tests run without a device or emulator.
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
        allWarningsAsErrors.set(true)
    }
}

dependencies {
    api(project(":api-client"))
    api(libs.kotlinx.coroutines.core)

    testImplementation(libs.junit)
    testImplementation(libs.kotlinx.coroutines.test)
    testImplementation(libs.okhttp.mockwebserver)
}

// FixtureInterceptorTest reads the sample data both apps share.
tasks.test {
    val fixtures = rootProject.projectDir.resolve("../fixtures")
    inputs.dir(fixtures)
    systemProperty("reelshelf.fixtures", fixtures.canonicalPath)
}
