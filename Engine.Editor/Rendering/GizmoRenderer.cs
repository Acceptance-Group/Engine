using System;
using NVec2 = System.Numerics.Vector2;
using NVec4 = System.Numerics.Vector4;
using Engine.Core;
using Engine.Graphics;
using Engine.Math;
using ImGuiNET;

namespace Engine.Editor;

public sealed class GizmoRenderer
{
    private const float ArrowLength = 0.8f;
    private const float RotationArcRadius = 0.7f;
    private const float BaseGizmoScale = 0.45f;
    private const float ArrowHeadLengthWorld = 0.15f;
    private const float ScaleHandleSizeWorld = 0.1f;

    public void Initialize()
    {
    }

    public void RenderPositionGizmo(Transform transform, Camera camera, Matrix4 viewProjection, int selectedAxis = -1)
    {
        var drawList = ImGui.GetWindowDrawList();
        NVec2 imageMin = ImGui.GetItemRectMin();
        NVec2 imageMax = ImGui.GetItemRectMax();
        NVec2 viewportSize = new NVec2(imageMax.X - imageMin.X, imageMax.Y - imageMin.Y);
        if (viewportSize.X < 1 || viewportSize.Y < 1)
            return;

        Vector3 position = transform.WorldPosition;
        float scale = CalculateGizmoScale(position, camera);

        float len = ArrowLength * scale;
        float headLen = ArrowHeadLengthWorld * scale;
        float lineThickness = MathF.Max(2.0f, 1.6f + scale * 0.35f);

        DrawAxisArrow(drawList, position, Vector3.Right, len, headLen, lineThickness, new NVec4(1, 0, 0, 1), selectedAxis == 0, viewProjection, imageMin, viewportSize);
        DrawAxisArrow(drawList, position, Vector3.Up, len, headLen, lineThickness, new NVec4(0, 1, 0, 1), selectedAxis == 1, viewProjection, imageMin, viewportSize);
        DrawAxisArrow(drawList, position, Vector3.Backward, len, headLen, lineThickness, new NVec4(0, 0, 1, 1), selectedAxis == 2, viewProjection, imageMin, viewportSize);

        Vector3 center = WorldToScreen(position, viewProjection, viewportSize);
        if (center.Z <= 0.0f)
            return;
        NVec2 c = new NVec2(imageMin.X + center.X, imageMin.Y + center.Y);
        uint col = ImGui.ColorConvertFloat4ToU32(new NVec4(0.8f, 0.8f, 0.8f, 1.0f));
        float s = 4.0f;
        drawList.AddRectFilled(new NVec2(c.X - s, c.Y - s), new NVec2(c.X + s, c.Y + s), col, 2.0f);
    }

    public void RenderRotationGizmo(Transform transform, Camera camera, Matrix4 viewProjection, int selectedAxis = -1)
    {
        var drawList = ImGui.GetWindowDrawList();
        NVec2 imageMin = ImGui.GetItemRectMin();
        NVec2 imageMax = ImGui.GetItemRectMax();
        NVec2 viewportSize = new NVec2(imageMax.X - imageMin.X, imageMax.Y - imageMin.Y);
        if (viewportSize.X < 1 || viewportSize.Y < 1)
            return;

        Vector3 position = transform.WorldPosition;
        float scale = CalculateGizmoScale(position, camera);
        float radius = RotationArcRadius * scale;
        float lineThickness = MathF.Max(2.0f, 1.6f + scale * 0.35f);

        DrawAxisArc(drawList, position, Vector3.Right, Vector3.Up, Vector3.Forward, radius, lineThickness, new NVec4(1, 0, 0, 1), selectedAxis == 0, viewProjection, imageMin, viewportSize);
        DrawAxisArc(drawList, position, Vector3.Up, Vector3.Right, Vector3.Forward, radius, lineThickness, new NVec4(0, 1, 0, 1), selectedAxis == 1, viewProjection, imageMin, viewportSize);
        DrawAxisArc(drawList, position, Vector3.Forward, Vector3.Right, Vector3.Up, radius, lineThickness, new NVec4(0, 0, 1, 1), selectedAxis == 2, viewProjection, imageMin, viewportSize);
    }

