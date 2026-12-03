package red.mabu.klarbefund.healthgraph

import android.app.Activity
import android.app.KeyguardManager
import android.content.Context
import android.content.Intent
import android.hardware.biometrics.BiometricManager
import android.hardware.biometrics.BiometricPrompt
import android.os.Build
import android.os.CancellationSignal
import androidx.activity.ComponentActivity
import androidx.activity.result.ActivityResultLauncher
import androidx.activity.result.contract.ActivityResultContracts
import androidx.core.content.ContextCompat
import kotlinx.coroutines.suspendCancellableCoroutine
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.coroutines.resume

data class BiometricCapability(
    val canAuthenticate: Boolean,
    val hardwareBacked: Boolean,
    val statusText: String,
)

data class UnlockAttemptResult(
    val succeeded: Boolean,
    val hardwareBacked: Boolean,
    val statusText: String,
)

interface VaultUnlockGate {
    fun checkCapability(): BiometricCapability
    suspend fun verifyUnlock(reason: String): UnlockAttemptResult
}

/**
 * Gates unsealing of `health.rl` behind Android's BiometricPrompt / device credential screen.
 * When a device has no screen lock or biometrics configured, this is transparently disclosed
 * rather than faking hardware authentication — matching WindowsHelloUnlockGate semantics.
 */
