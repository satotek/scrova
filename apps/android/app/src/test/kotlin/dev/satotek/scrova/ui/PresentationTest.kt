package dev.satotek.scrova.ui

import org.junit.Assert.*
import org.junit.Test

class PresentationTest {
    @Test fun historyDayLabelsUseLocalDates() {
        val today = java.time.LocalDate.of(2026, 10, 25)
        val english = DayLabels("Today", "Yesterday", "EEE, MMM d", "EEE, MMM d, yyyy")
        assertEquals("Today", historyDayLabel(today, english, today))
        assertEquals("Yesterday", historyDayLabel(today.minusDays(1), english, today))
        assertEquals("Sun, Oct 18", historyDayLabel(today.minusDays(7), english, today, java.util.Locale.US))
        assertTrue(historyDayLabel(today.minusYears(1), english, today).contains("2025"))
        val japanese = DayLabels("今日", "昨日", "M月d日(EEE)", "yyyy年M月d日(EEE)")
        assertEquals("10月18日(日)", historyDayLabel(today.minusDays(7), japanese, today, java.util.Locale.JAPAN))
        assertEquals("2025年10月25日(土)", historyDayLabel(today.minusYears(1), japanese, today, java.util.Locale.JAPAN))
    }
    @Test fun markdownPreservesWrappedBulletsAndLinks() {
        val blocks = markdownBlocks("# Privacy\n\nLast updated: today\n\n- **Music.** First line\n  continued [link](https://example.com).\n- Another item\n\n## Contact\n\nWrite here.")
        assertEquals(6, blocks.size)
        assertEquals(1, blocks.first().heading)
        assertEquals("Last updated: today", blocks[1].text)
        assertTrue(blocks[2].bullet)
        assertEquals("**Music.** First line continued [link](https://example.com).", blocks[2].text)
        assertEquals(2, blocks[4].heading)
        assertEquals("Write here.", blocks.last().text)
    }

    @Test fun lastfmLinksEncodeEachSegment() {
        assertEquals("https://www.last.fm/music/AC%2FDC/_/A%20%26%20B%3F", lastfmTrackUrl("AC/DC", "A & B?"))
        assertEquals("https://www.last.fm/user/name%20%2F%20%2B", lastfmProfileUrl("name / +"))
    }
}
