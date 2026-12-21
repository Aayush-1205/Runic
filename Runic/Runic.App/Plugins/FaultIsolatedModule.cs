using Microsoft.Extensions.Logging;
using Runic.Core.Contracts;
using Runic.Core.Models;

namespace Runic.App.Plugins;

/// <summary>
/// Wraps an external <see cref="IRunicModule"/> so any exception thrown in lifecycle,
/// layout, render, pointer, or dispose calls is caught, logged, and marked as Faulted
/// without crashing Runic.
/// </summary>
internal class FaultIsolatedModule : IRunicModule
{
    private readonly IRunicModule _inner;
    private readonly string _pluginId;
    private readonly Action<string, string> _reportFault;
    private readonly ILogger _logger;
    private bool _faulted;

    protected IRunicModule Inner => _inner;
    protected bool IsFaulted => _faulted;

    public FaultIsolatedModule(
        IRunicModule inner,
        string pluginId,
        Action<string, string> reportFault,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(reportFault);
        ArgumentNullException.ThrowIfNull(logger);

        _inner = inner;
        _pluginId = pluginId;
        _reportFault = reportFault;
        _logger = logger;
    }

    public string Id => _pluginId;

    public LayoutZone Zone
    {
        get
        {
            if (_faulted)
            {
                return LayoutZone.Left;
            }

            try
            {
                return _inner.Zone;
            }
            catch (Exception ex) when (IsIsolatable(ex))
            {
                MarkFaulted("Zone", ex);
                return LayoutZone.Left;
            }
        }
    }

    public int Order
    {
        get
        {
            if (_faulted)
            {
                return int.MaxValue;
            }

            try
            {
                return _inner.Order;
            }
            catch (Exception ex) when (IsIsolatable(ex))
            {
                MarkFaulted("Order", ex);
                return int.MaxValue;
            }
        }
    }

    public void Initialize(IModuleContext context)
    {
        if (_faulted)
        {
            return;
        }

        try
        {
            _inner.Initialize(context);
        }
        catch (Exception ex) when (IsIsolatable(ex))
        {
            MarkFaulted("Initialize", ex);
        }
    }

    public void OnSuspended()
    {
        if (_faulted)
        {
            return;
        }

        try
        {
            _inner.OnSuspended();
        }
        catch (Exception ex) when (IsIsolatable(ex))
        {
            MarkFaulted("OnSuspended", ex);
        }
    }

    public void OnResumed()
    {
        if (_faulted)
        {
            return;
        }

        try
        {
            _inner.OnResumed();
        }
        catch (Exception ex) when (IsIsolatable(ex))
        {
            MarkFaulted("OnResumed", ex);
        }
    }

    public ModuleSize Measure(float maxWidth, float maxHeight, float dpiScale)
    {
        if (_faulted)
        {
            return ModuleSize.Zero;
        }

        try
        {
            ModuleSize size = _inner.Measure(maxWidth, maxHeight, dpiScale);
            if (!float.IsFinite(size.Width) || !float.IsFinite(size.Height) || size.Width < 0f || size.Height < 0f)
            {
                return ModuleSize.Zero;
            }

            return new ModuleSize(Math.Min(maxWidth, size.Width), Math.Min(maxHeight, size.Height));
        }
        catch (Exception ex) when (IsIsolatable(ex))
        {
            MarkFaulted("Measure", ex);
            return ModuleSize.Zero;
        }
    }

    public void Render(IRenderContext context, RectF bounds)
    {
        if (_faulted)
        {
            return;
        }

        try
        {
            _inner.Render(context, bounds);
        }
        catch (Exception ex) when (IsIsolatable(ex))
        {
            MarkFaulted("Render", ex);
        }
    }

