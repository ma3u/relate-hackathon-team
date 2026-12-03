package red.mabu.klarbefund.healthgraph

import java.io.File

/**
 * Resolves private storage paths for the encrypted Relate graph vault (`health.rl` <->
 * `health.rl.sealed`), wrapped 256-bit DEK (`health.key.protected`), and pairing material.
 */
class VaultPaths(baseDirectory: File) {
    val baseDir: File = baseDirectory.absoluteFile
    val storeFile: File = File(baseDir, "health.rl")
    val sealedFile: File = File(baseDir, "health.rl.sealed")
    val wrappedKeyFile: File = File(baseDir, "health.key.protected")
    val pairingDir: File = File(baseDir, "pairing")
    val snapshotDir: File = File(baseDir, "Snapshot")
    val inboxDir: File = File(baseDir, "Inbox")

    fun ensureBaseDir() {
        baseDir.mkdirs()
    }

    fun cleanupTransientDirs() {
        snapshotDir.deleteRecursively()
        inboxDir.deleteRecursively()
    }
}
