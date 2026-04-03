using System;
using Engine.Core;
using Engine.Math;

namespace Engine.Graphics;

public class Mesh : Disposable
{
    private readonly float[] _vertexData;
    private readonly uint[]? _indexData;
    private readonly int _stride;
    private readonly int _vertexCount;
    private readonly int _indexCount;
    private (Vector3 min, Vector3 max)? _bounds;

    public int IndexCount => _indexCount;
    public int VertexCount => _vertexCount;

    public Mesh(float[] vertices, uint[]? indices = null, int stride = 8)
    {
        if (vertices == null)
            throw new ArgumentNullException(nameof(vertices));
        if (stride <= 0)
            throw new ArgumentOutOfRangeException(nameof(stride));
        if (vertices.Length == 0 || (vertices.Length % stride) != 0)
            throw new ArgumentException("Vertex array length must be a positive multiple of stride.", nameof(vertices));

        _vertexData = (float[])vertices.Clone();
        _indexData = indices != null && indices.Length > 0 ? (uint[])indices.Clone() : null;
        _stride = stride;

        _vertexCount = _vertexData.Length / _stride;
        _indexCount = _indexData?.Length ?? 0;
    }

    public float[] GetVertexData()
    {
        return _vertexData;
    }
    
    public uint[]? GetIndexData()
    {
        return _indexData;
    }
    
    public int GetVertexStride()
    {
        return _stride;
    }
    
    public (Vector3 min, Vector3 max) GetBoundingBox()
    {
        if (_bounds.HasValue)
            return _bounds.Value;

        float[] vertexData = GetVertexData();
        int stride = _stride;
        
        Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        
        if (_indexData != null)
        {
            uint[]? indices = GetIndexData();
            if (indices != null)
            {
                foreach (uint index in indices)
                {
                    int offset = (int)index * stride;
                    if (offset + 2 < vertexData.Length)
                    {
                        Vector3 pos = new Vector3(vertexData[offset], vertexData[offset + 1], vertexData[offset + 2]);
                        min = new Vector3(MathF.Min(min.X, pos.X), MathF.Min(min.Y, pos.Y), MathF.Min(min.Z, pos.Z));
                        max = new Vector3(MathF.Max(max.X, pos.X), MathF.Max(max.Y, pos.Y), MathF.Max(max.Z, pos.Z));
                    }
                }
            }
        }
        else
        {
            for (int i = 0; i < _vertexCount; i++)
            {
                int offset = i * stride;
                if (offset + 2 < vertexData.Length)
                {
                    Vector3 pos = new Vector3(vertexData[offset], vertexData[offset + 1], vertexData[offset + 2]);
                    min = new Vector3(MathF.Min(min.X, pos.X), MathF.Min(min.Y, pos.Y), MathF.Min(min.Z, pos.Z));
                    max = new Vector3(MathF.Max(max.X, pos.X), MathF.Max(max.Y, pos.Y), MathF.Max(max.Z, pos.Z));
                }
            }
        }
        
        _bounds = (min, max);
        return _bounds.Value;
    }

    protected override void Dispose(bool disposing)
    {
        _bounds = null;
    }
}

