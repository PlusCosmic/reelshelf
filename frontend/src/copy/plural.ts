/**
 * "1 clip", "3 clips", "1,189 clips": the count followed by the word that fits it. The count is written the way
 * the reader's own locale writes numbers, thousands separators included, like every other count on the site.
 */
export function plural(count: number, one: string, many: string) {
  return `${count.toLocaleString()} ${count === 1 ? one : many}`;
}
