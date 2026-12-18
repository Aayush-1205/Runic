namespace Runic.Rendering.Scheduler;

/// <summary>
/// Zero-idle frame scheduler states implemented fully in Phase 3.
/// </summary>
public enum RenderSchedulerState
{
    /// <summary>0 FPS: workstation locked, sleeping, battery saver, fullscreen hidden, or manually paused.</summary>
    Suspended = 0,

    /// <summary>0 FPS: render callback unsubscribed until an explicit invalidation or animation request arrives.</summary>
    Idle = 1,

    /// <summary>Display refresh rate: spring/easing transitions or active animation leases running.</summary>
    Animating = 2,
}
