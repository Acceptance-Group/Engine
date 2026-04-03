using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Math;

namespace Engine.Graphics;

public class MaterialData
{
    public string Name { get; set; } = "New Material";
    public Vector4 DiffuseColor { get; set; } = Vector4.One;
    public Vector4 SpecularColor { get; set; } = Vector4.One;
    public Vector4 EmissionColor { get; set; } = Vector4.Zero;
    public float Shininess { get; set; } = 32.0f;
    public float Metallic { get; set; } = 0.0f;
    public float Specular { get; set; } = 0.5f;
    public float Roughness { get; set; } = 0.5f;
    public string? DiffuseMapPath { get; set; }
    public string? SpecularMapPath { get; set; }
    public string? NormalMapPath { get; set; }
    public string? MetallicMapPath { get; set; }
    public string? RoughnessMapPath { get; set; }
    public string? OcclusionMapPath { get; set; }
    public string? EmissiveMapPath { get; set; }
    public Vector2 UVScale { get; set; } = Vector2.One;
    public Vector2 UVOffset { get; set; } = Vector2.Zero;

    [JsonIgnore]
    public Vector4 BaseColor
    {
        get => DiffuseColor;
        set => DiffuseColor = value;
    }

    [JsonIgnore]
    public Vector4 EmissiveColor
    {
        get => EmissionColor;
        set => EmissionColor = value;
    }

    [JsonIgnore]
    public float Reflectance
    {
        get => Specular;
        set => Specular = value;
    }

    [JsonIgnore]
    public float Smoothness
    {
        get => 1.0f - Roughness;
        set => Roughness = 1.0f - value;
    }

    public void Save(string filePath)
    {
        var options = new JsonSerializerOptions { WriteIndented = true };
        string json = JsonSerializer.Serialize(this, options);
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        File.WriteAllText(filePath, json);
    }

    public static MaterialData Load(string filePath)
    {
        string json = File.ReadAllText(filePath);
        return JsonSerializer.Deserialize<MaterialData>(json) ?? new MaterialData();
    }
}

