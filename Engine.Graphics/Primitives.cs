using System;
using System.Collections.Generic;
using Engine.Math;

namespace Engine.Graphics;

public static class Primitives
{
    public static Mesh CreateCube(float size = 1.0f)
    {
        float s = size * 0.5f;

        float[] baseVertices = new float[]
        {
            -s, -s, -s,  0,  0, -1,  0, 0,
             s, -s, -s,  0,  0, -1,  1, 0,
             s,  s, -s,  0,  0, -1,  1, 1,
             s,  s, -s,  0,  0, -1,  1, 1,
            -s,  s, -s,  0,  0, -1,  0, 1,
            -s, -s, -s,  0,  0, -1,  0, 0,

            -s, -s,  s,  0,  0,  1,  0, 0,
             s, -s,  s,  0,  0,  1,  1, 0,
             s,  s,  s,  0,  0,  1,  1, 1,
             s,  s,  s,  0,  0,  1,  1, 1,
            -s,  s,  s,  0,  0,  1,  0, 1,
            -s, -s,  s,  0,  0,  1,  0, 0,

            -s,  s,  s, -1,  0,  0,  1, 0,
            -s,  s, -s, -1,  0,  0,  1, 1,
            -s, -s, -s, -1,  0,  0,  0, 1,
            -s, -s, -s, -1,  0,  0,  0, 1,
            -s, -s,  s, -1,  0,  0,  0, 0,
            -s,  s,  s, -1,  0,  0,  1, 0,

             s,  s,  s,  1,  0,  0,  1, 0,
             s,  s, -s,  1,  0,  0,  1, 1,
             s, -s, -s,  1,  0,  0,  0, 1,
             s, -s, -s,  1,  0,  0,  0, 1,
             s, -s,  s,  1,  0,  0,  0, 0,
             s,  s,  s,  1,  0,  0,  1, 0,

            -s, -s, -s,  0, -1,  0,  0, 1,
             s, -s, -s,  0, -1,  0,  1, 1,
             s, -s,  s,  0, -1,  0,  1, 0,
             s, -s,  s,  0, -1,  0,  1, 0,
            -s, -s,  s,  0, -1,  0,  0, 0,
            -s, -s, -s,  0, -1,  0,  0, 1,

            -s,  s, -s,  0,  1,  0,  0, 1,
             s,  s, -s,  0,  1,  0,  1, 1,
             s,  s,  s,  0,  1,  0,  1, 0,
             s,  s,  s,  0,  1,  0,  1, 0,
            -s,  s,  s,  0,  1,  0,  0, 0,
            -s,  s, -s,  0,  1,  0,  0, 1
        };

        int vertexCount = baseVertices.Length / 8;
        float[] vertices = new float[vertexCount * 12];

        for (int vi = 0; vi < vertexCount; vi++)
        {
            int src = vi * 8;
            int dst = vi * 12;
            vertices[dst + 0] = baseVertices[src + 0];
            vertices[dst + 1] = baseVertices[src + 1];
            vertices[dst + 2] = baseVertices[src + 2];
            vertices[dst + 3] = baseVertices[src + 3];
            vertices[dst + 4] = baseVertices[src + 4];
            vertices[dst + 5] = baseVertices[src + 5];
            vertices[dst + 6] = baseVertices[src + 6];
            vertices[dst + 7] = baseVertices[src + 7];
            vertices[dst + 8] = 1.0f;
            vertices[dst + 9] = 0.0f;
            vertices[dst + 10] = 0.0f;
            vertices[dst + 11] = 1.0f;
        }

        for (int ti = 0; ti < vertexCount; ti += 3)
        {
            int i0 = ti + 0;
            int i1 = ti + 1;
            int i2 = ti + 2;

            int o0 = i0 * 12;
            int o1 = i1 * 12;
            int o2 = i2 * 12;

            Vector3 p0 = new Vector3(vertices[o0 + 0], vertices[o0 + 1], vertices[o0 + 2]);
            Vector3 p1 = new Vector3(vertices[o1 + 0], vertices[o1 + 1], vertices[o1 + 2]);
            Vector3 p2 = new Vector3(vertices[o2 + 0], vertices[o2 + 1], vertices[o2 + 2]);

            Vector2 uv0 = new Vector2(vertices[o0 + 6], vertices[o0 + 7]);
            Vector2 uv1 = new Vector2(vertices[o1 + 6], vertices[o1 + 7]);
            Vector2 uv2 = new Vector2(vertices[o2 + 6], vertices[o2 + 7]);

            Vector3 dp1 = p1 - p0;
            Vector3 dp2 = p2 - p0;
            Vector2 duv1 = new Vector2(uv1.X - uv0.X, uv1.Y - uv0.Y);
            Vector2 duv2 = new Vector2(uv2.X - uv0.X, uv2.Y - uv0.Y);

            float r = (duv1.X * duv2.Y - duv1.Y * duv2.X);
            Vector3 t = new Vector3(1, 0, 0);
            Vector3 b = new Vector3(0, 1, 0);

            if (MathF.Abs(r) > 1e-8f)
            {
                float invR = 1.0f / r;
                t = (dp1 * duv2.Y - dp2 * duv1.Y) * invR;
                b = (dp2 * duv1.X - dp1 * duv2.X) * invR;
            }

            Vector3 n = new Vector3(vertices[o0 + 3], vertices[o0 + 4], vertices[o0 + 5]).Normalized();
            t = (t - n * Vector3.Dot(n, t)).Normalized();
            float w = Vector3.Dot(Vector3.Cross(n, t), b) < 0.0f ? -1.0f : 1.0f;

            vertices[o0 + 8] = t.X; vertices[o0 + 9] = t.Y; vertices[o0 + 10] = t.Z; vertices[o0 + 11] = w;
            vertices[o1 + 8] = t.X; vertices[o1 + 9] = t.Y; vertices[o1 + 10] = t.Z; vertices[o1 + 11] = w;
            vertices[o2 + 8] = t.X; vertices[o2 + 9] = t.Y; vertices[o2 + 10] = t.Z; vertices[o2 + 11] = w;
        }

        return new Mesh(vertices, null, stride: 12);
    }