    public PointerResult OnPointerEvent(PointerInput input)
    {
        if (_faulted)
        {
            return default;
        }

        try
        {
            return _inner.OnPointerEvent(input);
        }
        catch (Exception ex) when (IsIsolatable(ex))
        {
            MarkFaulted("OnPointerEvent", ex);
            return default;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _inner.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (IsIsolatable(ex))
        {
            _logger.LogWarning(ex, "Plugin '{PluginId}' threw during DisposeAsync.", _pluginId);
        }
    }

    protected void MarkFaulted(string stage, Exception ex)
    {
        if (_faulted)
        {
            return;
        }

        _faulted = true;
        _logger.LogError(ex, "Plugin '{PluginId}' faulted during {Stage}.", _pluginId, stage);
        _reportFault(_pluginId, $"{stage} failed: {ex.Message}");
    }

    protected static bool IsIsolatable(Exception ex) =>
        ex is not OutOfMemoryException and not StackOverflowException and not AccessViolationException;
}

internal sealed class FaultIsolatedPopoverModule(
    IRunicModule inner,
    IPopoverModule popoverInner,
    string pluginId,
    Action<string, string> reportFault,
    ILogger logger)
    #pragma warning disable CS9107
    : FaultIsolatedModule(inner, pluginId, reportFault, logger), IPopoverModule
    #pragma warning restore CS9107
{
    public string PopoverOwnerId => $"{pluginId}.popover";

    public IPopoverContent CreatePopoverContent()
    {
        if (IsFaulted)
        {
            return new EmptyPopoverContent(PopoverOwnerId);
        }

        try
        {
            return new FaultIsolatedPopoverContent(popoverInner.CreatePopoverContent(), PopoverOwnerId, ex => MarkFaulted("Popover", ex));
        }
        catch (Exception ex) when (IsIsolatable(ex))
        {
            MarkFaulted("CreatePopoverContent", ex);
            return new EmptyPopoverContent(PopoverOwnerId);
        }
    }

    private sealed class EmptyPopoverContent(string id) : IPopoverContent
    {
        public string Id { get; } = id;
        public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale) => ModuleSize.Zero;
        public void Render(IRenderContext context, RectF contentBoundsPx) { }
    }

    private sealed class FaultIsolatedPopoverContent(
        IPopoverContent inner,
        string id,
        Action<Exception> onFault) : IPopoverContent, IDisposable
    {
        private bool _faulted;

        public string Id { get; } = id;

        public bool RequestTemporaryFocusOnOpen
        {
            get
            {
                if (_faulted)
                {
                    return false;
                }

                try
                {
                    return inner.RequestTemporaryFocusOnOpen;
                }
                catch (Exception ex) when (IsIsolatable(ex))
                {
                    _faulted = true;
                    onFault(ex);
                    return false;
                }
            }
        }

        public ModuleSize Measure(float maxWidthDip, float maxHeightDip, float dpiScale)
        {
            if (_faulted)
            {
                return ModuleSize.Zero;
            }

            try
            {
                return inner.Measure(maxWidthDip, maxHeightDip, dpiScale);
            }
            catch (Exception ex) when (IsIsolatable(ex))
            {
                _faulted = true;
                onFault(ex);
                return ModuleSize.Zero;
            }
        }

        public void Render(IRenderContext context, RectF contentBoundsPx)
        {
            if (_faulted)
            {
                return;
            }

            try
            {
                inner.Render(context, contentBoundsPx);
            }
            catch (Exception ex) when (IsIsolatable(ex))
            {
                _faulted = true;
                onFault(ex);
            }
        }

        public PointerResult OnPointerEvent(PointerInput input)
        {
            if (_faulted)
            {
                return default;
            }

            try
            {
                return inner.OnPointerEvent(input);
            }
            catch (Exception ex) when (IsIsolatable(ex))
            {
                _faulted = true;
                onFault(ex);
                return default;
            }
        }

        public void OnOpened()
        {
            if (_faulted)
            {
                return;
            }

            try
            {
                inner.OnOpened();
            }
            catch (Exception ex) when (IsIsolatable(ex))
            {
                _faulted = true;
                onFault(ex);
            }
        }

        public void OnClosed()
        {
            try
            {
                inner.OnClosed();
            }
            catch (Exception ex) when (IsIsolatable(ex))
            {
                _faulted = true;
                onFault(ex);
            }
        }

        public void Dispose()
        {
            try
            {
                (inner as IDisposable)?.Dispose();
            }
            catch (Exception ex) when (IsIsolatable(ex))
            {
                _faulted = true;
                onFault(ex);
            }
        }
    }
}
