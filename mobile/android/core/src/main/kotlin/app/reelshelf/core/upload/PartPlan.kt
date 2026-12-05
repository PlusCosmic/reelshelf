package app.reelshelf.core.upload

import kotlin.math.min

/** The byte ranges of a multipart upload's parts, numbered from 1. */
object PartPlan {
    fun range(item: UploadItem, number: Int): LongRange {
        val partSize = item.partSize ?: item.sizeBytes
        val start = (number - 1).toLong() * partSize
        val end = min(start + partSize, item.sizeBytes)
        return start until end
    }

    fun length(item: UploadItem, number: Int): Long = range(item, number).let { it.last - it.first + 1 }

    /** Parts not sent yet, in order. */
    fun pending(item: UploadItem): List<Int> = (1..(item.partCount ?: 0)).filter { it !in item.parts }

    fun sentBytes(item: UploadItem): Long = item.parts.keys.sumOf { length(item, it) }
}
