package dev.satotek.scrova.account

import android.content.Context
import android.util.Log
import dev.satotek.scrova.sync.FlushScheduler
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import uniffi.scrova_ffi.Scrova
import uniffi.scrova_ffi.ScrovaException

sealed interface ListenBrainzState {
    data object Disconnected : ListenBrainzState
    data object Connecting : ListenBrainzState
    data class Connected(val username: String) : ListenBrainzState
}

enum class ListenBrainzConnectError {
    InvalidToken,
    Unreachable,
}

enum class ListenBrainzNotice {
    TokenRejected,
}

class ListenBrainzConnection(context: Context, private val scrova: Scrova, private val store: SessionStore) {
    private val context = context.applicationContext
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private val gate = Mutex()
    private var validation: Job? = null
    private val mutableState = MutableStateFlow<ListenBrainzState>(ListenBrainzState.Disconnected)
    val state: StateFlow<ListenBrainzState> = mutableState.asStateFlow()
    private val mutableConnectError = MutableStateFlow<ListenBrainzConnectError?>(null)
    val connectError: StateFlow<ListenBrainzConnectError?> = mutableConnectError.asStateFlow()
    private val mutableNotice = MutableStateFlow<ListenBrainzNotice?>(null)
    val notice: StateFlow<ListenBrainzNotice?> = mutableNotice.asStateFlow()

    fun connect(token: String) {
        if (validation?.isActive == true || mutableState.value is ListenBrainzState.Connected) return
        mutableNotice.value = null
        mutableConnectError.value = null
        mutableState.value = ListenBrainzState.Connecting
        val candidate = token.trim()
        validation = scope.launch {
            try {
                val account = scrova.validateListenbrainzToken(candidate)
                val caller = currentCoroutineContext()
                // DataStore may finish its atomic write after cancellation.
                // Complete or undo that write before disconnect can clear it.
                withContext(NonCancellable) {
                    gate.withLock {
                        if (!caller.isActive) return@withLock
                        store.saveListenBrainz(ListenBrainzSession(candidate, account.username))
                        if (!caller.isActive) {
                            store.clearListenBrainz()
                        } else {
                            scrova.setListenbrainzToken(candidate)
                            mutableState.value = ListenBrainzState.Connected(account.username)
                            mutableNotice.value = null
                        }
                    }
                }
                if (caller.isActive) FlushScheduler.flushSoon(context)
            } catch (_: ScrovaException.ListenBrainzTokenInvalid) {
                fail(ListenBrainzConnectError.InvalidToken)
            } catch (_: ScrovaException.Network) {
                fail(ListenBrainzConnectError.Unreachable)
            } catch (_: ScrovaException.ListenBrainz) {
                fail(ListenBrainzConnectError.Unreachable)
            } catch (error: CancellationException) {
                throw error
            } catch (error: Exception) {
                // ScrovaException messages carry API error text, never credentials.
                Log.w(TAG, "ListenBrainz validation failed: ${error.javaClass.simpleName}: ${error.message}")
                fail(ListenBrainzConnectError.Unreachable)
            }
        }
    }

    private fun fail(error: ListenBrainzConnectError) {
        mutableState.value = ListenBrainzState.Disconnected
        mutableConnectError.value = error
    }

    fun clearConnectError() {
        mutableConnectError.value = null
    }

    suspend fun disconnect() {
        validation?.cancel()
        validation = null
        gate.withLock {
            scrova.setListenbrainzToken(null)
            mutableState.value = ListenBrainzState.Disconnected
            mutableConnectError.value = null
            mutableNotice.value = null
            store.clearListenBrainz()
        }
    }

    /**
     * Rust forgot a token ListenBrainz rejected. Clear the saved copy and leave
     * a notice so the user knows to paste a new one.
     */
    suspend fun handleTokenRejected() {
        withContext(NonCancellable) {
            gate.withLock {
                // A flush that started before the user connected a new token
                // must not wipe that replacement.
                if (scrova.isListenbrainzConnected()) return@withLock
                scrova.setListenbrainzToken(null)
                store.clearListenBrainz()
                if (mutableState.value !is ListenBrainzState.Connecting) {
                    mutableState.value = ListenBrainzState.Disconnected
                }
                mutableConnectError.value = null
                mutableNotice.value = ListenBrainzNotice.TokenRejected
            }
        }
    }

    suspend fun restore() {
        gate.withLock {
            if (validation?.isActive == true) return
            val session = store.loadListenBrainz()
            scrova.setListenbrainzToken(session?.token)
            mutableState.value = session?.let { ListenBrainzState.Connected(it.username) } ?: ListenBrainzState.Disconnected
        }
    }
}

private const val TAG = "ScrovaListenBrainz"
