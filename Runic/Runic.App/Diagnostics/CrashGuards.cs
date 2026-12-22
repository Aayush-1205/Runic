using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.Logging;
using Runic.Core.Contracts;

namespace Runic.App.Diagnostics;

/// <summary>
/// Hooks all unhandled exception channels to log fatal errors and guarantee safe AppBar cleanup.
/// </summary>
public sealed class CrashGuards : IDisposable
{
    private readonly ILogger<CrashGuards> _logger;
    private readonly IAppBarCleanupGuard _appBarGuard;
    private Application? _application;
    private bool _installed;

    public CrashGuards(ILogger<CrashGuards> logger, IAppBarCleanupGuard appBarGuard)
    {
        _logger = logger;
        _appBarGuard = appBarGuard;
    }

    public void Install(Application application)
    {
        if (_installed)
        {
            return;
        }

        _application = application;
        _application.DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        _installed = true;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        bool isFatal = e.Exception is OutOfMemoryException or StackOverflowException or AccessViolationException;
        RollingFileLoggerProvider.WriteImmediate(
            "Critical",
            "CrashGuards.Dispatcher",
            $"Unhandled WPF dispatcher exception (Fatal={isFatal}).",
            e.Exception);
        _logger.LogCritical(e.Exception, "Unhandled WPF dispatcher exception (Fatal={Fatal}).", isFatal);

        if (isFatal)
        {
            _appBarGuard.UnregisterAllSafe();
        }
        else
        {
            e.Handled = true;
        }
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            RollingFileLoggerProvider.WriteImmediate(
                "Critical",
                "CrashGuards.AppDomain",
                $"Unhandled AppDomain exception (IsTerminating={e.IsTerminating}).",
                ex);
            _logger.LogCritical(ex, "Unhandled AppDomain exception (IsTerminating={IsTerminating}).", e.IsTerminating);
        }
        else
        {
            string desc = e.ExceptionObject?.ToString() ?? "<null>";
            RollingFileLoggerProvider.WriteImmediate(
                "Critical",
                "CrashGuards.AppDomain",
                $"Unhandled non-Exception object (IsTerminating={e.IsTerminating}): {desc}");
            _logger.LogCritical("Unhandled non-Exception object (IsTerminating={IsTerminating}): {Obj}", e.IsTerminating, e.ExceptionObject);
        }

        _appBarGuard.UnregisterAllSafe();
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        RollingFileLoggerProvider.WriteImmediate(
            "Error",
            "CrashGuards.Task",
            "Unobserved background task exception.",
            e.Exception);
        _logger.LogError(e.Exception, "Unobserved background task exception.");
        e.SetObserved();
    }

    public void Dispose()
    {
        if (!_installed)
        {
            return;
        }

        if (_application is not null)
        {
            _application.DispatcherUnhandledException -= OnDispatcherUnhandledException;
            _application = null;
        }

        AppDomain.CurrentDomain.UnhandledException -= OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        _installed = false;
    }
}
