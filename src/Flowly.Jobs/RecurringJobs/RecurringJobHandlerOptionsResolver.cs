using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Flowly.Jobs.RecurringJobs;

internal static class RecurringJobHandlerOptionsResolver
{
    public static ResolvedRecurringJobHandlerOptions Resolve<TRecurringJobHandler>()
        where TRecurringJobHandler : RecurringJobHandler
        => Resolve<TRecurringJobHandler>(null, null);

    public static ResolvedRecurringJobHandlerOptions Resolve<TRecurringJobHandler>(
        IServiceProvider? serviceProvider,
        IConfiguration? configuration)
        where TRecurringJobHandler : RecurringJobHandler
    {
        var handlerType = typeof(TRecurringJobHandler);
        var options = new RecurringJobHandlerOptions();

        ApplyAttributes(handlerType, options);
        ApplyConfigure(handlerType, options, serviceProvider, configuration);

        var resolvedDescription = string.IsNullOrWhiteSpace(options.JobDescription)
            ? DeriveDefaultDescription(handlerType)
            : options.JobDescription!;

        var resolvedCronExpression = string.IsNullOrWhiteSpace(options.CronExpression)
            ? throw new InvalidOperationException($"Recurring job handler '{handlerType.Name}' must define a cron expression via {nameof(RecurringJobAttribute)} or {nameof(RecurringJobHandler.Configure)}.")
            : options.CronExpression!;

        EnsurePositive(handlerType, nameof(RecurringJobHandlerOptions.MaxRunDuration), options.MaxRunDuration);
        EnsurePositive(handlerType, nameof(RecurringJobHandlerOptions.StartGracePeriod), options.StartGracePeriod);

        return new ResolvedRecurringJobHandlerOptions(
            resolvedDescription,
            resolvedCronExpression,
            options.MaxRunDuration,
            options.StartGracePeriod,
            options.Enabled);
    }

    private static void EnsurePositive(Type handlerType, string optionName, TimeSpan? value)
    {
        if (value is { } duration && duration <= TimeSpan.Zero)
            throw new InvalidOperationException($"Recurring job handler '{handlerType.Name}' must set {optionName} to a positive duration.");
    }

    private static void ApplyAttributes(Type handlerType, RecurringJobHandlerOptions options)
    {
        var recurringJobAttribute = handlerType.GetCustomAttribute<RecurringJobAttribute>();
        if (recurringJobAttribute != null)
        {
            options.JobDescription = recurringJobAttribute.JobDescription;
            options.CronExpression = recurringJobAttribute.CronExpression;
            options.MaxRunDuration = FromMinutes(handlerType, nameof(RecurringJobAttribute.MaxRunMinutes), recurringJobAttribute.MaxRunMinutes);
            options.StartGracePeriod = FromMinutes(handlerType, nameof(RecurringJobAttribute.StartGraceMinutes), recurringJobAttribute.StartGraceMinutes);
        }

        if (string.IsNullOrWhiteSpace(options.JobDescription))
        {
            var descriptionAttribute = handlerType.GetCustomAttribute<DescriptionAttribute>();
            if (descriptionAttribute != null) options.JobDescription = descriptionAttribute.Description;
        }
    }

    private static TimeSpan? FromMinutes(Type handlerType, string propertyName, int minutes) => minutes switch
    {
        0 => null,
        < 0 => throw new InvalidOperationException($"Recurring job handler '{handlerType.Name}' must set {nameof(RecurringJobAttribute)}.{propertyName} to zero or a positive number of minutes."),
        _ => TimeSpan.FromMinutes(minutes)
    };

    private static void ApplyConfigure(
        Type handlerType,
        RecurringJobHandlerOptions options,
        IServiceProvider? serviceProvider,
        IConfiguration? configuration)
    {
        var configureMethod = handlerType.GetMethod(nameof(RecurringJobHandler.Configure), [typeof(RecurringJobHandlerOptions)]);

        if (configureMethod is null || configureMethod.DeclaringType == typeof(RecurringJobHandler)) return;

        using var scope = serviceProvider?.CreateScope();

        var (handlerInstance, initialized) = CreateHandlerInstanceForConfigure(handlerType, scope?.ServiceProvider, configuration);
        if (handlerInstance is null) return;

        try
        {
            configureMethod.Invoke(handlerInstance, [options]);
        }
        catch (TargetInvocationException exception) when (exception.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
        }
        finally
        {
            if (initialized && handlerInstance is IDisposable disposable)
                disposable.Dispose();
        }
    }

    private static (object? Instance, bool Initialized) CreateHandlerInstanceForConfigure(
        Type handlerType,
        IServiceProvider? serviceProvider,
        IConfiguration? configuration)
    {
        if (TryCreateWithServices(handlerType, serviceProvider, configuration) is { } resolved)
            return (resolved, true);

        try
        {
            return (Activator.CreateInstance(handlerType), true);
        }
        catch
        {
            try
            {
                return (RuntimeHelpers.GetUninitializedObject(handlerType), false);
            }
            catch
            {
                return (null, false);
            }
        }
    }

    private static object? TryCreateWithServices(Type handlerType, IServiceProvider? serviceProvider, IConfiguration? configuration)
    {
        if (serviceProvider is not null)
        {
            var passConfiguration = configuration is not null
                                    && serviceProvider.GetService<IConfiguration>() is null
                                    && AcceptsConfiguration(handlerType);

            try
            {
                return passConfiguration
                    ? ActivatorUtilities.CreateInstance(serviceProvider, handlerType, configuration!)
                    : ActivatorUtilities.CreateInstance(serviceProvider, handlerType);
            }
            catch
            {
            }
        }

        if (configuration is not null && AcceptsConfiguration(handlerType))
        {
            try
            {
                return Activator.CreateInstance(handlerType, configuration);
            }
            catch
            {
            }
        }

        return null;
    }

    private static bool AcceptsConfiguration(Type handlerType)
        => handlerType.GetConstructors().Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType.IsAssignableFrom(typeof(IConfiguration))));

    private static string DeriveDefaultDescription(Type handlerType)
    {
        var name = handlerType.Name;

        if (name.EndsWith("RecurringJob", StringComparison.OrdinalIgnoreCase)) return name[..^"RecurringJob".Length];

        if (name.EndsWith("Handler", StringComparison.OrdinalIgnoreCase)) return name[..^"Handler".Length];

        return name;
    }
}