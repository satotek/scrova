package dev.satotek.scrova.account

import androidx.datastore.core.CorruptionException
import java.io.ByteArrayOutputStream
import javax.crypto.KeyGenerator
import kotlinx.coroutines.runBlocking
import org.junit.Assert.*
import org.junit.Test

class ListenBrainzSerializerTest {
    private val key = KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()
    private val serializer = ListenBrainzSerializer { key }

    @Test fun roundTrip() = runBlocking {
        val original = ListenBrainzSession("test-token", "listener")
        val output = ByteArrayOutputStream()
        serializer.writeTo(original, output)
        assertFalse(output.toString(Charsets.UTF_8.name()).contains(original.token))
        val restored = serializer.readFrom(output.toByteArray().inputStream())!!
        assertEquals(original.token, restored.token)
        assertEquals(original.username, restored.username)
        assertFalse(original.toString().contains(original.token))
    }

    @Test fun clearRoundTrip() = runBlocking {
        val output = ByteArrayOutputStream()
        serializer.writeTo(null, output)
        assertNull(serializer.readFrom(output.toByteArray().inputStream()))
    }

    @Test fun tamperingIsCorruption() = runBlocking {
        val output = ByteArrayOutputStream()
        serializer.writeTo(ListenBrainzSession("test-token", "listener"), output)
        val bytes = output.toByteArray().apply { this[lastIndex] = (last().toInt() xor 1).toByte() }
        try {
            serializer.readFrom(bytes.inputStream())
            fail("Tampered ciphertext must not load")
        } catch (_: CorruptionException) {
        }
    }

    @Test fun lostKeyIsCorruption() = runBlocking {
        val output = ByteArrayOutputStream()
        serializer.writeTo(ListenBrainzSession("test-token", "listener"), output)
        val otherKey = KeyGenerator.getInstance("AES").apply { init(256) }.generateKey()
        try {
            ListenBrainzSerializer { otherKey }.readFrom(output.toByteArray().inputStream())
            fail("A replaced key must not decrypt the session")
        } catch (_: CorruptionException) {
        }
    }
}
