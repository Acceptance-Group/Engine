using System;
using Engine.Core;
using Engine.Math;

namespace Engine.Renderer;

public struct Color
{
    public float R;
    public float G;
    public float B;
    public float A;

    public Color(float r, float g, float b, float a = 1.0f)
    {
        R = r;
        G = g;
        B = b;
        A = a;
    }

    public static Color Black => new Color(0, 0, 0);
    public static Color White => new Color(1, 1, 1);
    public static Color Red => new Color(1, 0, 0);
    public static Color Green => new Color(0, 1, 0);
    public static Color Blue => new Color(0, 0, 1);
}

public static class Renderer
{
    public static void Clear(Color color)
    {
    }

    public static void EnableDepthTest(bool enable)
    {
    }

    public static void EnableBlending(bool enable)
    {
    }

    public static void SetViewport(int x, int y, int width, int height)
    {
    }

    public static void DrawIndexed(int indexCount)
    {
    }

    public static void DrawArrays(int vertexCount)
    {
    }
}

public sealed class Shader : Disposable
{
    public Shader(string vertexSource, string fragmentSource)
    {
    }

    public Shader(string computeSource)
    {
    }

    public void Use()
    {
    }

    public void SetInt(string name, int value)
    {
    }

    public void SetFloat(string name, float value)
    {
    }

    public void SetVector2(string name, Vector2 value)
    {
    }

    public void SetVector3(string name, Vector3 value)
    {
    }

    public void SetVector4(string name, Vector4 value)
    {
    }

    public void SetMatrix4(string name, Matrix4 value)
    {
    }

    protected override void Dispose(bool disposing)
    {
    }
}

public sealed class Texture : Disposable
{
    public Texture(int width, int height, IntPtr data)
    {
    }

    public void Bind(int unit)
    {
    }

    protected override void Dispose(bool disposing)
    {
    }
}

public sealed class VertexLayout
{
    public int Stride { get; private set; }

    public VertexLayout Add(string name, int size)
    {
        Stride += size;
        return this;
    }
}

public sealed class VertexBuffer : Disposable
{
    private readonly float[] _data;

    public VertexLayout Layout { get; }

    public VertexBuffer(float[] data, VertexLayout layout)
    {
        _data = (float[])data.Clone();
        Layout = layout;
    }

    public float[] GetData()
    {
        return (float[])_data.Clone();
    }

    protected override void Dispose(bool disposing)
    {
    }
}

public sealed class IndexBuffer : Disposable
{
    private readonly uint[] _data;

    public IndexBuffer(uint[] data)
    {
        _data = (uint[])data.Clone();
    }

    public uint[] GetData()
    {
        return (uint[])_data.Clone();
    }

    protected override void Dispose(bool disposing)
    {
    }
}

public sealed class VertexArray : Disposable
{
    public void SetVertexBuffer(VertexBuffer buffer)
    {
    }

    public void SetIndexBuffer(IndexBuffer buffer)
    {
    }

    public void Draw()
    {
    }

    protected override void Dispose(bool disposing)
    {
    }
}

public sealed class ShadowMap : Disposable
{
    public ShadowMap(int width, int height)
    {
    }

    public void Bind(int unit)
    {
    }

    protected override void Dispose(bool disposing)
    {
    }
}
