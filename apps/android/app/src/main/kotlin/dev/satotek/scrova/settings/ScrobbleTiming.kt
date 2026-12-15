package dev.satotek.scrova.settings

import android.content.Context
import android.content.SharedPreferences
import uniffi.scrova_core.ScrobbleRules

/**
 * The saved scrobble timing. Stored in SharedPreferences and handed to Rust at
 * launch; Rust owns the rule itself and clamps anything out of range.
 */
object ScrobbleTiming {
    /**
     * Mirrors `ScrobbleRules::MIN_PERCENT` / `MAX_PERCENT` in scrova-core;
     * UniFFI does not export associated constants.
     */
    const val MIN_PERCENT = 50
    const val MAX_PERCENT = 90

    val percentChoices: List<Int> = (MIN_PERCENT..MAX_PERCENT step 10).toList()

    private const val PREFERENCES = "scrova_settings"
    private const val PERCENT_KEY = "scrobblePercent"
    private const val CAP_KEY = "scrobbleCapAtFourMinutes"

    fun load(context: Context): ScrobbleRules = load(preferences(context))

    fun save(context: Context, rules: ScrobbleRules) = save(preferences(context), rules)

    internal fun load(preferences: SharedPreferences): ScrobbleRules = rules(
        percent = preferences.getInt(PERCENT_KEY, MIN_PERCENT),
        capAtFourMinutes = preferences.getBoolean(CAP_KEY, true),
    )

    internal fun save(preferences: SharedPreferences, rules: ScrobbleRules) {
        preferences.edit()
            .putInt(PERCENT_KEY, rules.percent.toInt())
            .putBoolean(CAP_KEY, rules.capAtFourMinutes)
            .apply()
    }

    internal fun rules(percent: Int, capAtFourMinutes: Boolean): ScrobbleRules = ScrobbleRules(
        percent = percent.coerceIn(MIN_PERCENT, MAX_PERCENT).toUByte(),
        capAtFourMinutes = capAtFourMinutes,
    )

    private fun preferences(context: Context): SharedPreferences =
        context.applicationContext.getSharedPreferences(PREFERENCES, Context.MODE_PRIVATE)
}
