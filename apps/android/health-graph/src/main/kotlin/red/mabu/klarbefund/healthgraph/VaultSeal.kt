package red.mabu.klarbefund.healthgraph

import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.GeneralSecurityException
import java.security.SecureRandom
import java.util.Arrays
import java.util.UUID
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Graph encryption at rest (`health.rl` <-> `health.rl.sealed`), using the exact
 * `KLBS1` binary wire format shared with `apps/windows/HealthGraphReceiver/Seal.cs`:
 * `MAGIC("KLBS1", 5) || NONCE(12) || GCM_TAG(16) || CIPHERTEXT(N)`.
 */
object VaultSeal {
    private val MAGIC = byteArrayOf(
        'K'.code.toByte(),
        'L'.code.toByte(),
        'B'.code.toByte(),
        'S'.code.toByte(),
        '1'.code.toByte(),
    )
    private const val NONCE_BYTES = 12
    private const val TAG_BYTES = 16
    private const val TAG_BITS = 128
    private const val KEY_BYTES = 32
    private val RANDOM = SecureRandom()

    fun open(
        sealedFile: File,
        storeFile: File,
        wrappedKeyFile: File,
        protector: KeyProtector,
    ) {
        if (!sealedFile.exists()) return

        // Crash recovery parity with Seal.cs & Seal.swift: if plaintext store is newer
        // than or equal to the seal (unclean exit), retain the newer store and drop stale seal.
        if (storeFile.exists() && storeFile.lastModified() >= sealedFile.lastModified()) {
            sealedFile.delete()
            return
        }

        val key = loadOrCreateKey(wrappedKeyFile, protector)
        try {
            openWithKey(sealedFile, storeFile, key)
        } finally {
            Arrays.fill(key, 0)
        }
    }

    /**
     * [open] with an already unwrapped graph key (see [loadOrCreateKey]); the caller owns and
     * clears [key]. Lets `VaultController` keep the key for the unlocked session, so sealing on
     * screen-off does not need the Keystore key, which is unusable once the device locks.
     */
    fun openWithKey(
        sealedFile: File,
        storeFile: File,
        key: ByteArray,
    ) {
        if (!sealedFile.exists()) return
        if (storeFile.exists() && storeFile.lastModified() >= sealedFile.lastModified()) {
            sealedFile.delete()
            return
        }

        var plain: ByteArray? = null
        try {
            val blob = sealedFile.readBytes()
            if (blob.size < MAGIC.size + NONCE_BYTES + TAG_BYTES) {
                throw KeyProtectionException("Invalid sealed health graph header.")
            }
            for (i in MAGIC.indices) {
                if (blob[i] != MAGIC[i]) {
                    throw KeyProtectionException("Invalid sealed health graph header.")
                }
            }

            val nonce = blob.copyOfRange(MAGIC.size, MAGIC.size + NONCE_BYTES)
            val tag = blob.copyOfRange(MAGIC.size + NONCE_BYTES, MAGIC.size + NONCE_BYTES + TAG_BYTES)
            val cipherBytes = blob.copyOfRange(MAGIC.size + NONCE_BYTES + TAG_BYTES, blob.size)
            val combined = ByteArray(cipherBytes.size + tag.size)
            System.arraycopy(cipherBytes, 0, combined, 0, cipherBytes.size)
            System.arraycopy(tag, 0, combined, cipherBytes.size, tag.size)

            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(
                Cipher.DECRYPT_MODE,
                SecretKeySpec(key, "AES"),
                GCMParameterSpec(TAG_BITS, nonce),
            )
            plain = cipher.doFinal(combined)

            writeAtomic(storeFile, plain)
            sealedFile.delete()
        } catch (ex: GeneralSecurityException) {
            throw ex
        } finally {
            plain?.let { Arrays.fill(it, 0) }
        }
    }

