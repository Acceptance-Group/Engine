using System;
using System.IO;
using Engine.Math;
using StbImageSharp;

namespace Engine.Graphics;

public sealed class TextureFileData
{
    public TextureFileData(int width, int height, Vector4[] pixels)
    {
        Width = width;
        Height = height;
        Pixels = pixels;
    }

    public int Width { get; }
    public int Height { get; }
    public Vector4[] Pixels { get; }
}

public static class TextureFileLoader
{
    private const float ByteToFloat = 1f / 255f;

    public static TextureFileData Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new ArgumentException("Texture path is empty.", nameof(path));

        string resolvedPath = Path.GetFullPath(path);
        if (!File.Exists(resolvedPath))
            throw new FileNotFoundException($"Texture file not found: {resolvedPath}", resolvedPath);

        // Use StbImageSharp for cross-platform image loading
        using FileStream stream = File.OpenRead(resolvedPath);
        
        // Configure STB to flip vertically (OpenGL convention)
        ImageResult image = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
        
        int width = image.Width;
        int height = image.Height;
        byte[] pixelData = image.Data;
        
        Vector4[] pixels = new Vector4[width * height];
        
        // Convert RGBA bytes to Vector4
        for (int i = 0; i < width * height; i++)
        {
            int index = i * 4;
            float r = pixelData[index + 0] * ByteToFloat;
            float g = pixelData[index + 1] * ByteToFloat;
            float b = pixelData[index + 2] * ByteToFloat;
            float a = pixelData[index + 3] * ByteToFloat;
            
            pixels[i] = new Vector4(r, g, b, a);
        }
        
        return new TextureFileData(width, height, pixels);
    }
}
