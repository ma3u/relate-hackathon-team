# Keep native JNI entrypoints and Relate Java/Kotlin signatures
-keep class red.mabu.klarbefund.relate.** { *; }
-keepclassmembers class * {
    @androidx.annotation.Keep <methods>;
}

# Keep ML Kit bundled text recognition descriptors and GMS reflection hooks
-keep class com.google.mlkit.** { *; }
-dontwarn com.google.mlkit.**
-dontwarn com.google.android.gms.**

# Keep Android Health Connect SDK IPC and record reflection contracts
-keep class androidx.health.connect.** { *; }
-dontwarn androidx.health.connect.**
-dontwarn androidx.health.platform.**

# Keep Kotlin coroutines metadata used at runtime
-keepnames class kotlinx.coroutines.internal.MainDispatcherFactory {}
-keepnames class kotlinx.coroutines.CoroutineExceptionHandler {}
