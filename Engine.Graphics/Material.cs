using Engine.Core;
using Engine.Math;
using System.Runtime.InteropServices;

namespace Engine.Graphics;

[StructLayout(LayoutKind.Sequential)]
public struct PbrMaterialParams
{
    public Vector4 BaseColor;
    public Vector4 Emissive;
    public float Metallic;
    public float Roughness;
    public float Reflectance;
    public float Occlusion;
    public float NormalScale;
    public float EmissiveIntensity;
}

public class Material : Disposable
{
    private Vector4 _color = Vector4.One;
    private float _metallic = 0.0f;
    private float _specular = 0.5f;
    private float _roughness = 0.5f;
    private Vector4 _emission = Vector4.Zero;
    private float _occlusion = 1.0f;
    private float _normalScale = 1.0f;
    private float _emissiveIntensity = 1.0f;
    private Vector2 _uvScale = Vector2.One;
    private Vector2 _uvOffset = Vector2.Zero;

    private string? _baseColorTexturePath;
    private string? _metallicTexturePath;
    private string? _roughnessTexturePath;
    private string? _normalTexturePath;
    private string? _occlusionTexturePath;
    private string? _emissiveTexturePath;

    public string? BaseColorTexturePath
    {
        get => _baseColorTexturePath;
        set => _baseColorTexturePath = value;
    }

    public string? MetallicTexturePath
    {
        get => _metallicTexturePath;
        set => _metallicTexturePath = value;
    }

    public string? RoughnessTexturePath
    {
        get => _roughnessTexturePath;
        set => _roughnessTexturePath = value;
    }

    public string? NormalTexturePath
    {
        get => _normalTexturePath;
        set => _normalTexturePath = value;
    }

    public string? OcclusionTexturePath
    {
        get => _occlusionTexturePath;
        set => _occlusionTexturePath = value;
    }

    public string? EmissiveTexturePath
    {
        get => _emissiveTexturePath;
        set => _emissiveTexturePath = value;
    }

    public Vector4 Color
    {
        get => _color;
        set => _color = value;
    }

    public Vector4 BaseColor
    {
        get => _color;
        set => _color = value;
    }

    public float Metallic
    {
        get => _metallic;
        set => _metallic = value;
    }

    public float Specular
    {
        get => _specular;
        set => _specular = value;
    }

    public float Reflectance
    {
        get => _specular;
        set => _specular = value;
    }

    public float Roughness
    {
        get => _roughness;
        set => _roughness = value;
    }

    public float Smoothness
    {
        get => 1.0f - _roughness;
        set => _roughness = 1.0f - value;
    }

    public Vector4 Emission
    {
        get => _emission;
        set => _emission = value;
    }

    public Vector4 Emissive
    {
        get => _emission;
        set => _emission = value;
    }

    public float Occlusion
    {
        get => _occlusion;
        set => _occlusion = value;
    }

    public float NormalScale
    {
        get => _normalScale;
        set => _normalScale = value;
    }

    public float EmissiveIntensity
    {
        get => _emissiveIntensity;
        set => _emissiveIntensity = value;
    }

    public Vector2 UVScale
    {
        get => _uvScale;
        set => _uvScale = value;
    }

    public Vector2 UVOffset
    {
        get => _uvOffset;
        set => _uvOffset = value;
    }

    public PbrMaterialParams GetPbrParams()
    {
        PbrMaterialParams p = new();
        p.BaseColor = _color;
        p.Emissive = _emission;
        p.Metallic = _metallic;
        p.Roughness = _roughness;
        p.Reflectance = _specular;
        p.Occlusion = _occlusion;
        p.NormalScale = _normalScale;
        p.EmissiveIntensity = _emissiveIntensity;
        return p;
    }

    protected override void Dispose(bool disposing)
    {
    }
}

