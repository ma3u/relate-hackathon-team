package red.mabu.klarbefund.healthgraph

import org.junit.Assert.assertArrayEquals
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertTrue
import org.junit.Assert.fail
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.io.File
import java.security.GeneralSecurityException
import java.security.SecureRandom
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.spec.GCMParameterSpec

internal class InMemoryTestKeyProtector : KeyProtector {
    private val key: SecretKey = KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()
    private val rng = SecureRandom()

    override val backendName: String = "Test Ephemeral AES-256-GCM"

    override fun protect(plaintext: ByteArray): ByteArray {
        val iv = ByteArray(12).also { rng.nextBytes(it) }
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.ENCRYPT_MODE, key, GCMParameterSpec(128, iv))
        val enc = cipher.doFinal(plaintext)
        return iv + enc
    }

    override fun unprotect(protectedBlob: ByteArray): ByteArray {
        val iv = protectedBlob.copyOfRange(0, 12)
        val enc = protectedBlob.copyOfRange(12, protectedBlob.size)
        val cipher = Cipher.getInstance("AES/GCM/NoPadding")
        cipher.init(Cipher.DECRYPT_MODE, key, GCMParameterSpec(128, iv))
        return cipher.doFinal(enc)
    }
}

/**
 * Marks blobs with a version byte (1 = an older wrapping key, 2 = the current one) like the
 * Keystore protector's "KBA1"/"KBA2", and can act as a locked device (the key is unusable).
 */
internal class VersionedTestKeyProtector : KeyProtector {
    private val inner = InMemoryTestKeyProtector()
    var writeLegacy = false
    var deviceLocked = false

    override val backendName: String = "Test versioned AES-256-GCM"

    override fun protect(plaintext: ByteArray): ByteArray {
        if (deviceLocked) throw KeyProtectionException("Wrapping key unusable while the device is locked")
        return byteArrayOf((if (writeLegacy) 1 else 2).toByte()) + inner.protect(plaintext)
    }

    override fun unprotect(protectedBlob: ByteArray): ByteArray {
        if (deviceLocked) throw KeyProtectionException("Wrapping key unusable while the device is locked")
        return inner.unprotect(protectedBlob.copyOfRange(1, protectedBlob.size))
    }

    override fun needsRewrap(protectedBlob: ByteArray): Boolean =
        protectedBlob.isNotEmpty() && protectedBlob[0] == 1.toByte()
}

class VaultSealTest {
    @get:Rule
    val tempFolder = TemporaryFolder()

    @Test
    fun closeAndOpenRoundTripUsesKlbs1AndDeletesPlaintextAndWal() {
        val dir = tempFolder.newFolder("vault-roundtrip")
        val paths = VaultPaths(dir)
        val protector = InMemoryTestKeyProtector()
        val sample = "RELATE_SYNTHETIC_GRAPH_BYTES_v1_\u00e4\u00f6\u00fc".toByteArray(Charsets.UTF_8)

        paths.ensureBaseDir()
        paths.storeFile.writeBytes(sample)
        val walFile = File(paths.storeFile.path + "-wal").apply { writeText("wal") }
        val shmFile = File(paths.storeFile.path + "-shm").apply { writeText("shm") }

        VaultSeal.close(paths.storeFile, paths.sealedFile, paths.wrappedKeyFile, protector)

        assertFalse(paths.storeFile.exists())
        assertFalse(walFile.exists())
        assertFalse(shmFile.exists())
        assertTrue(paths.sealedFile.exists())
        assertTrue(paths.wrappedKeyFile.exists())

        val sealed = paths.sealedFile.readBytes()
        assertEquals("KLBS1", sealed.copyOfRange(0, 5).toString(Charsets.US_ASCII))
        assertTrue(sealed.size == 5 + 12 + 16 + sample.size)

        VaultSeal.open(paths.sealedFile, paths.storeFile, paths.wrappedKeyFile, protector)

        assertTrue(paths.storeFile.exists())
        assertFalse(paths.sealedFile.exists())
        assertArrayEquals(sample, paths.storeFile.readBytes())
    }