class BiometricUnlockGate(
    private val activity: ComponentActivity,
) : VaultUnlockGate {
    private val appContext: Context = activity.applicationContext
    private var credentialContinuation: ((Boolean, String) -> Unit)? = null

    @Suppress("DEPRECATION")
    private val credentialLauncher: ActivityResultLauncher<Intent> =
        activity.registerForActivityResult(ActivityResultContracts.StartActivityForResult()) { result ->
            val cb = credentialContinuation
            credentialContinuation = null
            if (result.resultCode == Activity.RESULT_OK) {
                cb?.invoke(true, "Unlocked via device credential")
            } else {
                cb?.invoke(false, "Device credential confirmation canceled")
            }
        }

    override fun checkCapability(): BiometricCapability {
        val km = appContext.getSystemService(Context.KEYGUARD_SERVICE) as? KeyguardManager
        val deviceSecure = km?.isDeviceSecure == true

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val bm = appContext.getSystemService(BiometricManager::class.java)
            if (bm != null) {
                val strongOrCred = bm.canAuthenticate(
                    BiometricManager.Authenticators.BIOMETRIC_STRONG or
                        BiometricManager.Authenticators.DEVICE_CREDENTIAL,
                )
                if (strongOrCred == BiometricManager.BIOMETRIC_SUCCESS) {
                    val hasStrongBio =
                        bm.canAuthenticate(BiometricManager.Authenticators.BIOMETRIC_STRONG) ==
                            BiometricManager.BIOMETRIC_SUCCESS
                    return BiometricCapability(
                        canAuthenticate = true,
                        hardwareBacked = hasStrongBio,
                        statusText = if (hasStrongBio) {
                            "Biometrics (Strong) + Device PIN/Pattern ready"
                        } else {
                            "Device lock credential configured (biometrics optional)"
                        },
                    )
                }
                val weakOrCred = bm.canAuthenticate(
                    BiometricManager.Authenticators.BIOMETRIC_WEAK or
                        BiometricManager.Authenticators.DEVICE_CREDENTIAL,
                )
                if (weakOrCred == BiometricManager.BIOMETRIC_SUCCESS) {
                    return BiometricCapability(
                        canAuthenticate = true,
                        hardwareBacked = false,
                        statusText = "Device credential / weak biometrics ready",
                    )
                }
            }
        }

        if (deviceSecure) {
            return BiometricCapability(
                canAuthenticate = true,
                hardwareBacked = false,
                statusText = "Device PIN/Pattern/Password lock configured",
            )
        }

        return BiometricCapability(
            canAuthenticate = false,
            hardwareBacked = false,
            statusText = "Device lock screen / biometrics not configured; Keystore-only protection active",
        )
    }

    override suspend fun verifyUnlock(reason: String): UnlockAttemptResult {
        val capability = checkCapability()
        if (!capability.canAuthenticate) {
            return UnlockAttemptResult(
                succeeded = true,
                hardwareBacked = false,
                statusText = capability.statusText,
            )
        }

        return suspendCancellableCoroutine { cont ->
            val settled = AtomicBoolean(false)
            fun finish(ok: Boolean, msg: String) {
                if (settled.compareAndSet(false, true) && cont.isActive) {
                    cont.resume(UnlockAttemptResult(ok, capability.hardwareBacked, msg))
                }
            }

            activity.runOnUiThread {
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                    launchBiometricPrompt(reason, capability, cont, ::finish)
                } else {
                    launchApi28BiometricOrCredential(reason, capability, cont, ::finish)
                }
            }
        }
    }

    @Suppress("DEPRECATION")
    private fun launchBiometricPrompt(
        reason: String,
        capability: BiometricCapability,
        cont: kotlinx.coroutines.CancellableContinuation<UnlockAttemptResult>,
        finish: (Boolean, String) -> Unit,
    ) {
        val executor = ContextCompat.getMainExecutor(activity)
        val signal = CancellationSignal()
        cont.invokeOnCancellation { signal.cancel() }

        val builder = BiometricPrompt.Builder(activity)
            .setTitle("Unlock Klarbefund Health Graph")
            .setSubtitle(reason)

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            val authenticators = if (capability.hardwareBacked) {
                BiometricManager.Authenticators.BIOMETRIC_STRONG or
                    BiometricManager.Authenticators.DEVICE_CREDENTIAL
            } else {
                BiometricManager.Authenticators.BIOMETRIC_WEAK or
                    BiometricManager.Authenticators.DEVICE_CREDENTIAL
            }
            builder.setAllowedAuthenticators(authenticators)
        } else {
            builder.setDeviceCredentialAllowed(true)
        }

        builder.build().authenticate(
            signal,
            executor,
            object : BiometricPrompt.AuthenticationCallback() {
                override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
                    finish(true, "Unlocked (${capability.statusText})")
                }

                override fun onAuthenticationError(errorCode: Int, errString: CharSequence) {
                    finish(false, errString.toString().ifBlank { "Authentication failed ($errorCode)" })
                }
            },
        )
    }

    @Suppress("DEPRECATION")
    private fun launchApi28BiometricOrCredential(
        reason: String,
        capability: BiometricCapability,
        cont: kotlinx.coroutines.CancellableContinuation<UnlockAttemptResult>,
        finish: (Boolean, String) -> Unit,
    ) {
        val km = appContext.getSystemService(Context.KEYGUARD_SERVICE) as? KeyguardManager
        val executor = ContextCompat.getMainExecutor(activity)
        val signal = CancellationSignal()
        cont.invokeOnCancellation { signal.cancel() }

        val prompt = BiometricPrompt.Builder(activity)
            .setTitle("Unlock Klarbefund Health Graph")
            .setSubtitle(reason)
            .setNegativeButton("Use PIN / Cancel", executor) { _, _ ->
                val intent = km?.createConfirmDeviceCredentialIntent("Unlock Klarbefund", reason)
                if (intent != null) {
                    credentialContinuation = { ok, msg -> finish(ok, msg) }
                    credentialLauncher.launch(intent)
                } else {
                    finish(false, "Authentication canceled")
                }
            }
            .build()

        prompt.authenticate(
            signal,
            executor,
            object : BiometricPrompt.AuthenticationCallback() {
                override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) {
                    finish(true, "Unlocked (${capability.statusText})")
                }

                override fun onAuthenticationError(errorCode: Int, errString: CharSequence) {
                    if ((errorCode == BiometricPrompt.BIOMETRIC_ERROR_NO_BIOMETRICS ||
                            errorCode == BiometricPrompt.BIOMETRIC_ERROR_HW_NOT_PRESENT ||
                            errorCode == BiometricPrompt.BIOMETRIC_ERROR_HW_UNAVAILABLE) &&
                        km?.isDeviceSecure == true
                    ) {
                        val intent = km.createConfirmDeviceCredentialIntent("Unlock Klarbefund", reason)
                        if (intent != null) {
                            credentialContinuation = { ok, msg -> finish(ok, msg) }
                            credentialLauncher.launch(intent)
                            return
                        }
                    }
                    finish(false, errString.toString().ifBlank { "Authentication failed ($errorCode)" })
                }
            },
        )
    }
}
