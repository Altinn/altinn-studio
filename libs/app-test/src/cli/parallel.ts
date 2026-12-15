/** Runs `work` on each item, at most `limit` at a time, and returns the results in the order of the items. */
export async function inParallel<T, R>(
  items: T[],
  limit: number,
  work: (item: T) => Promise<R>,
): Promise<R[]> {
  if (!(limit >= 1)) {
    throw new Error(`inParallel needs a limit of at least 1, not ${limit}`);
  }
  const results: R[] = new Array(items.length);
  let next = 0;
  const worker = async () => {
    for (let index = next++; index < items.length; index = next++) {
      results[index] = await work(items[index]);
    }
  };
  await Promise.all(Array.from({ length: Math.min(limit, items.length) }, worker));
  return results;
}
