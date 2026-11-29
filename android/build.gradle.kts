plugins {
    id("com.android.application") version "9.5.0" apply false
    // AGP 9 compiles Kotlin itself (built-in Kotlin); this only pins the Kotlin compiler version.
    id("org.jetbrains.kotlin.android") version "2.4.21" apply false
}
