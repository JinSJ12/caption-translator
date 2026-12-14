package app.caption

import android.content.Context
import org.json.JSONArray
import org.json.JSONObject

/**
 * 번역기가 자주 틀리게 옮기는 게임·밈 용어를 바로잡습니다 (assets/glossary.json).
 *
 * 번역문에 알려진 오역이 있고 원문에 그 용어가 실제로 있을 때만 정답으로 바꿉니다.
 * 정상 번역이 망가지지 않도록 다음 조건을 둡니다.
 * - 한 글자짜리 원문 용어와 오역은 쓰지 않습니다. 다른 말의 일부에 걸리기 쉽습니다.
 * - 이미 정답으로 옮긴 부분은 건드리지 않고, 바꾼 결과를 다시 바꾸지 않습니다.
 * - 어떤 항목의 정답과 완전히 같은 말은 오역으로 보지 않습니다.
 * - 영문 용어는 단어 전체가 같을 때만 인정합니다.
 */
class Glossary private constructor(private val entries: List<Entry>) {
    private class Entry(
        val ko: String,
        val zh: String,
        val koTerms: List<String>,
        val zhTerms: List<String>,
        val wrongKo: List<String>,
        val wrongZh: List<String>,
    )

    private class Fix(val wrong: String, val correct: String)

    /** replacement가 null이면 find를 그대로 지키고, 아니면 replacement로 바꿉니다. */
    private class Step(val find: String, val replacement: String?)

    // 어떤 항목의 정답인 말 전체
    private val correctKo = entries.map { it.ko }.toSet()
    private val correctZh = entries.map { it.zh }.toSet()

    fun fix(source: String, translated: String, direction: Direction): String {
        // 용어집은 한중 항목만 있어, 영어가 낀 방향에는 적용하지 않습니다.
        if (direction != Direction.ZH_KO && direction != Direction.KO_ZH) return translated
        val toKorean = direction == Direction.ZH_KO
        val allCorrect = if (toKorean) correctKo else correctZh
        val fixes = entries.flatMap { entry ->
            val sourceTerms = if (toKorean) entry.zhTerms else entry.koTerms
            val correct = if (toKorean) entry.ko else entry.zh
            val wrongs = if (toKorean) entry.wrongKo else entry.wrongZh
            if (sourceTerms.none { pattern(it).containsMatchIn(source) }) emptyList()
            // 다른 항목의 정답과 완전히 같은 말은 오역으로 보지 않습니다. 자신의 정답도 포함됩니다.
            else wrongs.filter { it !in allCorrect }.map { Fix(it, correct) }
        }
        if (fixes.isEmpty()) return translated

        // 확정한 부분은 본문에 나오지 않는 임시 문자 하나로 가려 둡니다.
        val held = mutableListOf<String>()
        fun hold(value: String): String {
            held.add(value)
            return (FIRST_PLACEHOLDER + held.size - 1).toChar().toString()
        }

        // 정답 보호와 오역 교정을 한 목록에서 긴 것부터 처리합니다. 길이가 같으면 보호가 먼저입니다.
        // 그래야 정답을 포함한 긴 오역(假拆除)은 고치고, 오역을 포함한 긴 정답(传送点)은 지킵니다.
        val steps = fixes.map { it.correct }.distinct().map { Step(it, null) } +
            fixes.map { Step(it.wrong, it.correct) }
        val ordered = steps.sortedWith(
            compareByDescending<Step> { it.find.length }.thenBy { it.replacement != null }
        )

        var text = translated
        ordered.forEach { step ->
            val replacement = step.replacement
            text = if (replacement == null) {
                Regex(Regex.escape(step.find)).replace(text) { hold(it.value) }
            } else {
                pattern(step.find).replace(text) { hold(replacement) }
            }
        }
        return buildString {
            text.forEach { char ->
                val index = char.code - FIRST_PLACEHOLDER
                if (index in held.indices) append(held[index]) else append(char)
            }
        }
    }

    private fun pattern(term: String): Regex =
        if (term.all { it.code < 128 }) {
            Regex("(?<![A-Za-z0-9])${Regex.escape(term)}(?![A-Za-z0-9])", RegexOption.IGNORE_CASE)
        } else {
            Regex(Regex.escape(term))
        }

    companion object {
        private const val FIRST_PLACEHOLDER = 0xE000 // 사용자 정의 영역
        private const val MIN_LENGTH = 2

        /** 파일을 읽지 못하면 아무것도 바꾸지 않는 빈 용어집을 돌려줍니다. */
        fun load(context: Context): Glossary {
            val entries = runCatching {
                val text = context.assets.open("glossary.json").bufferedReader().use { it.readText() }
                val array = JSONArray(text.removePrefix("﻿"))
                List(array.length()) { entry(array.getJSONObject(it)) }
            }.getOrDefault(emptyList())
            return Glossary(entries)
        }

        private fun entry(item: JSONObject): Entry {
            val ko = item.getString("ko")
            val zh = item.getString("zh")
            fun usable(words: List<String>) = words.filter { it.length >= MIN_LENGTH }
            return Entry(
                ko = ko,
                zh = zh,
                koTerms = usable(listOf(ko) + strings(item, "ko_alt")),
                zhTerms = usable(listOf(zh) + strings(item, "zh_alt")),
                wrongKo = usable(strings(item, "wrong_ko")),
                wrongZh = usable(strings(item, "wrong_zh")),
            )
        }

        private fun strings(item: JSONObject, name: String): List<String> {
            val array = item.optJSONArray(name) ?: return emptyList()
            return List(array.length()) { array.getString(it) }
        }
    }
}
