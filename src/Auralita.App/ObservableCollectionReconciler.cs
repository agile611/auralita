namespace Auralita.App;

internal static class ObservableCollectionReconciler
{
    private const int MaxIncrementalChangeCount = 16;

    public static void Reconcile<T>(
        ResettableObservableCollection<T> collection,
        IReadOnlyList<T> desiredItems)
        where T : class
    {
        if (collection.SequenceEqual(desiredItems))
        {
            return;
        }

        var prefix = 0;
        while (prefix < collection.Count &&
               prefix < desiredItems.Count &&
               ReferenceEquals(collection[prefix], desiredItems[prefix]))
        {
            prefix++;
        }

        var oldEnd = collection.Count;
        var newEnd = desiredItems.Count;
        while (oldEnd > prefix &&
               newEnd > prefix &&
               ReferenceEquals(collection[oldEnd - 1], desiredItems[newEnd - 1]))
        {
            oldEnd--;
            newEnd--;
        }

        var oldMiddleCount = oldEnd - prefix;
        var newMiddleCount = newEnd - prefix;

        if (oldMiddleCount == 0 && newMiddleCount <= MaxIncrementalChangeCount)
        {
            for (var index = prefix; index < newEnd; index++)
            {
                collection.Insert(index, desiredItems[index]);
            }

            return;
        }

        if (newMiddleCount == 0 && oldMiddleCount <= MaxIncrementalChangeCount)
        {
            for (var index = 0; index < oldMiddleCount; index++)
            {
                collection.RemoveAt(prefix);
            }

            return;
        }

        if (oldMiddleCount == 2 &&
            newMiddleCount == 2 &&
            ReferenceEquals(collection[prefix], desiredItems[prefix + 1]) &&
            ReferenceEquals(collection[prefix + 1], desiredItems[prefix]))
        {
            collection.Move(prefix + 1, prefix);
            return;
        }

        if (oldMiddleCount == newMiddleCount &&
            oldMiddleCount <= MaxIncrementalChangeCount)
        {
            for (var index = 0; index < oldMiddleCount; index++)
            {
                collection[prefix + index] = desiredItems[prefix + index];
            }

            return;
        }

        collection.ReplaceAll(desiredItems);
    }
}