    public void RenderScaleGizmo(Transform transform, Camera camera, Matrix4 viewProjection, int selectedAxis = -1)
    {
        var drawList = ImGui.GetWindowDrawList();
        NVec2 imageMin = ImGui.GetItemRectMin();
        NVec2 imageMax = ImGui.GetItemRectMax();
        NVec2 viewportSize = new NVec2(imageMax.X - imageMin.X, imageMax.Y - imageMin.Y);
        if (viewportSize.X < 1 || viewportSize.Y < 1)
            return;

        Vector3 position = transform.WorldPosition;
        float scale = CalculateGizmoScale(position, camera);

        float len = ArrowLength * scale;
        float handle = ScaleHandleSizeWorld * scale;
        float lineThickness = MathF.Max(2.0f, 1.6f + scale * 0.35f);

        DrawAxisScale(drawList, position, Vector3.Right, len, handle, lineThickness, new NVec4(1, 0, 0, 1), selectedAxis == 0, viewProjection, imageMin, viewportSize);
        DrawAxisScale(drawList, position, Vector3.Up, len, handle, lineThickness, new NVec4(0, 1, 0, 1), selectedAxis == 1, viewProjection, imageMin, viewportSize);
        DrawAxisScale(drawList, position, Vector3.Backward, len, handle, lineThickness, new NVec4(0, 0, 1, 1), selectedAxis == 2, viewProjection, imageMin, viewportSize);

        Vector3 center = WorldToScreen(position, viewProjection, viewportSize);
        if (center.Z <= 0.0f)
            return;
        NVec2 c = new NVec2(imageMin.X + center.X, imageMin.Y + center.Y);
        uint col = ImGui.ColorConvertFloat4ToU32(new NVec4(0.8f, 0.8f, 0.8f, 1.0f));
        float s = 4.0f;
        drawList.AddRectFilled(new NVec2(c.X - s, c.Y - s), new NVec2(c.X + s, c.Y + s), col, 2.0f);
    }

    private static float CalculateGizmoScale(Vector3 position, Camera camera)
    {
        float distance = Vector3.Distance(camera.Position, position);
        float tanHalfFov = MathF.Tan(camera.FOV * 0.5f);
        float scale = distance * tanHalfFov * BaseGizmoScale;
        return MathF.Max(0.01f, scale);
    }

    private static Vector3 WorldToScreen(Vector3 worldPos, Matrix4 viewProjection, NVec2 viewportSize)
    {
        Engine.Math.Vector4 clipPos = viewProjection * new Engine.Math.Vector4(worldPos.X, worldPos.Y, worldPos.Z, 1.0f);
        if (clipPos.W <= 0.0001f)
            return Vector3.Zero;

        float ndcX = clipPos.X / clipPos.W;
        float ndcY = clipPos.Y / clipPos.W;

        float screenX = (ndcX + 1.0f) * 0.5f * viewportSize.X;
        float screenY = (1.0f - ndcY) * 0.5f * viewportSize.Y;

        return new Vector3(screenX, screenY, clipPos.Z / clipPos.W);
    }

    private static void DrawAxisArrow(ImDrawListPtr drawList, Vector3 origin, Vector3 axis, float length, float headLenWorld, float thicknessPx, NVec4 color, bool selected, Matrix4 viewProjection, NVec2 imageMin, NVec2 viewportSize)
    {
        float brightness = selected ? 0.4f : 1.0f;
        float alpha = selected ? 0.5f : 1.0f;
        NVec4 c = new NVec4(color.X * brightness, color.Y * brightness, color.Z * brightness, alpha);
        uint col = ImGui.ColorConvertFloat4ToU32(c);

        Vector3 start = WorldToScreen(origin, viewProjection, viewportSize);
        Vector3 end = WorldToScreen(origin + axis * length, viewProjection, viewportSize);
        if (start.Z <= 0.0f || end.Z <= 0.0f)
            return;

        NVec2 s = new NVec2(imageMin.X + start.X, imageMin.Y + start.Y);
        NVec2 e = new NVec2(imageMin.X + end.X, imageMin.Y + end.Y);
        drawList.AddLine(s, e, col, thicknessPx);

        NVec2 dir = e - s;
        float dlen = dir.Length();
        if (dlen < 0.001f)
            return;
        dir /= dlen;

        NVec2 perp = new NVec2(-dir.Y, dir.X);
        float headRatio = headLenWorld / MathF.Max(0.0001f, length);
        float headLen = MathF.Max(7.0f, dlen * headRatio);
        float headW = headLen * 0.75f;

        NVec2 p0 = e;
        NVec2 p1 = e - dir * headLen + perp * headW;
        NVec2 p2 = e - dir * headLen - perp * headW;
        drawList.AddTriangleFilled(p0, p1, p2, col);
    }

