package dev.satotek.scrova.settings

import android.content.SharedPreferences
import org.junit.Assert.*
import org.junit.Test
import uniffi.scrova_core.ScrobbleRules

class ScrobbleTimingTest {
    private val preferences = FakeSharedPreferences()

    @Test fun defaultsToLastfmRule() {
        val rules = ScrobbleTiming.load(preferences)
        assertEquals(50, rules.percent.toInt())
        assertTrue(rules.capAtFourMinutes)
        assertEquals(listOf(50, 60, 70, 80, 90), ScrobbleTiming.percentChoices)
    }

    @Test fun savesAndLoadsRules() {
        ScrobbleTiming.save(preferences, ScrobbleRules(80u.toUByte(), false))
        val rules = ScrobbleTiming.load(preferences)
        assertEquals(80, rules.percent.toInt())
        assertFalse(rules.capAtFourMinutes)
    }

    @Test fun clampsStoredPercent() {
        preferences.edit().putInt("scrobblePercent", 10).apply()
        assertEquals(50, ScrobbleTiming.load(preferences).percent.toInt())
        ScrobbleTiming.save(preferences, ScrobbleRules(100u.toUByte(), true))
        assertEquals(90, ScrobbleTiming.load(preferences).percent.toInt())
    }

    private class FakeSharedPreferences : SharedPreferences {
        private val values = mutableMapOf<String, Any?>()

        override fun getAll(): MutableMap<String, *> = values.toMutableMap()

        override fun getString(key: String, defValue: String?): String? =
            values[key] as? String ?: defValue

        override fun getStringSet(key: String, defValues: MutableSet<String>?): MutableSet<String>? =
            defValues

        override fun getInt(key: String, defValue: Int): Int =
            values[key] as? Int ?: defValue

        override fun getLong(key: String, defValue: Long): Long =
            values[key] as? Long ?: defValue

        override fun getFloat(key: String, defValue: Float): Float =
            values[key] as? Float ?: defValue

        override fun getBoolean(key: String, defValue: Boolean): Boolean =
            values[key] as? Boolean ?: defValue

        override fun contains(key: String): Boolean = values.containsKey(key)

        override fun edit(): SharedPreferences.Editor = Editor()

        override fun registerOnSharedPreferenceChangeListener(
            listener: SharedPreferences.OnSharedPreferenceChangeListener?,
        ) = Unit

        override fun unregisterOnSharedPreferenceChangeListener(
            listener: SharedPreferences.OnSharedPreferenceChangeListener?,
        ) = Unit

        private inner class Editor : SharedPreferences.Editor {
            private val pending = mutableMapOf<String, Any?>()
            private var clear = false

            override fun putString(key: String, value: String?): SharedPreferences.Editor =
                apply { pending[key] = value }

            override fun putStringSet(
                key: String,
                values: MutableSet<String>?,
            ): SharedPreferences.Editor = apply { pending[key] = values }

            override fun putInt(key: String, value: Int): SharedPreferences.Editor =
                apply { pending[key] = value }

            override fun putLong(key: String, value: Long): SharedPreferences.Editor =
                apply { pending[key] = value }

            override fun putFloat(key: String, value: Float): SharedPreferences.Editor =
                apply { pending[key] = value }

            override fun putBoolean(key: String, value: Boolean): SharedPreferences.Editor =
                apply { pending[key] = value }

            override fun remove(key: String): SharedPreferences.Editor =
                apply { pending[key] = null }

            override fun clear(): SharedPreferences.Editor = apply { clear = true }

            override fun commit(): Boolean {
                apply()
                return true
            }

            override fun apply() {
                if (clear) values.clear()
                for ((key, value) in pending) {
                    if (value == null) values.remove(key) else values[key] = value
                }
            }
        }
    }
}
