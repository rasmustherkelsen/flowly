using Flowly.Transport;

namespace Flowly.Tests.Transport;

public class AsyncEventHandlerListTests
{
    public class Add
    {
        [Fact]
        public void AddsHandlersInOrder()
        {
            var asyncEventHandlerList = new AsyncEventHandlerList<Action>();
            Action first = () => { };
            Action second = () => { };

            asyncEventHandlerList.Add(first);
            asyncEventHandlerList.Add(second);

            Assert.Equal([first, second], asyncEventHandlerList.Snapshot);
        }

        [Fact]
        public void WithNull_DoesNothing()
        {
            var asyncEventHandlerList = new AsyncEventHandlerList<Action>();

            asyncEventHandlerList.Add(null);

            Assert.Empty(asyncEventHandlerList.Snapshot);
        }
    }

    public class Remove
    {
        [Fact]
        public void RemovesMatchingHandlerWithoutMutatingPreviousSnapshot()
        {
            var asyncEventHandlerList = new AsyncEventHandlerList<Action>();
            Action first = () => { };
            Action second = () => { };
            asyncEventHandlerList.Add(first);
            asyncEventHandlerList.Add(second);
            var previousSnapshot = asyncEventHandlerList.Snapshot;

            asyncEventHandlerList.Remove(first);

            Assert.Equal([first, second], previousSnapshot);
            Assert.Equal([second], asyncEventHandlerList.Snapshot);
        }

        [Fact]
        public void WhenRemovingLastHandler_ReturnsEmptySnapshot()
        {
            var asyncEventHandlerList = new AsyncEventHandlerList<Action>();
            Action handler = () => { };
            asyncEventHandlerList.Add(handler);

            asyncEventHandlerList.Remove(handler);

            Assert.Empty(asyncEventHandlerList.Snapshot);
        }

        [Fact]
        public void WhenHandlerIsNotPresent_LeavesSnapshotUnchanged()
        {
            var asyncEventHandlerList = new AsyncEventHandlerList<Action>();
            Action present = () => { };
            Action missing = () => { };
            asyncEventHandlerList.Add(present);

            asyncEventHandlerList.Remove(missing);

            Assert.Equal([present], asyncEventHandlerList.Snapshot);
        }
    }
}