    private static void DrawAxisScale(ImDrawListPtr drawList, Vector3 origin, Vector3 axis, float length, float handleWorld, float thicknessPx, NVec4 color, bool selected, Matrix4 viewProjection, NVec2 imageMin, NVec2 viewportSize)
    {
        float brightness = selected ? 0.4f : 1.0f;
        float alpha = selected ? 0.5f : 1.0f;
        NVec4 c = new NVec4(color.X * brightness, color.Y * brightness, color.Z * brightness, alpha);
        uint col = ImGui.ColorConvertFloat4ToU32(c);

        Vector3 start = WorldToScreen(origin, viewProjection, viewportSize);
        Vector3 end = WorldToScreen(origin + axis * length, viewProjection, viewportSize);
        if (start.Z <= 0.0f || end.Z <= 0.0f)
            return;

        NVec2 s = new NVec2(imageMin.X + start.X, imageMin.Y + start.Y);
        NVec2 e = new NVec2(imageMin.X + end.X, imageMin.Y + end.Y);
        drawList.AddLine(s, e, col, thicknessPx);

        NVec2 dir = e - s;
        float dlen = dir.Length();
        float handleRatio = handleWorld / MathF.Max(0.0001f, length);
        float box = MathF.Max(6.0f, dlen * handleRatio);
        drawList.AddRectFilled(new NVec2(e.X - box, e.Y - box), new NVec2(e.X + box, e.Y + box), col, 1.5f);
    }

    private static void DrawAxisArc(ImDrawListPtr drawList, Vector3 origin, Vector3 axisNormal, Vector3 basisU, Vector3 basisV, float radius, float thicknessPx, NVec4 color, bool selected, Matrix4 viewProjection, NVec2 imageMin, NVec2 viewportSize)
    {
        float brightness = selected ? 0.4f : 1.0f;
        float alpha = selected ? 0.5f : 1.0f;
        NVec4 c = new NVec4(color.X * brightness, color.Y * brightness, color.Z * brightness, alpha);
        uint col = ImGui.ColorConvertFloat4ToU32(c);

        const int segments = 64;
        NVec2 prev = default;
        bool hasPrev = false;
        for (int i = 0; i <= segments; i++)
        {
            float a = (float)i / segments * MathF.PI * 2.0f;
            Vector3 p3 = origin + (basisU * MathF.Cos(a) + basisV * MathF.Sin(a)) * radius;
            Vector3 p = WorldToScreen(p3, viewProjection, viewportSize);
            if (p.Z <= 0.0f)
            {
                hasPrev = false;
                continue;
            }

            NVec2 cur = new NVec2(imageMin.X + p.X, imageMin.Y + p.Y);
            if (hasPrev)
                drawList.AddLine(prev, cur, col, thicknessPx);
            prev = cur;
            hasPrev = true;
        }
    }

    private static bool RayIntersectsCylinder(Vector3 rayOrigin, Vector3 rayDirection, Vector3 cylinderStart, Vector3 cylinderAxis, float radius, float length)
    {
        Vector3 toStart = cylinderStart - rayOrigin;
        Vector3 cross1 = Vector3.Cross(rayDirection, cylinderAxis);
        float cross1LenSq = cross1.LengthSquared;

        if (cross1LenSq < 0.0001f)
            return false;

        float dist = MathF.Abs(Vector3.Dot(toStart, cross1)) / MathF.Sqrt(cross1LenSq);
        if (dist > radius)
            return false;

        Vector3 cross2 = Vector3.Cross(toStart, cylinderAxis);
        float t = Vector3.Dot(cross2, cross1) / cross1LenSq;

        if (t < 0)
            return false;

        float projection = Vector3.Dot((rayOrigin + rayDirection * t) - cylinderStart, cylinderAxis);
        return projection >= 0 && projection <= length;
    }

