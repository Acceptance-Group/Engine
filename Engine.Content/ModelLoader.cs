using System;
using System.Collections.Generic;
using System.Linq;
using Assimp;
using Engine.Core;
using Engine.Graphics;
using Engine.Math;

namespace Engine.Content;

public static class ModelLoader
{
    public static Engine.Graphics.Mesh? LoadMesh(string filePath)
    {
        using var context = new AssimpContext();
        var scene = context.ImportFile(filePath, PostProcessSteps.Triangulate | PostProcessSteps.FlipUVs | PostProcessSteps.GenerateNormals | PostProcessSteps.CalculateTangentSpace);

        if (scene == null || !scene.HasMeshes)
            return null;

        var allVertices = new List<float>();
        var allIndices = new List<uint>();
        uint indexOffset = 0;

        foreach (Assimp.Mesh mesh in scene.Meshes)
        {
            if (!mesh.HasVertices)
                continue;

            for (int i = 0; i < mesh.VertexCount; i++)
            {
                var vertex = mesh.Vertices[i];
                allVertices.Add(vertex.X);
                allVertices.Add(vertex.Y);
                allVertices.Add(vertex.Z);

                if (mesh.HasNormals)
                {
                    var normal = mesh.Normals[i];
                    allVertices.Add(normal.X);
                    allVertices.Add(normal.Y);
                    allVertices.Add(normal.Z);
                }
                else
                {
                    allVertices.Add(0);
                    allVertices.Add(1);
                    allVertices.Add(0);
                }

                if (mesh.HasTextureCoords(0))
                {
                    var texCoord = mesh.TextureCoordinateChannels[0][i];
                    allVertices.Add(texCoord.X);
                    allVertices.Add(texCoord.Y);
                }
                else
                {
                    allVertices.Add(0);
                    allVertices.Add(0);
                }

                if (mesh.HasTangentBasis)
                {
                    var t = mesh.Tangents[i];
                    var b = mesh.BiTangents[i];
                    var n = mesh.HasNormals ? mesh.Normals[i] : new Vector3D(0, 1, 0);

                    Vector3 nn = new Vector3(n.X, n.Y, n.Z).Normalized();
                    Vector3 tt = new Vector3(t.X, t.Y, t.Z).Normalized();
                    Vector3 bb = new Vector3(b.X, b.Y, b.Z).Normalized();

                    float w = Vector3.Dot(Vector3.Cross(nn, tt), bb) < 0.0f ? -1.0f : 1.0f;
                    allVertices.Add(tt.X);
                    allVertices.Add(tt.Y);
                    allVertices.Add(tt.Z);
                    allVertices.Add(w);
                }
                else
                {
                    allVertices.Add(1);
                    allVertices.Add(0);
                    allVertices.Add(0);
                    allVertices.Add(1);
                }
            }

            if (mesh.HasFaces)
            {
                foreach (var face in mesh.Faces)
                {
                    if (face.IndexCount == 3)
                    {
                        allIndices.Add(indexOffset + (uint)face.Indices[0]);
                        allIndices.Add(indexOffset + (uint)face.Indices[1]);
                        allIndices.Add(indexOffset + (uint)face.Indices[2]);
                    }
                }
            }

            indexOffset += (uint)mesh.VertexCount;
        }

        if (allVertices.Count == 0)
            return null;

        return new Engine.Graphics.Mesh(allVertices.ToArray(), allIndices.ToArray(), stride: 12);
    }
}

