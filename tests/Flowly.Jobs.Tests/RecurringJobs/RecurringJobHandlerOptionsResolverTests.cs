using System.ComponentModel;
using Flowly.Jobs.RecurringJobs;
using Microsoft.Extensions.Configuration;

namespace Flowly.Jobs.Tests.RecurringJobs;

public class RecurringJobHandlerOptionsResolverTests
{
    public class Resolve
    {
        [Fact]
        public void WithRecurringJobAttribute_ReturnsAttributeDescription()
        {
            var result = RecurringJobHandlerOptionsResolver.Resolve<HandlerWithRecurringJobAttribute>();

            Assert.Equal("My Job", result.JobDescription);
        }

        [Fact]
        public void WithDescriptionAttribute_ReturnsDescriptionAttributeValue()
        {
            var result = RecurringJobHandlerOptionsResolver.Resolve<HandlerWithDescriptionAttribute>();

            Assert.Equal("My Description", result.JobDescription);
        }

        [Fact]
        public void WithRecurringJobAttributeAndDescriptionAttribute_RecurringJobAttributeTakesPrecedence()
        {
            var result = RecurringJobHandlerOptionsResolver.Resolve<HandlerWithBothAttributes>();

            Assert.Equal("RecurringJob Description", result.JobDescription);
        }

        [Fact]
        public void WithConfigureOverride_ConfigureOverridesDescriptionAttribute()
        {
            var result = RecurringJobHandlerOptionsResolver.Resolve<HandlerWithDescriptionAttributeAndConfigureOverride>();

            Assert.Equal("Configure Description", result.JobDescription);
        }

        [Fact]
        public void WithConfigureOverride_ConfigureOverridesRecurringJobAttribute()
        {
            var result = RecurringJobHandlerOptionsResolver.Resolve<HandlerWithRecurringJobAttributeAndConfigureOverride>();

            Assert.Equal("Configure Description", result.JobDescription);
        }

        [Fact]
        public void WithNoDescriptionSources_DerivesDescriptionFromTypeName()
        {
            var result = RecurringJobHandlerOptionsResolver.Resolve<ImportDataRecurringJob>();

            Assert.Equal("ImportData", result.JobDescription);
        }

        [Fact]
        public void WithDescriptionAttribute_ReturnsCronFromConfigure()
        {
            var result = RecurringJobHandlerOptionsResolver.Resolve<HandlerWithDescriptionAttribute>();

            Assert.Equal("0 * * * *", result.CronExpression);
        }

        [Fact]
        public void WithoutFailureDetectionSettings_LeavesThemUnsetAndEnabled()
        {
            var result = RecurringJobHandlerOptionsResolver.Resolve<HandlerWithRecurringJobAttribute>();

            Assert.Null(result.MaxRunDuration);
            Assert.Null(result.StartGracePeriod);
            Assert.True(result.Enabled);
        }

        [Fact]
        public void WithAttributeMinutes_ReturnsThemAsDurations()
        {
            var result = RecurringJobHandlerOptionsResolver.Resolve<HandlerWithFailureDetectionMinutes>();

            Assert.Equal(TimeSpan.FromMinutes(90), result.MaxRunDuration);
            Assert.Equal(TimeSpan.FromMinutes(20), result.StartGracePeriod);
        }

        [Fact]
        public void WithConfigureOverride_ConfigureOverridesAttributeMinutesAndDisables()
        {
            var result = RecurringJobHandlerOptionsResolver.Resolve<HandlerWithFailureDetectionConfigureOverride>();

            Assert.Equal(TimeSpan.FromHours(3), result.MaxRunDuration);
            Assert.Equal(TimeSpan.FromMinutes(20), result.StartGracePeriod);
            Assert.False(result.Enabled);
        }

        [Fact]
        public void WithNegativeAttributeMinutes_Throws()
        {
            var exception = Assert.Throws<InvalidOperationException>(RecurringJobHandlerOptionsResolver.Resolve<HandlerWithNegativeMinutes>);

            Assert.Contains(nameof(RecurringJobAttribute.MaxRunMinutes), exception.Message);
        }

        [Fact]
        public void WithZeroConfiguredDuration_Throws()
        {
            var exception = Assert.Throws<InvalidOperationException>(RecurringJobHandlerOptionsResolver.Resolve<HandlerWithZeroStartGracePeriod>);

            Assert.Contains(nameof(RecurringJobHandlerOptions.StartGracePeriod), exception.Message);
        }

        [Fact]
        public void WithNegativeAttributeStartGraceMinutes_Throws()
        {
            var exception = Assert.Throws<InvalidOperationException>(RecurringJobHandlerOptionsResolver.Resolve<HandlerWithNegativeStartGraceMinutes>);

            Assert.Contains(nameof(RecurringJobAttribute.StartGraceMinutes), exception.Message);
        }

        [Fact]
        public void WithZeroOrNegativeConfiguredMaxRunDuration_Throws()
        {
            var zeroException = Assert.Throws<InvalidOperationException>(RecurringJobHandlerOptionsResolver.Resolve<HandlerWithZeroMaxRunDuration>);
            var negativeException = Assert.Throws<InvalidOperationException>(RecurringJobHandlerOptionsResolver.Resolve<HandlerWithNegativeMaxRunDuration>);

            Assert.Contains(nameof(RecurringJobHandlerOptions.MaxRunDuration), zeroException.Message);
            Assert.Contains(nameof(RecurringJobHandlerOptions.MaxRunDuration), negativeException.Message);
        }

