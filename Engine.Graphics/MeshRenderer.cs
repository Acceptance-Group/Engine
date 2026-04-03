using Engine.Core;
using Engine.Math;

namespace Engine.Graphics;

public class MeshRenderer : Component
{
    private Mesh? _mesh;
    private Material? _material;
    private string _materialHash = string.Empty;

    public Mesh? Mesh
    {
        get => _mesh;
        set => _mesh = value;
    }

    public Material? Material
    {
        get => _material;
        set => _material = value;
    }

    public string MaterialHash
    {
        get => _materialHash;
        set => _materialHash = value ?? string.Empty;
    }
}

