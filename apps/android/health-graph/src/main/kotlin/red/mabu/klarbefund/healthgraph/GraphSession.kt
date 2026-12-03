package red.mabu.klarbefund.healthgraph

import red.mabu.klarbefund.relate.RelateConnection
import red.mabu.klarbefund.relate.RelateDatabase
import java.io.Closeable

interface GraphSession : Closeable {
    fun query(cypher: String, params: Map<String, Any?>? = null): List<Map<String, Any?>>
    fun <T> transaction(block: (GraphSession) -> T): T
    fun checkpoint()
}

fun interface GraphSessionFactory {
    fun open(path: String, readOnly: Boolean): GraphSession
}

class RelateGraphSession(
    private val database: RelateDatabase,
    private val connection: RelateConnection,
) : GraphSession {
    override fun query(cypher: String, params: Map<String, Any?>?): List<Map<String, Any?>> =
        connection.query(cypher, params)

    override fun <T> transaction(block: (GraphSession) -> T): T =
        connection.transaction { txConn ->
            val txSession = object : GraphSession {
                override fun query(cypher: String, params: Map<String, Any?>?): List<Map<String, Any?>> =
                    txConn.query(cypher, params)

                override fun <T> transaction(block: (GraphSession) -> T): T = block(this)

                override fun checkpoint() {
                    database.checkpoint()
                }

                override fun close() = Unit
            }
            block(txSession)
        }

    override fun checkpoint() {
        database.checkpoint()
    }

    override fun close() {
        var firstError: Throwable? = null
        try {
            connection.close()
        } catch (t: Throwable) {
            firstError = t
        }
        try {
            database.close()
        } catch (t: Throwable) {
            if (firstError == null) firstError = t else firstError.addSuppressed(t)
        }
        if (firstError != null) throw firstError
    }
}

object RelateGraphSessionFactory : GraphSessionFactory {
    override fun open(path: String, readOnly: Boolean): GraphSession {
        val db = if (readOnly) RelateDatabase.openReadOnly(path) else RelateDatabase.open(path)
        return try {
            RelateGraphSession(db, db.connect())
        } catch (t: Throwable) {
            runCatching { db.close() }
            throw t
        }
    }
}
