package red.mabu.klarbefund.healthgraph

import android.os.Build
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyInfo
import android.security.keystore.KeyProperties
import android.security.keystore.StrongBoxUnavailableException
import java.security.GeneralSecurityException
import java.security.KeyStore
import java.security.ProviderException
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.GCMParameterSpec

class KeyProtectionException(message: String, cause: Throwable? = null) :
    GeneralSecurityException(message, cause)

interface KeyProtector {
    val backendName: String
    fun protect(plaintext: ByteArray): ByteArray
    fun unprotect(protectedBlob: ByteArray): ByteArray
}

/**
 * Wraps sensitive 256-bit keys using a non-exportable AES-256-GCM key stored in
 * `AndroidKeyStore`, preferring StrongBox HSM when available on the device and
 * falling back cleanly to hardware TEE `AndroidKeyStore`.
 */
class AndroidKeystoreProtector(
    private val keyAlias: String = DEFAULT_ALIAS,
    private val preferStrongBox: Boolean = true,
) : KeyProtector {
    companion object {
        const val DEFAULT_ALIAS = "red.mabu.klarbefund.graph.kek.v1"
        private const val ANDROID_KEYSTORE = "AndroidKeyStore"
        private const val TRANSFORMATION = "AES/GCM/NoPadding"
        private const val GCM_TAG_BITS = 128
        private const val IV_LENGTH = 12
        private val MAGIC = byteArrayOf('K'.code.toByte(), 'B'.code.toByte(), 'A'.code.toByte(), '1'.code.toByte())
        private const val FLAG_STRONGBOX: Byte = 1
        private const val FLAG_TEE: Byte = 2
    }

    @Volatile
    private var lastBackend: String = "Android Keystore"

    override val backendName: String
        get() = lastBackend

    override fun protect(plaintext: ByteArray): ByteArray {
        val key = getOrCreateKey()
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.ENCRYPT_MODE, key)
        val iv = cipher.iv
        require(iv.size == IV_LENGTH) { "Unexpected Keystore GCM IV length: ${iv.size}" }
        val isStrongBox = backendName.contains("StrongBox")
        val header = byteArrayOf(
            MAGIC[0],
            MAGIC[1],
            MAGIC[2],
            MAGIC[3],
            if (isStrongBox) FLAG_STRONGBOX else FLAG_TEE,
        )
        cipher.updateAAD(header)
        val ciphertext = cipher.doFinal(plaintext)
        return ByteArray(header.size + iv.size + ciphertext.size).apply {
            System.arraycopy(header, 0, this, 0, header.size)
            System.arraycopy(iv, 0, this, header.size, iv.size)
            System.arraycopy(ciphertext, 0, this, header.size + iv.size, ciphertext.size)
        }
    }

    override fun unprotect(protectedBlob: ByteArray): ByteArray {
        if (protectedBlob.size < 5 + IV_LENGTH + 16) {
            throw KeyProtectionException("Protected key blob is truncated.")
        }
        for (i in MAGIC.indices) {
            if (protectedBlob[i] != MAGIC[i]) {
                throw KeyProtectionException("Unrecognized Android protected key blob header.")
            }
        }
        val key = getExistingKey()
            ?: throw KeyProtectionException("Android Keystore wrapping key '$keyAlias' is missing.")
        val header = protectedBlob.copyOfRange(0, 5)
        val iv = protectedBlob.copyOfRange(5, 5 + IV_LENGTH)
        val ciphertext = protectedBlob.copyOfRange(5 + IV_LENGTH, protectedBlob.size)
        val cipher = Cipher.getInstance(TRANSFORMATION)
        cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(GCM_TAG_BITS, iv))
        cipher.updateAAD(header)
        return cipher.doFinal(ciphertext)
    }

    @Synchronized
    private fun getExistingKey(): SecretKey? {
        val ks = KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }
        val entry = ks.getEntry(keyAlias, null) as? KeyStore.SecretKeyEntry ?: return null
        updateBackendName(entry.secretKey)
        return entry.secretKey
    }

    @Synchronized
    private fun getOrCreateKey(): SecretKey {
        getExistingKey()?.let { return it }

        if (preferStrongBox && Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
            try {
                val strongBoxKey = generateKey(strongBoxBacked = true)
                updateBackendName(strongBoxKey)
                return strongBoxKey
            } catch (_: StrongBoxUnavailableException) {
                // StrongBox unavailable on this device/emulator -> fall back cleanly to TEE.
            } catch (_: ProviderException) {
                // Some vendor HALs throw ProviderException when StrongBox is absent.
            }
        }

        val teeKey = generateKey(strongBoxBacked = false)
        updateBackendName(teeKey)
        return teeKey
    }

    private fun generateKey(strongBoxBacked: Boolean): SecretKey {
        val builder = KeyGenParameterSpec.Builder(
            keyAlias,
            KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT,
        )
            .setKeySize(256)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setRandomizedEncryptionRequired(true)

        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P && strongBoxBacked) {
            builder.setIsStrongBoxBacked(true)
        }

        val keyGenerator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEYSTORE)
        keyGenerator.init(builder.build())
        return keyGenerator.generateKey()
    }

    @Suppress("DEPRECATION")
    private fun updateBackendName(key: SecretKey) {
        lastBackend = runCatching {
            val factory = SecretKeyFactory.getInstance(key.algorithm, ANDROID_KEYSTORE)
            val info = factory.getKeySpec(key, KeyInfo::class.java) as KeyInfo
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
                when (info.securityLevel) {
                    KeyProperties.SECURITY_LEVEL_STRONGBOX -> "Android Keystore (StrongBox)"
                    KeyProperties.SECURITY_LEVEL_TRUSTED_ENVIRONMENT -> "Android Keystore (TEE)"
                    KeyProperties.SECURITY_LEVEL_SOFTWARE -> "Android Keystore (Software)"
                    else -> "Android Keystore"
                }
            } else {
                if (info.isInsideSecureHardware) "Android Keystore (TEE)" else "Android Keystore"
            }
        }.getOrDefault("Android Keystore")
    }
}
