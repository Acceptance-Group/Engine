using System;
using System.Collections.Generic;
using System.Text;
using Engine.Math;

namespace Engine.Graphics;

public static class MaterialRegistry
{
    private static readonly Dictionary<string, MaterialData> _dataByHash = new Dictionary<string, MaterialData>(StringComparer.OrdinalIgnoreCase);

    public static string Register(MaterialData data)
    {
        string hash = ComputeHash(data);
        _dataByHash[hash] = Clone(data);
        return hash;
    }

    public static bool TryGetData(string hash, out MaterialData data)
    {
        return _dataByHash.TryGetValue(hash, out data!);
    }

    public static void Clear()
    {
        _dataByHash.Clear();
    }

    private static string ComputeHash(MaterialData data)
    {
        ulong h = 1469598103934665603UL;
        h = Fnv64(h, data.DiffuseColor);
        h = Fnv64(h, data.EmissionColor);
        h = Fnv64(h, data.Metallic);
        h = Fnv64(h, data.Specular);
        h = Fnv64(h, data.Roughness);
        h = Fnv64(h, data.UVScale);
        h = Fnv64(h, data.UVOffset);
        h = Fnv64(h, data.DiffuseMapPath);
        h = Fnv64(h, data.SpecularMapPath);
        h = Fnv64(h, data.NormalMapPath);
        h = Fnv64(h, data.MetallicMapPath);
        h = Fnv64(h, data.RoughnessMapPath);
        h = Fnv64(h, data.OcclusionMapPath);
        h = Fnv64(h, data.EmissiveMapPath);
        return h.ToString("X16");
    }

    private static ulong Fnv64(ulong h, string? s)
    {
        if (string.IsNullOrEmpty(s))
            return h;

        byte[] bytes = Encoding.UTF8.GetBytes(s);
        for (int i = 0; i < bytes.Length; i++)
        {
            h ^= bytes[i];
            h *= 1099511628211UL;
        }
        return h;
    }

    private static ulong Fnv64(ulong h, float v)
    {
        uint bits = unchecked((uint)BitConverter.SingleToInt32Bits(v));
        h ^= (byte)(bits & 0xFF);
        h *= 1099511628211UL;
        h ^= (byte)((bits >> 8) & 0xFF);
        h *= 1099511628211UL;
        h ^= (byte)((bits >> 16) & 0xFF);
        h *= 1099511628211UL;
        h ^= (byte)((bits >> 24) & 0xFF);
        h *= 1099511628211UL;
        return h;
    }

    private static ulong Fnv64(ulong h, Vector2 v)
    {
        h = Fnv64(h, v.X);
        h = Fnv64(h, v.Y);
        return h;
    }

    private static ulong Fnv64(ulong h, Vector4 v)
    {
        h = Fnv64(h, v.X);
        h = Fnv64(h, v.Y);
        h = Fnv64(h, v.Z);
        h = Fnv64(h, v.W);
        return h;
    }

    private static MaterialData Clone(MaterialData src)
    {
        return new MaterialData
        {
            Name = src.Name,
            DiffuseColor = src.DiffuseColor,
            SpecularColor = src.SpecularColor,
            EmissionColor = src.EmissionColor,
            Shininess = src.Shininess,
            Metallic = src.Metallic,
            Specular = src.Specular,
            Roughness = src.Roughness,
            DiffuseMapPath = src.DiffuseMapPath,
            SpecularMapPath = src.SpecularMapPath,
            NormalMapPath = src.NormalMapPath,
            MetallicMapPath = src.MetallicMapPath,
            RoughnessMapPath = src.RoughnessMapPath,
            OcclusionMapPath = src.OcclusionMapPath,
            EmissiveMapPath = src.EmissiveMapPath,
            UVScale = src.UVScale,
            UVOffset = src.UVOffset
        };
    }
}