    @Test
    fun tamperedCiphertextFailsAuthenticationAndLeavesStoreAbsent() {
        val dir = tempFolder.newFolder("vault-tamper")
        val paths = VaultPaths(dir)
        val protector = InMemoryTestKeyProtector()
        paths.ensureBaseDir()
        paths.storeFile.writeBytes("sensitive synthetic graph".toByteArray())

        VaultSeal.close(paths.storeFile, paths.sealedFile, paths.wrappedKeyFile, protector)
        val corrupted = paths.sealedFile.readBytes()
        corrupted[corrupted.size - 3] = (corrupted[corrupted.size - 3].toInt() xor 0xFF).toByte()
        paths.sealedFile.writeBytes(corrupted)

        try {
            VaultSeal.open(paths.sealedFile, paths.storeFile, paths.wrappedKeyFile, protector)
            fail("Expected AEAD/KeyProtection failure on tampered sealed blob")
        } catch (_: GeneralSecurityException) {
            assertFalse(paths.storeFile.exists())
            assertTrue(paths.sealedFile.exists())
        }
    }

    @Test
    fun badHeaderThrowsKeyProtectionException() {
        val dir = tempFolder.newFolder("vault-header")
        val paths = VaultPaths(dir)
        val protector = InMemoryTestKeyProtector()
        paths.ensureBaseDir()
        paths.sealedFile.writeBytes("BADHD".toByteArray() + ByteArray(40))

        try {
            VaultSeal.open(paths.sealedFile, paths.storeFile, paths.wrappedKeyFile, protector)
            fail("Expected KeyProtectionException on bad header")
        } catch (_: KeyProtectionException) {
            // Expected
        }
    }

    @Test
    fun crashRecoveryKeepsNewerPlainStoreAndDeletesStaleSeal() {
        val dir = tempFolder.newFolder("vault-crash")
        val paths = VaultPaths(dir)
        val protector = InMemoryTestKeyProtector()
        paths.ensureBaseDir()

        paths.storeFile.writeBytes("older-version".toByteArray())
        VaultSeal.close(paths.storeFile, paths.sealedFile, paths.wrappedKeyFile, protector)
        assertTrue(paths.sealedFile.setLastModified(1_000_000L))

        val newer = "newer-crash-surviving-graph".toByteArray()
        paths.storeFile.writeBytes(newer)
        assertTrue(paths.storeFile.setLastModified(2_000_000L))

        VaultSeal.open(paths.sealedFile, paths.storeFile, paths.wrappedKeyFile, protector)

        assertFalse(paths.sealedFile.exists())
        assertTrue(paths.storeFile.exists())
        assertArrayEquals(newer, paths.storeFile.readBytes())
    }

    @Test
    fun keyWrappedByAnOlderWrappingKeyIsRewrappedOnOpenWithoutLosingData() {
        val paths = VaultPaths(tempFolder.newFolder("vault-rewrap"))
        val protector = VersionedTestKeyProtector().apply { writeLegacy = true }
        val sample = "RELATE_SYNTHETIC_GRAPH_BYTES_rewrap".toByteArray(Charsets.UTF_8)

        paths.ensureBaseDir()
        paths.storeFile.writeBytes(sample)
        VaultSeal.close(paths.storeFile, paths.sealedFile, paths.wrappedKeyFile, protector)
        assertEquals(1, paths.wrappedKeyFile.readBytes()[0].toInt())

        // An update brings the new wrapping key: the old blob still opens and is wrapped again
        protector.writeLegacy = false
        VaultSeal.open(paths.sealedFile, paths.storeFile, paths.wrappedKeyFile, protector)
        assertArrayEquals(sample, paths.storeFile.readBytes())
        assertEquals(2, paths.wrappedKeyFile.readBytes()[0].toInt())

        VaultSeal.close(paths.storeFile, paths.sealedFile, paths.wrappedKeyFile, protector)
        VaultSeal.open(paths.sealedFile, paths.storeFile, paths.wrappedKeyFile, protector)
        assertArrayEquals(sample, paths.storeFile.readBytes())
    }

    @Test
    fun closeWithKeySealsWhileTheWrappingKeyIsUnusable() {
        val paths = VaultPaths(tempFolder.newFolder("vault-locked-device"))
        val protector = VersionedTestKeyProtector()
        val sample = "RELATE_SYNTHETIC_GRAPH_BYTES_locked".toByteArray(Charsets.UTF_8)

        paths.ensureBaseDir()
        val key = VaultSeal.loadOrCreateKey(paths.wrappedKeyFile, protector)
        paths.storeFile.writeBytes(sample)

        protector.deviceLocked = true
        VaultSeal.closeWithKey(paths.storeFile, paths.sealedFile, key)
        assertFalse(paths.storeFile.exists())
        assertTrue(paths.sealedFile.exists())

        protector.deviceLocked = false
        VaultSeal.open(paths.sealedFile, paths.storeFile, paths.wrappedKeyFile, protector)
        assertArrayEquals(sample, paths.storeFile.readBytes())
    }
}