    public static Mesh CreateSphere(float radius = 1.0f, int segments = 32)
    {
        var vertices = new List<float>();
        var indices = new List<uint>();

        for (int y = 0; y <= segments; y++)
        {
            float theta = MathF.PI * y / segments;
            float sinTheta = MathF.Sin(theta);
            float cosTheta = MathF.Cos(theta);

            for (int x = 0; x <= segments; x++)
            {
                float phi = 2.0f * MathF.PI * x / segments;
                float sinPhi = MathF.Sin(phi);
                float cosPhi = MathF.Cos(phi);

                Vector3 position = new Vector3(
                    cosPhi * sinTheta,
                    cosTheta,
                    sinPhi * sinTheta
                ) * radius;

                Vector3 normal = position.Normalized();
                Vector2 texCoord = new Vector2((float)x / segments, (float)y / segments);

                Vector3 tangent = new Vector3(-sinPhi, 0.0f, cosPhi).Normalized();
                if (tangent.LengthSquared < 1e-8f)
                    tangent = Vector3.Right;

                vertices.Add(position.X);
                vertices.Add(position.Y);
                vertices.Add(position.Z);
                vertices.Add(normal.X);
                vertices.Add(normal.Y);
                vertices.Add(normal.Z);
                vertices.Add(texCoord.X);
                vertices.Add(texCoord.Y);
                vertices.Add(tangent.X);
                vertices.Add(tangent.Y);
                vertices.Add(tangent.Z);
                vertices.Add(1.0f);
            }
        }

        for (int y = 0; y < segments; y++)
        {
            for (int x = 0; x < segments; x++)
            {
                uint first = (uint)(y * (segments + 1) + x);
                uint second = (uint)(first + segments + 1);

                indices.Add(first);
                indices.Add(second);
                indices.Add(first + 1);

                indices.Add(second);
                indices.Add(second + 1);
                indices.Add(first + 1);
            }
        }

        return new Mesh(vertices.ToArray(), indices.ToArray(), stride: 12);
    }
}

