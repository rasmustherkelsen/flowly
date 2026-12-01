using System.Diagnostics;
using Flowly.MessageInfrastructure.Telemetry;

namespace Flowly.Tests.MessageInfrastructure.Telemetry;

public class ActivityOutcomeExtensionsTests
{
    public class MarkSucceeded
    {
        [Fact]
        public void SetsSuccessOutcome()
        {
            using var activity = new Activity("test").Start();

            activity.MarkSucceeded();

            Assert.Equal("success", activity.GetTagItem("outcome"));
            Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        }

        [Fact]
        public void WithNullActivity_LeavesTheCurrentActivityUntouched()
        {
            using var current = new Activity("test").Start();

            ((Activity?)null).MarkSucceeded();

            Assert.Null(current.GetTagItem("outcome"));
        }
    }

    public class MarkRetried
    {
        [Fact]
        public void SetsRetryOutcome()
        {
            using var activity = new Activity("test").Start();

            activity.MarkRetried();

            Assert.Equal("retry", activity.GetTagItem("outcome"));
            Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        }

        [Fact]
        public void WithNullActivity_LeavesTheCurrentActivityUntouched()
        {
            using var current = new Activity("test").Start();

            ((Activity?)null).MarkRetried();

            Assert.Null(current.GetTagItem("outcome"));
        }
    }

    public class MarkFailed
    {
        [Fact]
        public void SetsFailedOutcomeAndErrorStatus()
        {
            using var activity = new Activity("test").Start();

            activity.MarkFailed();

            Assert.Equal("failed", activity.GetTagItem("outcome"));
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
        }

        [Fact]
        public void WithNullActivity_LeavesTheCurrentActivityUntouched()
        {
            using var current = new Activity("test").Start();

            ((Activity?)null).MarkFailed();

            Assert.Null(current.GetTagItem("outcome"));
            Assert.Equal(ActivityStatusCode.Unset, current.Status);
        }
    }

    public class MarkLateCallResponse
    {
        [Fact]
        public void AddsLateResponseEventWithoutOutcomeOrStatus()
        {
            using var activity = new Activity("test").Start();

            activity.MarkLateCallResponse();

            Assert.Single(activity.Events, e => e.Name == "flowly.call.response.late");
            Assert.Null(activity.GetTagItem("outcome"));
            Assert.Equal(ActivityStatusCode.Unset, activity.Status);
        }

        [Fact]
        public void WithNullActivity_LeavesTheCurrentActivityUntouched()
        {
            using var current = new Activity("test").Start();

            ((Activity?)null).MarkLateCallResponse();

            Assert.Empty(current.Events);
        }
    }

    public class MarkHalted
    {
        [Fact]
        public void SetsHaltedOutcomeErrorStatusAndHaltedEventWithReason()
        {
            using var activity = new Activity("test").Start();

            activity.MarkHalted("boom");

            Assert.Equal("halted", activity.GetTagItem("outcome"));
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            var haltedEvent = Assert.Single(activity.Events, e => e.Name == "flowly.stream.halted");
            Assert.Contains(haltedEvent.Tags, tag => tag.Key == "reason" && Equals(tag.Value, "boom"));
        }

        [Fact]
        public void WithNullActivity_LeavesTheCurrentActivityUntouched()
        {
            using var current = new Activity("test").Start();

            ((Activity?)null).MarkHalted("boom");

            Assert.Null(current.GetTagItem("outcome"));
            Assert.Equal(ActivityStatusCode.Unset, current.Status);
            Assert.Empty(current.Events);
        }
    }
}
