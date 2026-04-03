using Engine.Core;
using Engine.Math;

namespace Engine.Graphics;

public enum LightType
{
    Directional,
    Point,
    Spot
}

public class Light : Component
{
    public LightType Type { get; set; } = LightType.Directional;

    public Vector3 Color { get; set; } = Vector3.One;

    public float Intensity { get; set; } = 1.0f;

    public float Range { get; set; } = 10.0f;

    public float SpotAngleDegrees { get; set; } = 30.0f;

    public bool CastShadows { get; set; } = true;

    public Vector3 WorldPosition => Transform?.WorldPosition ?? Vector3.Zero;

    public Vector3 WorldDirection
    {
        get
        {
            var t = Transform;
            if (t == null)
                return new Vector3(0.0f, -1.0f, 0.0f);
            return t.WorldForward;
        }
    }

    public Vector3 LightColor => Color * Intensity;

    public float SpotCosAngle
    {
        get
        {
            float rad = SpotAngleDegrees * (System.MathF.PI / 180.0f);
            return System.MathF.Cos(rad);
        }
    }
}