        [Fact]
        public void WithExplicitZeroAttributeMinutes_KeepsDefaultsUnset()
        {
            var result = RecurringJobHandlerOptionsResolver.Resolve<HandlerWithExplicitZeroMinutes>();

            Assert.Null(result.MaxRunDuration);
            Assert.Null(result.StartGracePeriod);
        }

        [Fact]
        public void WithConfigurationInjectedHandler_ResolvesOptionsFromConfiguration()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Jobs:Import:Cron"] = "*/15 * * * *",
                    ["Jobs:Import:Enabled"] = "false"
                })
                .Build();

            var result = RecurringJobHandlerOptionsResolver.Resolve<HandlerWithConfigurationDependency>(null, configuration);

            Assert.Equal("*/15 * * * *", result.CronExpression);
            Assert.Equal(TimeSpan.FromMinutes(10), result.MaxRunDuration);
            Assert.False(result.Enabled);
        }

        [RecurringJob("Failure detection", "0 * * * *", MaxRunMinutes = 90, StartGraceMinutes = 20)]
        private class HandlerWithFailureDetectionMinutes : RecurringJobHandler
        {
            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [RecurringJob("Failure detection", "0 * * * *", MaxRunMinutes = 90, StartGraceMinutes = 20)]
        private class HandlerWithFailureDetectionConfigureOverride : RecurringJobHandler
        {
            public override void Configure(RecurringJobHandlerOptions options)
            {
                options.MaxRunDuration = TimeSpan.FromHours(3);
                options.Enabled = false;
            }

            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [RecurringJob("Negative", "0 * * * *", MaxRunMinutes = -1)]
        private class HandlerWithNegativeMinutes : RecurringJobHandler
        {
            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [RecurringJob("Zero", "0 * * * *")]
        private class HandlerWithZeroStartGracePeriod : RecurringJobHandler
        {
            public override void Configure(RecurringJobHandlerOptions options) =>
                options.StartGracePeriod = TimeSpan.Zero;

            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [RecurringJob("Negative grace", "0 * * * *", StartGraceMinutes = -5)]
        private class HandlerWithNegativeStartGraceMinutes : RecurringJobHandler
        {
            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [RecurringJob("Zero max run", "0 * * * *")]
        private class HandlerWithZeroMaxRunDuration : RecurringJobHandler
        {
            public override void Configure(RecurringJobHandlerOptions options) =>
                options.MaxRunDuration = TimeSpan.Zero;

            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [RecurringJob("Negative max run", "0 * * * *")]
        private class HandlerWithNegativeMaxRunDuration : RecurringJobHandler
        {
            public override void Configure(RecurringJobHandlerOptions options) =>
                options.MaxRunDuration = TimeSpan.FromSeconds(-1);

            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [RecurringJob("Explicit zero", "0 * * * *", MaxRunMinutes = 0, StartGraceMinutes = 0)]
        private class HandlerWithExplicitZeroMinutes : RecurringJobHandler
        {
            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        private class HandlerWithConfigurationDependency(IConfiguration configuration) : RecurringJobHandler
        {
            public override void Configure(RecurringJobHandlerOptions options)
            {
                options.CronExpression = configuration["Jobs:Import:Cron"] ?? "0 * * * *";
                options.MaxRunDuration = TimeSpan.FromMinutes(10);
                options.Enabled = !string.Equals(configuration["Jobs:Import:Enabled"], "false", StringComparison.OrdinalIgnoreCase);
            }

            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [RecurringJob("My Job", "0 * * * *")]
        private class HandlerWithRecurringJobAttribute : RecurringJobHandler
        {
            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [Description("My Description")]
        private class HandlerWithDescriptionAttribute : RecurringJobHandler
        {
            public override void Configure(RecurringJobHandlerOptions options) =>
                options.CronExpression = "0 * * * *";

            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [RecurringJob("RecurringJob Description", "0 * * * *")]
        [Description("Description Attribute Value")]
        private class HandlerWithBothAttributes : RecurringJobHandler
        {
            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [Description("Description Attribute Value")]
        private class HandlerWithDescriptionAttributeAndConfigureOverride : RecurringJobHandler
        {
            public override void Configure(RecurringJobHandlerOptions options)
            {
                options.CronExpression = "0 * * * *";
                options.JobDescription = "Configure Description";
            }

            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [RecurringJob("RecurringJob Description", "0 * * * *")]
        private class HandlerWithRecurringJobAttributeAndConfigureOverride : RecurringJobHandler
        {
            public override void Configure(RecurringJobHandlerOptions options) =>
                options.JobDescription = "Configure Description";

            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }

        [RecurringJob("", "0 * * * *")]
        private class ImportDataRecurringJob : RecurringJobHandler
        {
            public override Task Handle(CancellationToken cancellationToken) => Task.CompletedTask;
        }
    }
}
