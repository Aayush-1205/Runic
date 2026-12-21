namespace Runic.Rendering.Animation;

/// <summary>
/// Allocation-free damped harmonic oscillator driven by config spring parameters.
/// Uses clamped sub-stepped semi-implicit Euler integration so stiff springs stay stable at 30-240 Hz.
/// Auto-settles when |velocity| &lt; 0.01 and |target - value| &lt; 0.5 px.
/// </summary>
public sealed class SpringTrack
{
    public const float VelocityEpsilon = 0.01f;
    public const float DistanceEpsilon = 0.5f;
    public const float MaxDeltaSeconds = 0.033f;
    private const float MaxSubStepSeconds = 1f / 120f;

    public float Value { get; private set; }
    public float Target { get; private set; }
    public float Velocity { get; private set; }

    public float Stiffness { get; set; }
    public float Damping { get; set; }
    public float Mass { get; set; }
    public bool ReducedMotion { get; set; }

    public bool IsSettled =>
        MathF.Abs(Velocity) < VelocityEpsilon && MathF.Abs(Target - Value) < DistanceEpsilon;

    public SpringTrack(
        float initialValue = 0f,
        float stiffness = 380f,
        float damping = 30f,
        float mass = 1.0f,
        bool reducedMotion = false)
    {
        Value = initialValue;
        Target = initialValue;
        Velocity = 0f;
        Stiffness = Math.Clamp(stiffness, 50f, 1500f);
        Damping = Math.Clamp(damping, 5f, 120f);
        Mass = Math.Clamp(mass, 0.1f, 10f);
        ReducedMotion = reducedMotion;
    }

    public void Configure(float stiffness, float damping, float mass, bool reducedMotion)
    {
        Stiffness = Math.Clamp(stiffness, 50f, 1500f);
        Damping = Math.Clamp(damping, 5f, 120f);
        Mass = Math.Clamp(mass, 0.1f, 10f);
        ReducedMotion = reducedMotion;
    }

    public void SnapTo(float value)
    {
        Value = value;
        Target = value;
        Velocity = 0f;
    }

    public bool SetTarget(float target)
    {
        Target = target;

        if (ReducedMotion)
        {
            bool changed = MathF.Abs(Value - target) > 0.0001f || Velocity != 0f;
            SnapTo(target);
            return changed;
        }

        return !IsSettled;
    }

    /// <summary>
    /// Advances the spring by dtSeconds (clamped to &lt;= 0.033s). Returns true if still animating.
    /// </summary>
    public bool Step(float dtSeconds)
    {
        if (ReducedMotion)
        {
            SnapTo(Target);
            return false;
        }

        float remaining = Math.Clamp(dtSeconds, 0f, MaxDeltaSeconds);
        if (remaining <= 0f)
        {
            return !IsSettled;
        }

        float invMass = 1f / Math.Max(0.1f, Mass);

        while (remaining > 0f)
        {
            float step = MathF.Min(remaining, MaxSubStepSeconds);
            float displacement = Value - Target;
            float acceleration = ((-Stiffness * displacement) - (Damping * Velocity)) * invMass;
            Velocity += acceleration * step;
            Value += Velocity * step;
            remaining -= step;
        }

        if (IsSettled)
        {
            SnapTo(Target);
            return false;
        }

        return true;
    }
}

public static class Easing
{
    public static float EaseOutCubic(float t)
    {
        float clamped = Math.Clamp(t, 0f, 1f);
        float inv = 1f - clamped;
        return 1f - (inv * inv * inv);
    }

    public static float EaseInOutCubic(float t)
    {
        float clamped = Math.Clamp(t, 0f, 1f);
        return clamped < 0.5f
            ? 4f * clamped * clamped * clamped
            : 1f - (MathF.Pow((-2f * clamped) + 2f, 3f) * 0.5f);
    }
}