    private static bool RayIntersectsArc(Vector3 rayOrigin, Vector3 rayDirection, Vector3 center, Vector3 normal, float radius, float thickness)
    {
        float denom = Vector3.Dot(normal, rayDirection);
        if (MathF.Abs(denom) < 0.0001f)
            return false;

        float t = Vector3.Dot(normal, center - rayOrigin) / denom;
        if (t < 0)
            return false;

        Vector3 intersection = rayOrigin + rayDirection * t;
        Vector3 toIntersection = intersection - center;
        float dist = toIntersection.Length;

        return MathF.Abs(dist - radius) < thickness;
    }

    public bool RayIntersectsGizmo(Vector3 rayOrigin, Vector3 rayDirection, Transform transform, TransformGizmoMode mode, Camera camera, out int selectedAxis)
    {
        selectedAxis = -1;
        Vector3 position = transform.WorldPosition;
        float scale = CalculateGizmoScale(position, camera);
        float bestDistance = float.MaxValue;
        int bestAxis = -1;

        if (mode == TransformGizmoMode.Position)
        {
            float arrowRadius = 0.05f * scale;
            float arrowLength = ArrowLength * scale;

            Vector3[] axes = { Vector3.Right, Vector3.Up, Vector3.Backward };

            for (int i = 0; i < 3; i++)
            {
                Vector3 axisDir = axes[i];
                Vector3 arrowStart = position;

                if (RayIntersectsCylinder(rayOrigin, rayDirection, arrowStart, axisDir, arrowRadius, arrowLength))
                {
                    Vector3 toStart = arrowStart - rayOrigin;
                    float t = Vector3.Dot(toStart, rayDirection);
                    if (t >= 0 && t < bestDistance)
                    {
                        bestDistance = t;
                        bestAxis = i;
                    }
                }
            }

            selectedAxis = bestAxis;
        }
        else if (mode == TransformGizmoMode.Rotation)
        {
            float arcThickness = 0.12f * scale;
            float arcRadius = RotationArcRadius * scale;

            Vector3[] normals = { Vector3.Right, Vector3.Up, Vector3.Forward };

            for (int i = 0; i < 3; i++)
            {
                Vector3 normal = normals[i];

                if (RayIntersectsArc(rayOrigin, rayDirection, position, normal, arcRadius, arcThickness))
                {
                    float denom = Vector3.Dot(normal, rayDirection);
                    if (MathF.Abs(denom) > 0.0001f)
                    {
                        float t = Vector3.Dot(normal, position - rayOrigin) / denom;
                        if (t >= 0 && t < bestDistance)
                        {
                            bestDistance = t;
                            bestAxis = i;
                        }
                    }
                }
            }

            selectedAxis = bestAxis;
        }
        else if (mode == TransformGizmoMode.Scale)
        {
            float handleRadius = 0.12f * scale;
            float lineRadius = 0.03f * scale;
            float arrowLength = ArrowLength * scale;

            Vector3[] axes = { Vector3.Right, Vector3.Up, Vector3.Backward };

            for (int i = 0; i < 3; i++)
            {
                Vector3 axisDir = axes[i];
                Vector3 handlePos = position + axisDir * arrowLength;

                float t = float.MaxValue;
                bool hit = false;

                if (RayIntersectsCylinder(rayOrigin, rayDirection, position, axisDir, lineRadius, arrowLength))
                {
                    Vector3 toStart = position - rayOrigin;
                    float proj = Vector3.Dot(toStart, rayDirection);
                    if (proj >= 0)
                    {
                        t = proj;
                        hit = true;
                    }
                }

                if (RayIntersectsCylinder(rayOrigin, rayDirection, handlePos, axisDir, handleRadius, 0.1f))
                {
                    Vector3 toHandle = handlePos - rayOrigin;
                    float proj = Vector3.Dot(toHandle, rayDirection);
                    if (proj >= 0 && proj < t)
                    {
                        t = proj;
                        hit = true;
                    }
                }

                if (hit && t < bestDistance)
                {
                    bestDistance = t;
                    bestAxis = i;
                }
            }

            selectedAxis = bestAxis;
        }

        return selectedAxis >= 0;
    }
}
