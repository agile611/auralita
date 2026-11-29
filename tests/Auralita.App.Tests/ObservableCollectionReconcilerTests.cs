using System.Collections.Specialized;
using Auralita.App;
using Xunit;

namespace Auralita.App.Tests;

public sealed class ObservableCollectionReconcilerTests
{
    [Fact]
    public void ReconcileLargeInitialListEmitsOneReset()
    {
        var collection = new ResettableObservableCollection<object>();
        var desiredItems = Enumerable.Range(0, 5_839).Select(_ => new object()).ToArray();
        var actions = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, eventArgs) => actions.Add(eventArgs.Action);

        ObservableCollectionReconciler.Reconcile(collection, desiredItems);

        Assert.Equal(desiredItems, collection.ToArray());
        Assert.Equal(new[] { NotifyCollectionChangedAction.Reset }, actions);
    }

    [Fact]
    public void ReconcileAppendRemoveAndAdjacentMoveUsesIncrementalNotifications()
    {
        var first = new object();
        var second = new object();
        var third = new object();
        var fourth = new object();
        var collection = new ResettableObservableCollection<object>();
        collection.ReplaceAll([first, second, third]);

        var actions = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, eventArgs) => actions.Add(eventArgs.Action);

        ObservableCollectionReconciler.Reconcile(collection, [first, second, third, fourth]);
        ObservableCollectionReconciler.Reconcile(collection, [first, third, fourth]);
        ObservableCollectionReconciler.Reconcile(collection, [first, fourth, third]);

        Assert.Equal(new[] { first, fourth, third }, collection.ToArray());
        Assert.Equal(
            new[]
            {
                NotifyCollectionChangedAction.Add,
                NotifyCollectionChangedAction.Remove,
                NotifyCollectionChangedAction.Move
            },
            actions);
    }

    [Fact]
    public void ReconcileSmallReorderEmitsReplaceNotifications()
    {
        var first = new object();
        var second = new object();
        var third = new object();
        var fourth = new object();
        var collection = new ResettableObservableCollection<object>();
        collection.ReplaceAll([first, second, third, fourth]);
        var actions = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, eventArgs) => actions.Add(eventArgs.Action);

        ObservableCollectionReconciler.Reconcile(collection, [first, third, fourth, second]);

        Assert.Equal(new[] { first, third, fourth, second }, collection.ToArray());
        Assert.Equal(
            new[]
            {
                NotifyCollectionChangedAction.Replace,
                NotifyCollectionChangedAction.Replace,
                NotifyCollectionChangedAction.Replace
            },
            actions);
    }

    [Fact]
    public void ReconcileLargeReplacementEmitsOneReset()
    {
        var collection = new ResettableObservableCollection<object>();
        collection.ReplaceAll(Enumerable.Range(0, 40).Select(_ => new object()).ToArray());
        var desiredItems = Enumerable.Range(0, 40).Select(_ => new object()).ToArray();
        var actions = new List<NotifyCollectionChangedAction>();
        collection.CollectionChanged += (_, eventArgs) => actions.Add(eventArgs.Action);

        ObservableCollectionReconciler.Reconcile(collection, desiredItems);

        Assert.Equal(desiredItems, collection.ToArray());
        Assert.Equal(new[] { NotifyCollectionChangedAction.Reset }, actions);
    }
}