    fun close(
        storeFile: File,
        sealedFile: File,
        wrappedKeyFile: File,
        protector: KeyProtector,
    ) {
        if (!storeFile.exists()) return

        val key = loadOrCreateKey(wrappedKeyFile, protector)
        try {
            closeWithKey(storeFile, sealedFile, key)
        } finally {
            Arrays.fill(key, 0)
        }
    }

    /** [close] with an already unwrapped graph key; the caller owns and clears [key]. */
    fun closeWithKey(
        storeFile: File,
        sealedFile: File,
        key: ByteArray,
    ) {
        if (!storeFile.exists()) return
        require(key.size == KEY_BYTES) { "Graph key must be $KEY_BYTES bytes." }

        val plain = storeFile.readBytes()
        val nonce = ByteArray(NONCE_BYTES).also { RANDOM.nextBytes(it) }
        try {
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(
                Cipher.ENCRYPT_MODE,
                SecretKeySpec(key, "AES"),
                GCMParameterSpec(TAG_BITS, nonce),
            )
            val cipherAndTag = cipher.doFinal(plain)
            val cipherLen = cipherAndTag.size - TAG_BYTES
            val outBuf = ByteArray(MAGIC.size + NONCE_BYTES + TAG_BYTES + cipherLen)
            System.arraycopy(MAGIC, 0, outBuf, 0, MAGIC.size)
            System.arraycopy(nonce, 0, outBuf, MAGIC.size, NONCE_BYTES)
            System.arraycopy(cipherAndTag, cipherLen, outBuf, MAGIC.size + NONCE_BYTES, TAG_BYTES)
            System.arraycopy(cipherAndTag, 0, outBuf, MAGIC.size + NONCE_BYTES + TAG_BYTES, cipherLen)

            writeAtomic(sealedFile, outBuf)
            storeFile.delete()
            deleteAuxiliaryStoreFiles(storeFile)
        } finally {
            Arrays.fill(plain, 0)
        }
    }

    private fun deleteAuxiliaryStoreFiles(storeFile: File) {
        File(storeFile.path + "-wal").delete()
        File(storeFile.path + "-shm").delete()
        File(storeFile.path + ".wal").delete()
    }

    /**
     * Unwraps the graph key (making and wrapping a new one on first use). A key wrapped by an
     * older wrapping key ([KeyProtector.needsRewrap]) is wrapped again with the current one and
     * written back atomically; if that fails, the old wrapping stays and still works.
     */
    fun loadOrCreateKey(wrappedKeyFile: File, protector: KeyProtector): ByteArray {
        if (wrappedKeyFile.exists()) {
            val wrapped = wrappedKeyFile.readBytes()
            val key = protector.unprotect(wrapped)
            if (key.size != KEY_BYTES) {
                Arrays.fill(key, 0)
                throw KeyProtectionException("Unwrapped graph key has invalid length: ${key.size}")
            }
            if (protector.needsRewrap(wrapped)) {
                runCatching { writeAtomic(wrappedKeyFile, protector.protect(key)) }
            }
            return key
        }

        val fresh = ByteArray(KEY_BYTES).also { RANDOM.nextBytes(it) }
        val wrapped = protector.protect(fresh)
        writeAtomic(wrappedKeyFile, wrapped)
        return fresh
    }

    private fun writeAtomic(destination: File, bytes: ByteArray) {
        val target = destination.absoluteFile
        target.parentFile?.mkdirs()
        val tmp = File(target.parentFile, "${target.name}.tmp-${UUID.randomUUID()}")
        try {
            tmp.writeBytes(bytes)
            runCatching {
                Files.move(
                    tmp.toPath(),
                    target.toPath(),
                    StandardCopyOption.REPLACE_EXISTING,
                    StandardCopyOption.ATOMIC_MOVE,
                )
            }.getOrElse {
                Files.move(
                    tmp.toPath(),
                    target.toPath(),
                    StandardCopyOption.REPLACE_EXISTING,
                )
            }
        } finally {
            if (tmp.exists()) {
                tmp.delete()
            }
        }
    }
}
