package red.mabu.klarbefund

import android.app.Application
import red.mabu.klarbefund.healthgraph.AndroidKeystoreProtector
import red.mabu.klarbefund.healthgraph.VaultController
import red.mabu.klarbefund.healthgraph.VaultPaths
import red.mabu.klarbefund.sync.PairingStorage
import red.mabu.klarbefund.sync.SyncManager
import java.io.File

/**
 * Owns the one [VaultController] (Relate handle + plaintext `health.rl` while unlocked) and the
 * one [SyncManager] of the process, so a configuration change (rotation, theme, font size) that
 * recreates [MainActivity] reuses them instead of opening a second controller over the same files.
 * Sealing stays with [red.mabu.klarbefund.healthgraph.VaultLifecycleObserver] on each Activity.
 */
class KlarbefundApplication : Application() {
    private val vaultPaths: VaultPaths by lazy { VaultPaths(File(filesDir, "health-vault")) }
    private val keyProtector: AndroidKeystoreProtector by lazy { AndroidKeystoreProtector() }

    val vaultController: VaultController by lazy {
        VaultController(
            paths = vaultPaths,
            keyProtector = keyProtector,
            requireUnlockGate = true,
        )
    }

    val syncManager: SyncManager by lazy {
        SyncManager(
            vaultController = vaultController,
            storage = PairingStorage(vaultPaths.pairingDir, keyProtector),
        )
    }
}
