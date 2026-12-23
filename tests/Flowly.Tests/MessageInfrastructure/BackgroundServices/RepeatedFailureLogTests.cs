using Flowly.MessageInfrastructure.BackgroundServices;
using Flowly.Tests.Fakes;
using Microsoft.Extensions.Logging;

namespace Flowly.Tests.MessageInfrastructure.BackgroundServices;

public class RepeatedFailureLogTests
{
    public class Failed
    {
        [Fact]
        public void FirstFailure_IsLoggedAsErrorWithTheException()
        {
            var fakeLogger = new FakeLogger<RepeatedFailureLogTests>();
            var exception = new InvalidOperationException("no database");

            new RepeatedFailureLog(fakeLogger, new VirtualTimeProvider(), "Reading").Failed(exception);

            var message = Assert.Single(fakeLogger.Messages);
            Assert.Equal(LogLevel.Error, message.Level);
            Assert.Same(exception, message.Exception);
            Assert.StartsWith("Reading", message.Message);
        }

        [Fact]
        public void FailureWithinTheReminderInterval_IsNotLogged()
        {
            var fakeLogger = new FakeLogger<RepeatedFailureLogTests>();
            var virtualTimeProvider = new VirtualTimeProvider();
            var repeatedFailureLog = new RepeatedFailureLog(fakeLogger, virtualTimeProvider, "Reading");
            repeatedFailureLog.Failed(new InvalidOperationException("no database"));

            virtualTimeProvider.Advance(RepeatedFailureLog.ReminderInterval - TimeSpan.FromSeconds(1));
            repeatedFailureLog.Failed(new InvalidOperationException("no database"));

            Assert.Single(fakeLogger.Messages);
        }

        [Fact]
        public void FailureAfterTheReminderInterval_IsLoggedAsOneWarningWithoutTheException()
        {
            var fakeLogger = new FakeLogger<RepeatedFailureLogTests>();
            var virtualTimeProvider = new VirtualTimeProvider();
            var repeatedFailureLog = new RepeatedFailureLog(fakeLogger, virtualTimeProvider, "Reading");
            repeatedFailureLog.Failed(new InvalidOperationException("no database"));
            repeatedFailureLog.Failed(new InvalidOperationException("no database"));

            virtualTimeProvider.Advance(RepeatedFailureLog.ReminderInterval);
            repeatedFailureLog.Failed(new TimeoutException("too slow"));
            repeatedFailureLog.Failed(new TimeoutException("too slow"));

            var reminder = Assert.Single(fakeLogger.Messages.Skip(1));
            Assert.Equal(LogLevel.Warning, reminder.Level);
            Assert.Null(reminder.Exception);
            Assert.Contains("3 failures", reminder.Message);
            Assert.Contains("TimeoutException: too slow", reminder.Message);
        }

        [Fact]
        public void FailureShortlyAfterARecovery_IsLoggedAsErrorWithoutTheException()
        {
            var fakeLogger = new FakeLogger<RepeatedFailureLogTests>();
            var repeatedFailureLog = new RepeatedFailureLog(fakeLogger, new VirtualTimeProvider(), "Reading");
            repeatedFailureLog.Failed(new InvalidOperationException("no database"));
            repeatedFailureLog.Succeeded();

            repeatedFailureLog.Failed(new InvalidOperationException("no database"));

            var message = fakeLogger.Messages[^1];
            Assert.Equal(LogLevel.Error, message.Level);
            Assert.Null(message.Exception);
            Assert.Contains("InvalidOperationException: no database", message.Message);
        }

        [Fact]
        public void FailureLongAfterARecovery_IsLoggedAsErrorWithTheException()
        {
            var fakeLogger = new FakeLogger<RepeatedFailureLogTests>();
            var virtualTimeProvider = new VirtualTimeProvider();
            var repeatedFailureLog = new RepeatedFailureLog(fakeLogger, virtualTimeProvider, "Reading");
            repeatedFailureLog.Failed(new InvalidOperationException("no database"));
            repeatedFailureLog.Succeeded();
            var exception = new InvalidOperationException("no database");

            virtualTimeProvider.Advance(RepeatedFailureLog.ReminderInterval);
            repeatedFailureLog.Failed(exception);

            Assert.Same(exception, fakeLogger.Messages[^1].Exception);
        }
    }

    public class Succeeded
    {
        [Fact]
        public void WithoutFailure_LogsNothing()
        {
            var fakeLogger = new FakeLogger<RepeatedFailureLogTests>();

            new RepeatedFailureLog(fakeLogger, new VirtualTimeProvider(), "Reading").Succeeded();

            Assert.Empty(fakeLogger.Messages);
        }

        [Fact]
        public void AfterFailures_LogsTheRecoveryOnceWithTheNumberOfFailures()
        {
            var fakeLogger = new FakeLogger<RepeatedFailureLogTests>();
            var repeatedFailureLog = new RepeatedFailureLog(fakeLogger, new VirtualTimeProvider(), "Reading");
            repeatedFailureLog.Failed(new InvalidOperationException("no database"));
            repeatedFailureLog.Failed(new InvalidOperationException("no database"));

            repeatedFailureLog.Succeeded();
            repeatedFailureLog.Succeeded();

            var recovery = Assert.Single(fakeLogger.Messages, message => message.Level == LogLevel.Information);
            Assert.Contains("2 failure(s)", recovery.Message);
        }
    }
}
