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
}
