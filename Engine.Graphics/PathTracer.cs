using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Graphics.OpenGL4;
using Engine.Core;
using Engine.Math;
using Engine.Renderer;

namespace Engine.Graphics;

public class PathTracer : PostProcessingEffect
{
    private const int LOCAL_SIZE_X = 8;
    private const int LOCAL_SIZE_Y = 8;
    private const int MAX_LIGHTS = 32;

    private Shader? _traceShader;
    private Shader? _temporalShader;
    private Shader? _atrousShader;
    private Shader? _compositeShader;
    private uint _resultTexture;

    private uint _diffuseAccumTexture;
    private uint _diffuseAccumTextureB;
    private uint _diffuseMomentsTexture;
    private uint _diffuseMomentsTextureB;
    private uint _diffuseCurrentTexture;

    private uint _specularAccumTexture;
    private uint _specularAccumTextureB;
    private uint _specularMomentsTexture;
    private uint _specularMomentsTextureB;
    private uint _specularCurrentTexture;

    private uint _albedoTexture;
    private uint _normalRoughnessTexture;
    private uint _hitDistanceTexture;

    private int _width;
    private int _height;
    private PathTracingSettings _settings;
    private Camera? _camera;
    private int _frameCount;
    private uint _basicDataUBO;
    private int _lightType;
    private Vector3 _lightDirection;
    private Vector3 _lightPosition;
    private Vector3 _lightColor;
    private float _lightRange;
    private float _spotCosAngle;
    private Light[] _lights = Array.Empty<Light>();
    private float[] _lightCdf = Array.Empty<float>();
    private float[] _lightWeights = Array.Empty<float>();
    private uint _depthTexture;
    private uint _colorTexture;
    private uint _normalTexture;
    private uint _velocityTexture;
    private uint _prevDepthTexture;

    private uint _depthCopyReadFbo;
    private uint _depthCopyDrawFbo;

    private uint _triangleSSBO;
    private uint _bvhSSBO;
    private int _triangleCount;
    private int _bvhNodeCount;
    private Scene? _currentScene;
    private int _sceneHash;
    private int _lastSceneHash = -1;
    private int _cameraHash;
    private bool _needsFullReset;
    private Vector3 _lastCameraPosition;
    private Quaternion _lastCameraRotation;
    private float _lastCameraFov;
    private float _lastCameraAspect;
    private float _lastCameraNear;
    private float _lastCameraFar;
    private bool _hasLastCameraState;
    private int _cameraStillFrames;
    private bool _cameraMovedSignificantly;
    private bool _historyPing;
    private Matrix4 _prevViewProjectionMatrix;
    private bool _hasPrevViewProjection;

    public uint Texture => _resultTexture;

    public PathTracer(int width, int height, PathTracingSettings settings)
    {
        _width = width;
        _height = height;
        _settings = settings;
        _needsFullReset = true;
        _cameraMovedSignificantly = false;
        _lastCameraPosition = Vector3.Zero;
        _lastCameraRotation = Quaternion.Identity;
        _lastCameraFov = 0.0f;
        _lastCameraAspect = 0.0f;
        _lastCameraNear = 0.0f;
        _lastCameraFar = 0.0f;
        _hasLastCameraState = false;
        _cameraStillFrames = 0;
        _historyPing = false;
        _prevViewProjectionMatrix = Matrix4.Identity;
        _hasPrevViewProjection = false;
        _lightType = (int)LightType.Directional;
        _lightDirection = new Vector3(0.0f, -1.0f, 0.0f);
        _lightPosition = Vector3.Zero;
        _lightColor = Vector3.One;
        _lightRange = 10.0f;
        _spotCosAngle = 0.8660254f;
        CreateTextures();
        CreateUBOs();
        CreateSSBOs();
        CreateShaders();
    }

    public void SetTextures(uint colorTexture, uint depthTexture, uint normalTexture = 0, uint velocityTexture = 0)
    {
        _colorTexture = colorTexture;
        _depthTexture = depthTexture;
        _normalTexture = normalTexture;
        _velocityTexture = velocityTexture;
    }

    public void UpdateScene(Scene scene)
    {
        _currentScene = scene;
        int newHash = ComputeSceneHash(scene);
        bool sceneChanged = (newHash != _sceneHash);

        if (sceneChanged)
        {
            _lastSceneHash = _sceneHash;
            _sceneHash = newHash;
            _needsFullReset = true;
        }

        if (sceneChanged)
        {
            UpdateGeometry(scene);
        }
    }

    public void UpdateCamera(Camera camera)
    {
        if (camera == null)
            return;

        if (!_hasLastCameraState)
        {
            _lastCameraPosition = camera.Position;
            _lastCameraRotation = camera.Rotation;
            _lastCameraFov = camera.FOV;
            _lastCameraAspect = camera.AspectRatio;
            _lastCameraNear = camera.NearPlane;
            _lastCameraFar = camera.FarPlane;
            _hasLastCameraState = true;
            _cameraMovedSignificantly = false;
        }
        else
        {
            float moveDistance = (camera.Position - _lastCameraPosition).Length;
            float rotDot = System.MathF.Abs(Quaternion.Dot(camera.Rotation, _lastCameraRotation));
            float rotDelta = 1.0f - System.MathF.Min(1.0f, rotDot);
            float fovDelta = System.MathF.Abs(camera.FOV - _lastCameraFov);
            float aspectDelta = System.MathF.Abs(camera.AspectRatio - _lastCameraAspect);
            float nearDelta = System.MathF.Abs(camera.NearPlane - _lastCameraNear);
            float farDelta = System.MathF.Abs(camera.FarPlane - _lastCameraFar);

            _cameraMovedSignificantly =
                moveDistance > 0.02f ||
                rotDelta > 0.0005f ||
                fovDelta > 0.0005f ||
                aspectDelta > 0.0005f ||
                nearDelta > 0.0005f ||
                farDelta > 0.01f;

            _lastCameraPosition = camera.Position;
            _lastCameraRotation = camera.Rotation;
            _lastCameraFov = camera.FOV;
            _lastCameraAspect = camera.AspectRatio;
            _lastCameraNear = camera.NearPlane;
            _lastCameraFar = camera.FarPlane;
        }

        if (_cameraMovedSignificantly)
            _cameraStillFrames = 0;
        else
            _cameraStillFrames = System.Math.Min(_cameraStillFrames + 1, 1000);

        _camera = camera;
        UpdateBasicDataUBO();
    }

    public void SetLights(Light[]? lights)
    {
        _lights = lights ?? Array.Empty<Light>();

        Light? primary = null;
        for (int i = 0; i < _lights.Length; i++)
        {
            var l = _lights[i];
            if (l != null && l.Enabled && l.GameObject?.Active == true && l.Type == LightType.Directional)
            {
                primary = l;
                break;
            }
        }

        primary ??= _lights.Length > 0 ? _lights[0] : null;
        SetLight(primary);
    }

    private static float Luminance(Vector3 rgb)
    {
        return rgb.X * 0.2126f + rgb.Y * 0.7152f + rgb.Z * 0.0722f;
    }

    private static int QuantizeToInt(float v, float step)
    {
        if (step <= 0.0f)
            step = 0.001f;
        return (int)System.MathF.Round(v / step);
    }

    private static int HashQuantizedVector3(Vector3 v, float step)
    {
        return System.HashCode.Combine(
            QuantizeToInt(v.X, step),
            QuantizeToInt(v.Y, step),
            QuantizeToInt(v.Z, step));
    }

    private static int HashQuantizedQuaternion(Quaternion q, float step)
    {
        q = q.Normalized();
        if (q.W < 0.0f || (q.W == 0.0f && (q.X < 0.0f || (q.X == 0.0f && (q.Y < 0.0f || (q.Y == 0.0f && q.Z < 0.0f))))))
            q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        return System.HashCode.Combine(
            QuantizeToInt(q.X, step),
            QuantizeToInt(q.Y, step),
            QuantizeToInt(q.Z, step),
            QuantizeToInt(q.W, step));
    }

    private static float ComputeLightWeight(Light l)
    {
        float lum = System.Math.Max(0.0f, Luminance(l.LightColor));
        if (lum < 0.0001f)
            return 0.0f;

        if (l.Type == LightType.Directional)
        {
            return lum;
        }

        float range = System.Math.Max(0.001f, l.Range);
        float range2 = range * range;
        float typeScale = l.Type == LightType.Spot ? 0.8f : 1.0f;
        return lum * range2 * typeScale;
    }

    private void EnsureLightCdfCapacity(int count)
    {
        if (_lightCdf.Length < count)
            _lightCdf = new float[count];
        if (_lightWeights.Length < count)
            _lightWeights = new float[count];
    }

    public void SetLight(Light? light)
    {
        if (light == null)
        {
            _lightType = (int)LightType.Directional;
            _lightDirection = new Vector3(0.0f, -1.0f, 0.0f);
            _lightPosition = Vector3.Zero;
            _lightColor = Vector3.One;
            _lightRange = 10.0f;
            _spotCosAngle = 0.8660254f;
        }
        else
        {
            _lightType = (int)light.Type;
            _lightDirection = light.WorldDirection;
            _lightPosition = light.WorldPosition;
            _lightColor = light.LightColor;
            _lightRange = light.Range;
            _spotCosAngle = light.SpotCosAngle;
        }

        UpdateBasicDataUBO();
    }

    private int ComputeSceneHash(Scene scene)
    {
        var renderers = scene.FindObjectsOfType<MeshRenderer>();
        int hash = 0;
        foreach (var renderer in renderers)
        {
            if (renderer.Mesh != null && renderer.Transform != null)
            {
                hash ^= renderer.Mesh.VertexCount.GetHashCode();
                hash ^= renderer.Mesh.IndexCount.GetHashCode();
                hash ^= HashQuantizedVector3(renderer.Transform.Position, 0.001f);
                hash ^= HashQuantizedVector3(renderer.Transform.Scale, 0.001f);
                hash ^= HashQuantizedQuaternion(renderer.Transform.Rotation, 0.001f);
                hash ^= (renderer.MaterialHash ?? string.Empty).Trim().GetHashCode(StringComparison.OrdinalIgnoreCase);
                if (renderer.Material != null)
                {
                    hash ^= renderer.Material.Color.GetHashCode();
                    hash ^= renderer.Material.Metallic.GetHashCode();
                    hash ^= renderer.Material.Specular.GetHashCode();
                    hash ^= renderer.Material.Roughness.GetHashCode();
                    hash ^= renderer.Material.Emission.GetHashCode();
                }
            }
        }

        var lights = scene.FindObjectsOfType<Light>();
        foreach (var l in lights)
        {
            if (l == null || !l.Enabled || l.GameObject?.Active != true)
                continue;
            hash ^= ((int)l.Type).GetHashCode();
            hash ^= HashQuantizedVector3(l.WorldPosition, 0.001f);
            hash ^= HashQuantizedVector3(l.WorldDirection, 0.001f);
            hash ^= l.LightColor.GetHashCode();
            hash ^= l.Range.GetHashCode();
            hash ^= l.SpotCosAngle.GetHashCode();
            hash ^= l.CastShadows.GetHashCode();
        }
        return hash;
    }

    private struct FrustumPlane
    {
        public Vector3 Normal;
        public float Distance;
    }

    private FrustumPlane[] ExtractFrustumPlanes(Matrix4 viewProj)
    {
        FrustumPlane[] planes = new FrustumPlane[6];

        planes[0].Normal.X = viewProj.M14 + viewProj.M11;
        planes[0].Normal.Y = viewProj.M24 + viewProj.M21;
        planes[0].Normal.Z = viewProj.M34 + viewProj.M31;
        planes[0].Distance = viewProj.M44 + viewProj.M41;

        planes[1].Normal.X = viewProj.M14 - viewProj.M11;
        planes[1].Normal.Y = viewProj.M24 - viewProj.M21;
        planes[1].Normal.Z = viewProj.M34 - viewProj.M31;
        planes[1].Distance = viewProj.M44 - viewProj.M41;

        planes[2].Normal.X = viewProj.M14 + viewProj.M12;
        planes[2].Normal.Y = viewProj.M24 + viewProj.M22;
        planes[2].Normal.Z = viewProj.M34 + viewProj.M32;
        planes[2].Distance = viewProj.M44 + viewProj.M42;

        planes[3].Normal.X = viewProj.M14 - viewProj.M12;
        planes[3].Normal.Y = viewProj.M24 - viewProj.M22;
        planes[3].Normal.Z = viewProj.M34 - viewProj.M32;
        planes[3].Distance = viewProj.M44 - viewProj.M42;

        planes[4].Normal.X = viewProj.M14 + viewProj.M13;
        planes[4].Normal.Y = viewProj.M24 + viewProj.M23;
        planes[4].Normal.Z = viewProj.M34 + viewProj.M33;
        planes[4].Distance = viewProj.M44 + viewProj.M43;

        planes[5].Normal.X = viewProj.M14 - viewProj.M13;
        planes[5].Normal.Y = viewProj.M24 - viewProj.M23;
        planes[5].Normal.Z = viewProj.M34 - viewProj.M33;
        planes[5].Distance = viewProj.M44 - viewProj.M43;

        for (int i = 0; i < 6; i++)
        {
            float length = planes[i].Normal.Length;
            if (length > 0.0001f)
            {
                planes[i].Normal = planes[i].Normal / length;
                planes[i].Distance = planes[i].Distance / length;
            }
        }

        return planes;
    }

    private bool IsTriangleInFrustum(Triangle tri, FrustumPlane[] planes, float margin = 0.0f)
    {
        Vector3[] vertices = { tri.V0, tri.V1, tri.V2 };

        for (int p = 0; p < 6; p++)
        {
            bool allOutside = true;
            for (int v = 0; v < 3; v++)
            {
                float distance = Vector3.Dot(planes[p].Normal, vertices[v]) + planes[p].Distance + margin;
                if (distance >= -0.01f)
                {
                    allOutside = false;
                    break;
                }
            }
            if (allOutside)
                return false;
        }

        return true;
    }

    private void UpdateGeometry(Scene scene)
    {
        var renderers = scene.FindObjectsOfType<MeshRenderer>();
        var triangles = new List<Triangle>();

        foreach (var renderer in renderers)
        {
            if (renderer.Mesh == null || renderer.Transform == null)
                continue;

            var mesh = renderer.Mesh;
            var transform = renderer.Transform;
            Matrix4 modelMatrix = transform.WorldMatrix;

            float[] vertexData = mesh.GetVertexData();
            uint[]? indexData = mesh.GetIndexData();
            int stride = mesh.GetVertexStride();

            Vector3 materialAlbedo = Vector3.One;
            float materialMetallic = 0.0f;
            float materialRoughness = 0.5f;
            float materialSpecular = 0.5f;
            Vector3 materialEmission = Vector3.Zero;
            if (!string.IsNullOrWhiteSpace(renderer.MaterialHash) && MaterialRegistry.TryGetData(renderer.MaterialHash.Trim(), out var hashData))
            {
                materialAlbedo = new Vector3(hashData.DiffuseColor.X, hashData.DiffuseColor.Y, hashData.DiffuseColor.Z);
                materialMetallic = hashData.Metallic;
                materialRoughness = hashData.Roughness;
                materialSpecular = hashData.Specular;
                materialEmission = new Vector3(hashData.EmissionColor.X, hashData.EmissionColor.Y, hashData.EmissionColor.Z);
            }
            else if (renderer.Material != null)
            {
                var color = renderer.Material.Color;
                materialAlbedo = new Vector3(color.X, color.Y, color.Z);
                materialMetallic = renderer.Material.Metallic;
                materialRoughness = renderer.Material.Roughness;
                materialSpecular = renderer.Material.Specular;
                var e = renderer.Material.Emission;
                materialEmission = new Vector3(e.X, e.Y, e.Z);
            }

            if (indexData != null && indexData.Length > 0)
            {
                for (int i = 0; i < indexData.Length; i += 3)
                {
                    if (i + 2 >= indexData.Length) break;

                    var tri = ExtractTriangle(vertexData, indexData, i, stride, modelMatrix, materialAlbedo, materialMetallic, materialRoughness, materialSpecular, materialEmission);
                    if (tri.HasValue)
                    {
                        triangles.Add(tri.Value);
                    }
                }
            }
            else
            {
                int vertexCount = vertexData.Length / stride;
                for (int i = 0; i < vertexCount; i += 3)
                {
                    if (i + 2 >= vertexCount) break;
                    var tri = ExtractTriangle(vertexData, null, i, stride, modelMatrix, materialAlbedo, materialMetallic, materialRoughness, materialSpecular, materialEmission);
                    if (tri.HasValue)
                    {
                        triangles.Add(tri.Value);
                    }
                }
            }
        }

        _triangleCount = triangles.Count;

        if (_triangleCount == 0)
        {
            return;
        }

        var bvh = BuildBVH(triangles);
        _bvhNodeCount = bvh.Count;

        UploadGeometry(triangles, bvh);
    }

    private Triangle? ExtractTriangle(float[] vertexData, uint[]? indices, int startIndex, int stride, Matrix4 transform, Vector3 materialAlbedo, float materialMetallic, float materialRoughness, float materialSpecular, Vector3 materialEmission)
    {
        Vector3[] positions = new Vector3[3];
        Vector3[] normals = new Vector3[3];

        for (int i = 0; i < 3; i++)
        {
            int idx;
            if (indices != null)
            {
                if (startIndex + i >= indices.Length) return null;
                idx = (int)indices[startIndex + i] * stride;
            }
            else
            {
                idx = (startIndex + i) * stride;
            }

            if (idx + 2 >= vertexData.Length) return null;

            Vector3 pos = new Vector3(vertexData[idx], vertexData[idx + 1], vertexData[idx + 2]);
            Vector4 pos4 = new Vector4(pos.X, pos.Y, pos.Z, 1.0f);
            Vector4 transformedPos = transform * pos4;
            positions[i] = new Vector3(transformedPos.X, transformedPos.Y, transformedPos.Z);

            if (idx + 5 < vertexData.Length)
            {
                Vector3 normal = new Vector3(vertexData[idx + 3], vertexData[idx + 4], vertexData[idx + 5]);
                Vector4 normal4 = new Vector4(normal.X, normal.Y, normal.Z, 0.0f);
                Vector4 transformedNormal = transform * normal4;
                normals[i] = new Vector3(transformedNormal.X, transformedNormal.Y, transformedNormal.Z).Normalized();
            }
            else
            {
                normals[i] = new Vector3(0, 1, 0);
            }
        }

        return new Triangle
        {
            V0 = positions[0],
            V1 = positions[1],
            V2 = positions[2],
            N0 = normals[0],
            N1 = normals[1],
            N2 = normals[2],
            Albedo = materialAlbedo,
            Metallic = materialMetallic,
            Roughness = materialRoughness,
            Specular = materialSpecular,
            Emission = materialEmission
        };
    }

    private List<BVHNode> BuildBVH(List<Triangle> triangles)
    {
        var nodes = new List<BVHNode>();
        BuildBVHRecursive(triangles, 0, triangles.Count, nodes, 0);
        _bvhNodeCount = nodes.Count;
        return nodes;
    }

    private int BuildBVHRecursive(List<Triangle> triangles, int start, int end, List<BVHNode> nodes, int depth)
    {
        if (start >= end) return -1;

        BVHNode node = new BVHNode();
        int nodeIndex = nodes.Count;

        if (end - start == 1)
        {
            var tri = triangles[start];
            node.Min = new Vector3(
                MathF.Min(MathF.Min(tri.V0.X, tri.V1.X), tri.V2.X),
                MathF.Min(MathF.Min(tri.V0.Y, tri.V1.Y), tri.V2.Y),
                MathF.Min(MathF.Min(tri.V0.Z, tri.V1.Z), tri.V2.Z)
            );
            node.Max = new Vector3(
                MathF.Max(MathF.Max(tri.V0.X, tri.V1.X), tri.V2.X),
                MathF.Max(MathF.Max(tri.V0.Y, tri.V1.Y), tri.V2.Y),
                MathF.Max(MathF.Max(tri.V0.Z, tri.V1.Z), tri.V2.Z)
            );
            node.TriangleIndex = start;
            node.LeftChild = -1;
            node.RightChild = -1;
            nodes.Add(node);
            return nodeIndex;
        }

        Vector3 min = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        Vector3 max = new Vector3(float.MinValue, float.MinValue, float.MinValue);
        for (int i = start; i < end; i++)
        {
            var tri = triangles[i];
            Vector3 triMin = new Vector3(
                MathF.Min(MathF.Min(tri.V0.X, tri.V1.X), tri.V2.X),
                MathF.Min(MathF.Min(tri.V0.Y, tri.V1.Y), tri.V2.Y),
                MathF.Min(MathF.Min(tri.V0.Z, tri.V1.Z), tri.V2.Z)
            );
            Vector3 triMax = new Vector3(
                MathF.Max(MathF.Max(tri.V0.X, tri.V1.X), tri.V2.X),
                MathF.Max(MathF.Max(tri.V0.Y, tri.V1.Y), tri.V2.Y),
                MathF.Max(MathF.Max(tri.V0.Z, tri.V1.Z), tri.V2.Z)
            );
            min = new Vector3(MathF.Min(min.X, triMin.X), MathF.Min(min.Y, triMin.Y), MathF.Min(min.Z, triMin.Z));
            max = new Vector3(MathF.Max(max.X, triMax.X), MathF.Max(max.Y, triMax.Y), MathF.Max(max.Z, triMax.Z));
        }

        node.Min = min;
        node.Max = max;
        nodes.Add(node);

        int axis = depth % 3;
        float center = 0.0f;
        if (axis == 0)
            center = (min.X + max.X) * 0.5f;
        else if (axis == 1)
            center = (min.Y + max.Y) * 0.5f;
        else
            center = (min.Z + max.Z) * 0.5f;

        int mid = start;
        for (int i = start; i < end; i++)
        {
            var tri = triangles[i];
            Vector3 triCenter = (tri.V0 + tri.V1 + tri.V2) / 3.0f;
            float triCenterAxis = axis == 0 ? triCenter.X : (axis == 1 ? triCenter.Y : triCenter.Z);
            if (triCenterAxis < center)
            {
                var temp = triangles[mid];
                triangles[mid] = triangles[i];
                triangles[i] = temp;
                mid++;
            }
        }

        if (mid == start || mid == end)
            mid = (start + end) / 2;

        node.LeftChild = BuildBVHRecursive(triangles, start, mid, nodes, depth + 1);
        node.RightChild = BuildBVHRecursive(triangles, mid, end, nodes, depth + 1);

        nodes[nodeIndex] = node;

        return nodeIndex;
    }

    private void UploadGeometry(List<Triangle> triangles, List<BVHNode> bvhNodes)
    {
        unsafe
        {
            int triangleSize = sizeof(float) * 27;

            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _triangleSSBO);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, triangles.Count * triangleSize, IntPtr.Zero, BufferUsageHint.StaticDraw);

            float* triangleData = (float*)GL.MapBuffer(BufferTarget.ShaderStorageBuffer, BufferAccess.WriteOnly);
            for (int i = 0; i < triangles.Count; i++)
            {
                var tri = triangles[i];
                int offset = i * 27;
                triangleData[offset + 0] = tri.V0.X; triangleData[offset + 1] = tri.V0.Y; triangleData[offset + 2] = tri.V0.Z;
                triangleData[offset + 3] = tri.V1.X; triangleData[offset + 4] = tri.V1.Y; triangleData[offset + 5] = tri.V1.Z;
                triangleData[offset + 6] = tri.V2.X; triangleData[offset + 7] = tri.V2.Y; triangleData[offset + 8] = tri.V2.Z;
                triangleData[offset + 9] = tri.N0.X; triangleData[offset + 10] = tri.N0.Y; triangleData[offset + 11] = tri.N0.Z;
                triangleData[offset + 12] = tri.N1.X; triangleData[offset + 13] = tri.N1.Y; triangleData[offset + 14] = tri.N1.Z;
                triangleData[offset + 15] = tri.N2.X; triangleData[offset + 16] = tri.N2.Y; triangleData[offset + 17] = tri.N2.Z;
                triangleData[offset + 18] = tri.Albedo.X; triangleData[offset + 19] = tri.Albedo.Y; triangleData[offset + 20] = tri.Albedo.Z;
                triangleData[offset + 21] = tri.Metallic;
                triangleData[offset + 22] = tri.Roughness;
                triangleData[offset + 23] = tri.Specular;
                triangleData[offset + 24] = tri.Emission.X;
                triangleData[offset + 25] = tri.Emission.Y;
                triangleData[offset + 26] = tri.Emission.Z;
            }
            GL.UnmapBuffer(BufferTarget.ShaderStorageBuffer);

            int bvhNodeSize = sizeof(float) * 9;
            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, _bvhSSBO);
            GL.BufferData(BufferTarget.ShaderStorageBuffer, bvhNodes.Count * bvhNodeSize, IntPtr.Zero, BufferUsageHint.StaticDraw);

            float* bvhData = (float*)GL.MapBuffer(BufferTarget.ShaderStorageBuffer, BufferAccess.WriteOnly);
            for (int i = 0; i < bvhNodes.Count; i++)
            {
                var node = bvhNodes[i];
                int offset = i * 9;
                bvhData[offset + 0] = node.Min.X;
                bvhData[offset + 1] = node.Min.Y;
                bvhData[offset + 2] = node.Min.Z;
                bvhData[offset + 3] = node.Max.X;
                bvhData[offset + 4] = node.Max.Y;
                bvhData[offset + 5] = node.Max.Z;
                bvhData[offset + 6] = (float)node.LeftChild;
                bvhData[offset + 7] = (float)node.RightChild;
                bvhData[offset + 8] = (float)node.TriangleIndex;
            }
            GL.UnmapBuffer(BufferTarget.ShaderStorageBuffer);

            GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
        }
    }

    private void CreateTextures()
    {
        _resultTexture = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _resultTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _diffuseAccumTexture = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _diffuseAccumTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _diffuseAccumTextureB = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _diffuseAccumTextureB);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _diffuseMomentsTexture = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _diffuseMomentsTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _diffuseMomentsTextureB = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _diffuseMomentsTextureB);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _diffuseCurrentTexture = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _diffuseCurrentTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _specularAccumTexture = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _specularAccumTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _specularAccumTextureB = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _specularAccumTextureB);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _specularMomentsTexture = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _specularMomentsTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _specularMomentsTextureB = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _specularMomentsTextureB);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _specularCurrentTexture = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _specularCurrentTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _albedoTexture = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _albedoTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _normalRoughnessTexture = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _normalRoughnessTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _hitDistanceTexture = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _hitDistanceTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _prevDepthTexture = (uint)GL.GenTexture();
        GL.BindTexture(TextureTarget.Texture2D, _prevDepthTexture);
        GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.DepthComponent32f, _width, _height, 0, PixelFormat.DepthComponent, PixelType.Float, IntPtr.Zero);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Nearest);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        GL.BindTexture(TextureTarget.Texture2D, 0);

        _depthCopyReadFbo = (uint)GL.GenFramebuffer();
        _depthCopyDrawFbo = (uint)GL.GenFramebuffer();
    }

    private void CreateUBOs()
    {
        _basicDataUBO = (uint)GL.GenBuffer();
        GL.BindBuffer(BufferTarget.UniformBuffer, _basicDataUBO);
        int basicDataSize = sizeof(float) * 16 * 2 + sizeof(float) * 4 * 3;
        GL.BufferData(BufferTarget.UniformBuffer, basicDataSize, IntPtr.Zero, BufferUsageHint.DynamicDraw);
        GL.BindBufferBase(BufferRangeTarget.UniformBuffer, 0, _basicDataUBO);
        GL.BindBuffer(BufferTarget.UniformBuffer, 0);
    }

    private void CreateSSBOs()
    {
        _triangleSSBO = (uint)GL.GenBuffer();
        _bvhSSBO = (uint)GL.GenBuffer();
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, _triangleSSBO);
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 2, _bvhSSBO);
        GL.BindBuffer(BufferTarget.ShaderStorageBuffer, 0);
    }

    private void UpdateBasicDataUBO()
    {
        if (_camera == null) return;

        Matrix4 invProj = _camera.ProjectionMatrix.Inverse();
        Matrix4 invView = _camera.ViewMatrix.Inverse();

        GL.BindBuffer(BufferTarget.UniformBuffer, _basicDataUBO);

        unsafe
        {
            float* data = stackalloc float[16];

            data[0] = invProj.M11; data[1] = invProj.M21; data[2] = invProj.M31; data[3] = invProj.M41;
            data[4] = invProj.M12; data[5] = invProj.M22; data[6] = invProj.M32; data[7] = invProj.M42;
            data[8] = invProj.M13; data[9] = invProj.M23; data[10] = invProj.M33; data[11] = invProj.M43;
            data[12] = invProj.M14; data[13] = invProj.M24; data[14] = invProj.M34; data[15] = invProj.M44;

            GL.BufferSubData(BufferTarget.UniformBuffer, IntPtr.Zero, sizeof(float) * 16, (IntPtr)data);

            data[0] = invView.M11; data[1] = invView.M21; data[2] = invView.M31; data[3] = invView.M41;
            data[4] = invView.M12; data[5] = invView.M22; data[6] = invView.M32; data[7] = invView.M42;
            data[8] = invView.M13; data[9] = invView.M23; data[10] = invView.M33; data[11] = invView.M43;
            data[12] = invView.M14; data[13] = invView.M24; data[14] = invView.M34; data[15] = invView.M44;

            GL.BufferSubData(BufferTarget.UniformBuffer, (IntPtr)(sizeof(float) * 16), sizeof(float) * 16, (IntPtr)data);

            data[0] = _camera.Position.X;
            data[1] = _camera.Position.Y;
            data[2] = _camera.Position.Z;
            data[3] = 0.0f;

            GL.BufferSubData(BufferTarget.UniformBuffer, (IntPtr)(sizeof(float) * 32), sizeof(float) * 4, (IntPtr)data);

            {
                Vector3 dir = _lightDirection;
                float len = (float)System.Math.Sqrt(dir.X * dir.X + dir.Y * dir.Y + dir.Z * dir.Z);
                if (len > 0.0001f)
                {
                    dir = new Vector3(dir.X / len, dir.Y / len, dir.Z / len);
                }
                data[0] = dir.X;
                data[1] = dir.Y;
                data[2] = dir.Z;
                data[3] = 0.0f;

                GL.BufferSubData(BufferTarget.UniformBuffer, (IntPtr)(sizeof(float) * 36), sizeof(float) * 4, (IntPtr)data);

                Vector3 lightColor = _lightColor;
                if (lightColor.X < 0.0001f && lightColor.Y < 0.0001f && lightColor.Z < 0.0001f)
                {
                    lightColor = Vector3.One * 1.0f;
                }
                data[0] = lightColor.X;
                data[1] = lightColor.Y;
                data[2] = lightColor.Z;
                data[3] = 0.0f;

                GL.BufferSubData(BufferTarget.UniformBuffer, (IntPtr)(sizeof(float) * 40), sizeof(float) * 4, (IntPtr)data);
            }
        }

        GL.BindBuffer(BufferTarget.UniformBuffer, 0);
    }

    private void CreateShaders()
    {
        string computeShaderSource = @"
#version 450 core
#define MAX_LIGHTS 32
#define EPSILON 0.0001
#define PI 3.14159265359
#define INF 1e30

layout(local_size_x = 8, local_size_y = 8, local_size_z = 1) in;

layout(binding = 0, rgba32f) restrict uniform image2D ImgOutput;
layout(binding = 1, rgba32f) restrict uniform image2D ImgCurrent;
layout(binding = 2, rgba32f) restrict readonly uniform image2D ImgHistoryIn;
layout(binding = 3, rgba32f) restrict uniform image2D ImgHistoryOut;
layout(binding = 4, rgba32f) restrict readonly uniform image2D ImgMomentsIn;
layout(binding = 5, rgba32f) restrict uniform image2D ImgMomentsOut;
uniform sampler2D DepthTexture;
uniform sampler2D ColorTexture;
uniform sampler2D PrevDepthTexture;
uniform sampler2D NormalTexture;
uniform sampler2D VelocityTexture;

layout(std140, binding = 0) uniform BasicDataUBO
{
    mat4 InvProjection;
    mat4 InvView;
    vec3 ViewPos;
    vec3 LightDirection;
    vec3 LightColor;
} basicDataUBO;

uniform int lightType;
uniform vec3 lightPosition;
uniform float lightRange;
uniform float spotCosAngle;

layout(std430, binding = 1) readonly buffer TriangleBuffer
{
    float triangles[];
};

layout(std430, binding = 2) readonly buffer BVHBuffer
{
    float bvhNodes[];
};

uniform int rayDepth;
uniform int SPP;
uniform int thisRendererFrame;
uniform vec2 screenSize;
uniform int triangleCount;
uniform int bvhNodeCount;
uniform int sceneHash;
uniform int lastSceneHash;
uniform int enableDirectLight;
uniform int enableShadows;
uniform int enableReflections;
uniform int shouldUpdateReflections;
uniform float reflectionDistanceThreshold;
uniform int cameraMovedSignificantly;
uniform int maxAccumulatedSamples;
uniform int resetAccum;
uniform int atrousStepSize;
uniform int hasNormalTexture;
uniform int hasVelocityTexture;
uniform int lightCount;
uniform int lightTypes[MAX_LIGHTS];
uniform vec3 lightDirections[MAX_LIGHTS];
uniform vec3 lightPositions[MAX_LIGHTS];
uniform vec3 lightColors[MAX_LIGHTS];
uniform float lightRanges[MAX_LIGHTS];
uniform float spotCosAngles[MAX_LIGHTS];
uniform float lightCdf[MAX_LIGHTS];
uniform float lightWeights[MAX_LIGHTS];
uniform float lightWeightSum;
uniform int directLightSamples;
uniform float specularProbability;
uniform float fireflyClampMaxLum;
uniform int pass;
uniform mat4 PrevViewProjection;
uniform float Exposure;

uint rndSeed;

struct Ray
{
    vec3 origin;
    vec3 direction;
};

struct HitInfo
{
    bool hit;
    float t;
    vec3 position;
    vec3 normal;
    vec3 albedo;
    float metallic;
    float roughness;
    float specular;
    vec3 emission;
};

struct AABBIntersectResult
{
    bool hit;
    float tMin;
    float tMax;
};

struct TriangleIntersectResult
{
    bool hit;
    float t;
    float u;
    float v;
    vec3 normal;
};

AABBIntersectResult RayAABBIntersect(vec3 rayOrigin, vec3 rayInvDir, vec3 aabbMin, vec3 aabbMax)
{
    AABBIntersectResult result;
    vec3 t1 = (aabbMin - rayOrigin) * rayInvDir;
    vec3 t2 = (aabbMax - rayOrigin) * rayInvDir;
    vec3 tMinVec = min(t1, t2);
    vec3 tMaxVec = max(t1, t2);
    result.tMin = max(max(tMinVec.x, tMinVec.y), tMinVec.z);
    result.tMax = min(min(tMaxVec.x, tMaxVec.y), tMaxVec.z);

    bool insideAABB = rayOrigin.x >= aabbMin.x && rayOrigin.x <= aabbMax.x &&
                       rayOrigin.y >= aabbMin.y && rayOrigin.y <= aabbMax.y &&
                       rayOrigin.z >= aabbMin.z && rayOrigin.z <= aabbMax.z;

    result.hit = result.tMax >= result.tMin && (result.tMax > 0.0 || insideAABB);
    return result;
}

TriangleIntersectResult RayTriangleIntersect(vec3 rayOrigin, vec3 rayDir, vec3 v0, vec3 v1, vec3 v2)
{
    TriangleIntersectResult result;
    result.hit = false;
    result.t = INF;
    result.u = 0.0;
    result.v = 0.0;
    result.normal = vec3(0.0);
    
    vec3 edge1 = v1 - v0;
    vec3 edge2 = v2 - v0;
    vec3 h = cross(rayDir, edge2);
    float a = dot(edge1, h);
    
    if (abs(a) < EPSILON)
        return result;
    
    float f = 1.0 / a;
    vec3 s = rayOrigin - v0;
    float u = f * dot(s, h);
    
    if (u < 0.0 || u > 1.0)
        return result;
    
    vec3 q = cross(s, edge1);
    float v = f * dot(rayDir, q);
    
    if (v < 0.0 || u + v > 1.0)
        return result;
    
    float t = f * dot(edge2, q);
    
    if (t < EPSILON || t > INF)
        return result;
    
    result.t = t;
    result.u = u;
    result.v = v;
    vec3 n = cross(edge1, edge2);
    float len = length(n);
    if (len > EPSILON)
        result.normal = n / len;
    else
        result.normal = vec3(0.0, 1.0, 0.0);
    result.hit = true;
    return result;
}

uint GetPCGHash(inout uint seed)
{
    seed = seed * 747796405u + 2891336453u;
    uint word = ((seed >> ((seed >> 28u) + 4u)) ^ seed) * 277803737u;
    return (word >> 22u) ^ word;
}

float GetRandomFloat01()
{
    return float(GetPCGHash(rndSeed)) / 4294967296.0;
}

float BlueNoise(ivec2 p, int frame)
{
    vec2 pp = vec2(p);
    float f = dot(pp, vec2(0.06711056, 0.00583715)) + float(frame) * 0.0001;
    return fract(52.9829189 * fract(f));
}

vec2 WorldToScreen(vec3 worldPos)
{
    vec4 viewPos = basicDataUBO.InvView * vec4(worldPos, 1.0);
    vec4 clipPos = basicDataUBO.InvProjection * viewPos;
    
    if (abs(clipPos.w) < 0.0001)
        return vec2(-1.0, -1.0);
    
    clipPos.xyz /= clipPos.w;
    return clipPos.xy * 0.5 + 0.5;
}

vec3 ReconstructPosition(vec2 uv, float depth)
{
    vec4 clipPos = vec4(uv * 2.0 - 1.0, depth * 2.0 - 1.0, 1.0);
    vec4 viewPos = basicDataUBO.InvProjection * clipPos;
    
    if (abs(viewPos.w) < 0.0001)
        return vec3(0.0);
    
    viewPos.xyz /= viewPos.w;
    vec4 worldPos4 = basicDataUBO.InvView * vec4(viewPos.xyz, 1.0);
    
    return worldPos4.xyz;
}

vec3 CosineSampleHemisphere(vec3 normal)
{
    float u1 = GetRandomFloat01();
    float u2 = GetRandomFloat01();
    
    float r = sqrt(u1);
    float theta = 2.0 * PI * u2;
    
    float x = r * cos(theta);
    float y = r * sin(theta);
    float z = sqrt(max(0.0, 1.0 - u1));
    
    vec3 tangent = (abs(normal.x) > 0.9) ? vec3(0.0, 1.0, 0.0) : vec3(1.0, 0.0, 0.0);
    vec3 bitangent = cross(normal, tangent);
    if (dot(bitangent, bitangent) < 1e-10)
    {
        tangent = vec3(0.0, 0.0, 1.0);
        bitangent = cross(normal, tangent);
    }
    bitangent = normalize(bitangent);
    tangent = cross(bitangent, normal);
    
    return normalize(tangent * x + bitangent * y + normal * z);
}

HitInfo TraceRay(Ray ray)
{
    HitInfo hit;
    hit.hit = false;
    hit.t = 1e30;
    hit.position = vec3(0.0);
    hit.normal = vec3(0.0, 1.0, 0.0);
    hit.albedo = vec3(1.0);
    hit.metallic = 0.0;
    hit.roughness = 0.5;
    hit.specular = 0.5;
    hit.emission = vec3(0.0);
    
    if (bvhNodeCount == 0 || triangleCount == 0)
        return hit;
    
    if (bvhNodes.length() < 9 || triangles.length() < 27)
        return hit;
    
    vec3 rayDir = normalize(ray.direction);
    const float DIR_EPS = 1e-6;
    vec3 rayInvDir = vec3(
        1.0 / (abs(rayDir.x) > DIR_EPS ? rayDir.x : (rayDir.x >= 0.0 ? DIR_EPS : -DIR_EPS)),
        1.0 / (abs(rayDir.y) > DIR_EPS ? rayDir.y : (rayDir.y >= 0.0 ? DIR_EPS : -DIR_EPS)),
        1.0 / (abs(rayDir.z) > DIR_EPS ? rayDir.z : (rayDir.z >= 0.0 ? DIR_EPS : -DIR_EPS))
    );
    
    int stack[64];
    int stackPtr = 0;
    stack[stackPtr++] = 0;
    
    while (stackPtr > 0 && stackPtr < 64)
    {
        int nodeIndex = stack[--stackPtr];
        if (nodeIndex < 0 || nodeIndex >= bvhNodeCount)
            continue;
            
        int nodeOffset = nodeIndex * 9;
        if (nodeOffset + 8 >= bvhNodes.length())
            continue;
        
        vec3 nodeMin = vec3(bvhNodes[nodeOffset + 0], bvhNodes[nodeOffset + 1], bvhNodes[nodeOffset + 2]);
        vec3 nodeMax = vec3(bvhNodes[nodeOffset + 3], bvhNodes[nodeOffset + 4], bvhNodes[nodeOffset + 5]);
        
        AABBIntersectResult aabbResult = RayAABBIntersect(ray.origin, rayInvDir, nodeMin, nodeMax);
        if (!aabbResult.hit)
            continue;
        
        float closestT = aabbResult.tMin < 0.0 ? 0.0 : aabbResult.tMin;
        if (closestT > hit.t)
            continue;
        
        int leftChild = int(bvhNodes[nodeOffset + 6]);
        int rightChild = int(bvhNodes[nodeOffset + 7]);
        int triIndex = int(bvhNodes[nodeOffset + 8]);
        
        bool isLeaf = (leftChild < 0 && rightChild < 0);
        
        if (isLeaf && triIndex >= 0 && triIndex < triangleCount)
        {
            int triOffset = triIndex * 27;
            if (triOffset + 26 >= triangles.length())
                continue;
                
            vec3 v0 = vec3(triangles[triOffset + 0], triangles[triOffset + 1], triangles[triOffset + 2]);
            vec3 v1 = vec3(triangles[triOffset + 3], triangles[triOffset + 4], triangles[triOffset + 5]);
            vec3 v2 = vec3(triangles[triOffset + 6], triangles[triOffset + 7], triangles[triOffset + 8]);
            
            TriangleIntersectResult triResult = RayTriangleIntersect(ray.origin, ray.direction, v0, v1, v2);
            if (triResult.hit)
            {
                if (triResult.t > 0.0001 && triResult.t < hit.t)
                {
                    hit.hit = true;
                    hit.t = triResult.t;
                    hit.position = ray.origin + ray.direction * triResult.t;
                    
                    vec3 n0 = vec3(triangles[triOffset + 9], triangles[triOffset + 10], triangles[triOffset + 11]);
                    vec3 n1 = vec3(triangles[triOffset + 12], triangles[triOffset + 13], triangles[triOffset + 14]);
                    vec3 n2 = vec3(triangles[triOffset + 15], triangles[triOffset + 16], triangles[triOffset + 17]);
                    
                    float w = 1.0 - triResult.u - triResult.v;
                    vec3 baryNormal = n0 * w + n1 * triResult.u + n2 * triResult.v;
                    hit.normal = normalize(baryNormal);
                    
                    hit.albedo = vec3(triangles[triOffset + 18], triangles[triOffset + 19], triangles[triOffset + 20]);
                    hit.metallic = clamp(triangles[triOffset + 21], 0.0, 1.0);
                    hit.roughness = clamp(triangles[triOffset + 22], 0.02, 1.0);
                    hit.specular = clamp(triangles[triOffset + 23], 0.0, 1.0);
                    hit.emission = vec3(triangles[triOffset + 24], triangles[triOffset + 25], triangles[triOffset + 26]);
                }
            }
        }
        else
        {
            if (rightChild >= 0 && rightChild < bvhNodeCount)
                stack[stackPtr++] = rightChild;
            if (leftChild >= 0 && leftChild < bvhNodeCount)
                stack[stackPtr++] = leftChild;
        }
    }
    
    return hit;
}

bool TraceShadowRay(vec3 origin, vec3 direction, float maxDist)
{
    if (bvhNodeCount == 0 || triangleCount == 0)
        return true;
    
    float distToOrigin = length(origin - basicDataUBO.ViewPos);
    float adaptiveBias = max(0.001, distToOrigin * 0.0001);
    float minDist = adaptiveBias;
    float maxDistCheck = maxDist;
    
    Ray ray;
    ray.origin = origin;
    ray.direction = normalize(direction);
    vec3 rayDir = ray.direction;
    const float DIR_EPS = 1e-6;
    vec3 rayInvDir = vec3(
        1.0 / (abs(rayDir.x) > DIR_EPS ? rayDir.x : (rayDir.x >= 0.0 ? DIR_EPS : -DIR_EPS)),
        1.0 / (abs(rayDir.y) > DIR_EPS ? rayDir.y : (rayDir.y >= 0.0 ? DIR_EPS : -DIR_EPS)),
        1.0 / (abs(rayDir.z) > DIR_EPS ? rayDir.z : (rayDir.z >= 0.0 ? DIR_EPS : -DIR_EPS))
    );
    
    int maxStackDepth = 16;
    int stack[16];
    int stackPtr = 0;
    stack[stackPtr++] = 0;
    
    while (stackPtr > 0 && stackPtr < maxStackDepth)
    {
        int nodeIndex = stack[--stackPtr];
        if (nodeIndex < 0 || nodeIndex >= bvhNodeCount)
            continue;
            
        int nodeOffset = nodeIndex * 9;
        if (nodeOffset + 8 >= bvhNodes.length())
            continue;
        
        vec3 nodeMin = vec3(bvhNodes[nodeOffset + 0], bvhNodes[nodeOffset + 1], bvhNodes[nodeOffset + 2]);
        vec3 nodeMax = vec3(bvhNodes[nodeOffset + 3], bvhNodes[nodeOffset + 4], bvhNodes[nodeOffset + 5]);
        
        AABBIntersectResult aabbResult = RayAABBIntersect(ray.origin, rayInvDir, nodeMin, nodeMax);
        if (!aabbResult.hit)
            continue;
        
        float tMin = max(aabbResult.tMin, minDist);
        float tMax = min(aabbResult.tMax, maxDistCheck);
        
        if (tMin > tMax)
            continue;
        
        if (tMin > maxDistCheck)
            continue;
        
        int leftChild = int(bvhNodes[nodeOffset + 6]);
        int rightChild = int(bvhNodes[nodeOffset + 7]);
        int triIndex = int(bvhNodes[nodeOffset + 8]);
        
        bool isLeaf = (leftChild < 0 && rightChild < 0);
        
        if (isLeaf && triIndex >= 0 && triIndex < triangleCount)
        {
            int triOffset = triIndex * 27;
            if (triOffset + 8 < triangles.length())
            {
                vec3 v0 = vec3(triangles[triOffset + 0], triangles[triOffset + 1], triangles[triOffset + 2]);
                vec3 v1 = vec3(triangles[triOffset + 3], triangles[triOffset + 4], triangles[triOffset + 5]);
                vec3 v2 = vec3(triangles[triOffset + 6], triangles[triOffset + 7], triangles[triOffset + 8]);
                
                TriangleIntersectResult triResult = RayTriangleIntersect(ray.origin, ray.direction, v0, v1, v2);
                if (triResult.hit && triResult.t > minDist && triResult.t < maxDistCheck)
                {
                    return false;
                }
            }
        }
        else
        {
            if (rightChild >= 0 && rightChild < bvhNodeCount)
                stack[stackPtr++] = rightChild;
            if (leftChild >= 0 && leftChild < bvhNodeCount)
                stack[stackPtr++] = leftChild;
        }
    }
    
    return true;
}

vec3 GetSkyColor(vec3 direction)
{
    float horizonFactor = max(direction.y, 0.0);
    vec3 skyColor = mix(vec3(0.02, 0.02, 0.03), vec3(0.35, 0.5, 0.8), horizonFactor);
    return skyColor;
}

vec3 SampleDirectLightU(vec3 position, vec3 normal, float u);

vec3 SampleDirectLight(vec3 position, vec3 normal)
{
    int count = clamp(lightCount, 0, MAX_LIGHTS);
    if (count <= 0)
        return vec3(0.0);

    float u = GetRandomFloat01() * max(lightWeightSum, 1e-6);
    return SampleDirectLightU(position, normal, u);
}

vec3 SampleDirectLightIndex(vec3 position, vec3 normal, int idx)
{
    int count = clamp(lightCount, 0, MAX_LIGHTS);
    if (count <= 0)
        return vec3(0.0);
    if (idx < 0 || idx >= count)
        return vec3(0.0);

    vec3 radiance = lightColors[idx];
    if (dot(radiance, radiance) < 1e-12)
        return vec3(0.0);

    int lt = lightTypes[idx];
    vec3 Ldir;
    float maxDist;

    if (lt == 0)
    {
        Ldir = normalize(-lightDirections[idx]);
        maxDist = 10000.0;
    }
    else
    {
        vec3 toLight = lightPositions[idx] - position;
        float dist = length(toLight);
        if (dist < 0.0001)
            return vec3(0.0);

        float range = max(lightRanges[idx], 0.001);
        if (dist > range)
            return vec3(0.0);

        Ldir = toLight / dist;
        maxDist = dist;

        float dist2 = dist * dist;
        float invDist2 = 1.0 / max(dist2, 1.0);
        float x = dist / range;
        float falloff = clamp(1.0 - x * x, 0.0, 1.0);
        falloff *= falloff;
        float attenuation = falloff * invDist2;
        radiance *= attenuation;

        if (lt == 2)
        {
            float cosTheta = dot(normalize(lightDirections[idx]), normalize(position - lightPositions[idx]));
            float spot = smoothstep(spotCosAngles[idx], min(1.0, spotCosAngles[idx] + 0.05), cosTheta);
            radiance *= spot;
        }
    }

    float NdotL = max(dot(normal, Ldir), 0.0);
    if (NdotL <= 0.0)
        return vec3(0.0);

    if (enableShadows == 0)
        return radiance * NdotL;

    float distToOrigin = length(position - basicDataUBO.ViewPos);
    float adaptiveBias = max(0.001, distToOrigin * 0.0001);
    vec3 shadowRayOrigin = position + normal * adaptiveBias;

    bool visible = TraceShadowRay(shadowRayOrigin, Ldir, maxDist);
    if (!visible)
        return vec3(0.0);

    return radiance * NdotL;
}

vec3 SampleDirectLightU(vec3 position, vec3 normal, float u)
{
    int count = clamp(lightCount, 0, MAX_LIGHTS);
    if (count <= 0)
        return vec3(0.0);
    int idx = 0;
    for (int i = 0; i < count; i++)
    {
        if (u <= lightCdf[i])
        {
            idx = i;
            break;
        }
    }

    float w = max(lightWeights[idx], 0.0);
    if (w <= 0.0)
        return vec3(0.0);
    float pdf = w / max(lightWeightSum, 1e-6);

    vec3 radiance = lightColors[idx];
    if (dot(radiance, radiance) < 1e-12)
        return vec3(0.0);

    int lt = lightTypes[idx];
    vec3 Ldir;
    float maxDist;

    if (lt == 0)
    {
        Ldir = normalize(-lightDirections[idx]);
        maxDist = 10000.0;
    }
    else
    {
        vec3 toLight = lightPositions[idx] - position;
        float dist = length(toLight);
        if (dist < 0.0001)
            return vec3(0.0);

        float range = max(lightRanges[idx], 0.001);
        if (dist > range)
            return vec3(0.0);

        Ldir = toLight / dist;
        maxDist = dist;

        float dist2 = dist * dist;
        float invDist2 = 1.0 / max(dist2, 1.0);
        float x = dist / range;
        float falloff = clamp(1.0 - x * x, 0.0, 1.0);
        falloff *= falloff;
        float attenuation = falloff * invDist2;
        radiance *= attenuation;

        if (lt == 2)
        {
            float cosTheta = dot(normalize(lightDirections[idx]), normalize(position - lightPositions[idx]));
            float spot = smoothstep(spotCosAngles[idx], min(1.0, spotCosAngles[idx] + 0.05), cosTheta);
            radiance *= spot;
        }
    }

    float NdotL = max(dot(normal, Ldir), 0.0);
    if (NdotL <= 0.0)
        return vec3(0.0);

    radiance *= 1.0 / max(pdf, 1e-6);

    if (enableShadows == 0)
        return radiance * NdotL;

    float distToOrigin = length(position - basicDataUBO.ViewPos);
    float adaptiveBias = max(0.001, distToOrigin * 0.0001);
    vec3 shadowRayOrigin = position + normal * adaptiveBias;

    bool visible = TraceShadowRay(shadowRayOrigin, Ldir, maxDist);
    if (!visible)
        return vec3(0.0);

    return radiance * NdotL;
}

float MaxComponent(vec3 v)
{
    return max(max(v.x, v.y), v.z);
}

float Luminance(vec3 v)
{
    return dot(v, vec3(0.299, 0.587, 0.114));
}

vec3 ClampFireflies(vec3 radiance, float referenceLum)
{
    radiance = max(radiance, vec3(0.0));
    float lum = Luminance(radiance);
    float maxLum = max(20.0, referenceLum * 10.0 + 1.0);
    if (lum > maxLum)
        radiance *= maxLum / max(lum, 1e-6);
    return radiance;
}

vec3 ClampMaxLuminance(vec3 radiance, float maxLum)
{
    radiance = max(radiance, vec3(0.0));
    float lum = Luminance(radiance);
    if (lum > maxLum)
        radiance *= maxLum / max(lum, 1e-6);
    return radiance;
}

vec3 ReconstructNormalFromDepth(vec2 uv)
{
    vec2 texel = 1.0 / max(screenSize, vec2(1.0));
    float dC = texture(DepthTexture, uv).r;
    float dR = texture(DepthTexture, uv + vec2(texel.x, 0.0)).r;
    float dU = texture(DepthTexture, uv + vec2(0.0, texel.y)).r;
    if (dC >= 1.0 - EPSILON)
        return vec3(0.0, 1.0, 0.0);
    vec3 pC = ReconstructPosition(uv, dC);
    vec3 pR = ReconstructPosition(uv + vec2(texel.x, 0.0), dR);
    vec3 pU = ReconstructPosition(uv + vec2(0.0, texel.y), dU);
    vec3 n = cross(pR - pC, pU - pC);
    float len2 = dot(n, n);
    if (len2 < 1e-8)
        return vec3(0.0, 1.0, 0.0);
    return normalize(n);
}

vec3 GetNormal(vec2 uv)
{
    if (hasNormalTexture != 0)
    {
        vec3 n = texture(NormalTexture, uv).xyz * 2.0 - 1.0;
        if (dot(n, n) > 0.0001)
            return normalize(n);
    }
    return ReconstructNormalFromDepth(uv);
}

bool ReprojectToPrev(vec3 worldPos, out vec2 prevUv, out float prevDepthProj)
{
    vec4 clip = PrevViewProjection * vec4(worldPos, 1.0);
    if (clip.w <= 1e-6)
    {
        prevUv = vec2(-1.0);
        prevDepthProj = 1.0;
        return false;
    }
    vec3 ndc = clip.xyz / clip.w;
    prevUv = ndc.xy * 0.5 + 0.5;
    prevDepthProj = ndc.z * 0.5 + 0.5;
    return prevUv.x > 0.0 && prevUv.x < 1.0 && prevUv.y > 0.0 && prevUv.y < 1.0;
}

vec3 AtrousFilter(ivec2 imgCoord, int stepSize, vec3 centerNormal, float centerDepth, vec3 centerPos, float sigma)
{
    ivec2 imgSize = imageSize(ImgCurrent);
    vec3 center = imageLoad(ImgCurrent, imgCoord).rgb;
    float centerLum = Luminance(center);
    float sigmaScaled = max(sigma * 2.5, 0.12);
    float shadowBoost = mix(2.0, 1.0, smoothstep(0.0, 0.35, centerLum));
    sigmaScaled *= shadowBoost;

    float kernel[3];
    kernel[0] = 1.0;
    kernel[1] = 2.0;
    kernel[2] = 1.0;

    vec3 sum = vec3(0.0);
    float wsum = 0.0;
    for (int j = -1; j <= 1; j++)
    {
        for (int i = -1; i <= 1; i++)
        {
            ivec2 sc = imgCoord + ivec2(i * stepSize, j * stepSize);
            if (sc.x < 0 || sc.x >= imgSize.x || sc.y < 0 || sc.y >= imgSize.y)
                continue;

            vec2 suv = (vec2(sc) + vec2(0.5)) / vec2(imgSize);
            float sd = texture(DepthTexture, suv).r;
            if (sd >= 1.0 - EPSILON)
                continue;

            vec3 sp = ReconstructPosition(suv, sd);
            vec3 sn = GetNormal(suv);

            vec3 c = imageLoad(ImgCurrent, sc).rgb;

            float spatialW = (kernel[i + 1] * kernel[j + 1]) / 16.0;
            float depthW = exp(-abs(sd - centerDepth) * 180.0);
            float posW = exp(-length(sp - centerPos) * 2.5);
            float normalW = exp(-(1.0 - max(dot(centerNormal, sn), 0.0)) * 60.0);
            float lumW = exp(-abs(Luminance(c) - centerLum) / sigmaScaled);

            float w = spatialW * depthW * posW * normalW * lumW;
            sum += c * w;
            wsum += w;
        }
    }
    if (wsum > 1e-6)
        return sum / wsum;
    return center;
}

vec3 TracePath(Ray ray)
{
    vec3 L = vec3(0.0);
    vec3 throughput = vec3(1.0);

    for (int bounce = 0; bounce < rayDepth; bounce++)
    {
        HitInfo hit = TraceRay(ray);
        if (!hit.hit)
        {
            L += throughput * GetSkyColor(ray.direction);
            break;
        }

        vec3 normal = normalize(hit.normal);
        if (dot(normal, ray.direction) >= -1e-6)
            normal = -normal;
        float distToOrigin = length(hit.position - basicDataUBO.ViewPos);
        float bias = max(0.001, distToOrigin * 0.00005);
        vec3 position = hit.position + normal * bias;

        vec3 albedo = clamp(hit.albedo, vec3(0.0), vec3(0.98));
        float metallic = clamp(hit.metallic, 0.0, 1.0);
        float kd = 1.0 - metallic;

        if (enableDirectLight != 0)
        {
            int dlSpp = clamp(directLightSamples, 1, 8);
            vec3 directSum = vec3(0.0);
            for (int s = 0; s < dlSpp; s++)
            {
                float u = (float(s) + GetRandomFloat01()) / float(dlSpp);
                u *= max(lightWeightSum, 1e-6);
                directSum += SampleDirectLightU(position, normal, u);
            }
            vec3 direct = directSum / float(dlSpp);
            L += throughput * ((albedo * kd) / PI) * direct;
        }

        float pSpec = clamp(specularProbability, 0.0, 1.0) * metallic;
        bool doSpecular = (enableReflections != 0) && (bounce < 2) && (GetRandomFloat01() < pSpec);

        vec3 newDir;
        if (doSpecular)
        {
            vec3 reflDir = reflect(ray.direction, normal);
            newDir = normalize(reflDir);
            vec3 F0 = mix(vec3(0.04), albedo, metallic);
            throughput *= F0;
            throughput /= max(pSpec, 1e-6);
        }
        else
        {
            newDir = CosineSampleHemisphere(normal);
            throughput *= albedo * kd;
            throughput /= max(1.0 - pSpec, 1e-6);
        }

        if (bounce >= 2)
        {
            float p = clamp(MaxComponent(throughput), 0.05, 0.95);
            if (GetRandomFloat01() > p)
                break;
            throughput /= p;
        }

        if (MaxComponent(throughput) < 0.001)
            break;

        ray.origin = position;
        ray.direction = normalize(newDir);
    }

    return ClampMaxLuminance(L, fireflyClampMaxLum);
}

vec3 ACESToneMapping(vec3 color)
{
    const float A = 2.51;
    const float B = 0.03;
    const float C = 2.43;
    const float D = 0.59;
    const float E = 0.14;
    vec3 result = (color * (A * color + B)) / (color * (C * color + D) + E);
    return clamp(result, 0.0, 1.0);
}

void main()
{
    ivec2 imgResultSize = imageSize(ImgCurrent);
    ivec2 imgCoord = ivec2(gl_GlobalInvocationID.xy);
    
    if (imgCoord.x >= imgResultSize.x || imgCoord.y >= imgResultSize.y)
        return;
    
    rndSeed = gl_GlobalInvocationID.x * 1973 + gl_GlobalInvocationID.y * 9277 + thisRendererFrame * 2699 | 1;
    
    vec2 uv = (imgCoord + vec2(0.5)) / imgResultSize;
    float depth = texture(DepthTexture, uv).r;
    vec3 originalColor = texture(ColorTexture, uv).rgb;

    vec3 centerNormal = GetNormal(uv);
    
    vec3 position = ReconstructPosition(uv, depth);
    bool anyMovement = cameraMovedSignificantly != 0;
    bool shouldReset = resetAccum != 0 || thisRendererFrame < 1;
    
    if (depth >= 1.0 - EPSILON)
    {
        if (pass == 0)
        {
            imageStore(ImgCurrent, imgCoord, vec4(originalColor, 1.0));
            return;
        }
        if (pass == 1)
        {
            imageStore(ImgHistoryOut, imgCoord, vec4(originalColor, 0.0));
            imageStore(ImgMomentsOut, imgCoord, vec4(0.0));
            return;
        }
        if (pass == 2)
        {
            imageStore(ImgCurrent, imgCoord, vec4(originalColor, 1.0));
            return;
        }
        if (pass == 3)
        {
            imageStore(ImgOutput, imgCoord, vec4(originalColor, 1.0));
            return;
        }
        return;
    }

    if (pass == 0)
    {
        float distToSurface = length(position - basicDataUBO.ViewPos);
        float adaptiveSPPFactor = 1.0;
        if (!anyMovement)
        {
            adaptiveSPPFactor = 1.0;
        }
        else if (distToSurface < 1.0)
        {
            adaptiveSPPFactor = 0.4;
        }
        else if (distToSurface < 2.0)
        {
            adaptiveSPPFactor = 0.6;
        }
        else if (distToSurface < 4.0)
        {
            adaptiveSPPFactor = 0.8;
        }
        
        vec3 lightDir = normalize(basicDataUBO.LightDirection);
        int actualSPP = max(1, min(SPP, 8));
        int baseSPP = actualSPP;
        int totalSPP = max(1, int(float(baseSPP) * adaptiveSPPFactor));

        if (anyMovement && !shouldReset)
        {
            int mask = (imgCoord.x + imgCoord.y + thisRendererFrame) & 1;
            if (mask == 1)
            {
                vec4 prev = imageLoad(ImgCurrent, imgCoord);
                imageStore(ImgCurrent, imgCoord, prev);
                return;
            }
        }
        
        vec3 sampleRadiance = vec3(0.0);
        for (int i = 0; i < totalSPP; i++)
        {
            vec2 jitter = vec2(
                BlueNoise(imgCoord, thisRendererFrame),
                BlueNoise(imgCoord + ivec2(17, 3), thisRendererFrame)
            ) - 0.5;
            vec2 uvOffset = (imgCoord + vec2(0.5) + jitter) / imgResultSize;
            float d = texture(DepthTexture, uvOffset).r;
            if (d >= 1.0 - EPSILON)
                continue;
            vec3 p = ReconstructPosition(uvOffset, d);
            Ray ray;
            ray.origin = basicDataUBO.ViewPos;
            vec3 rayDir = normalize(p - basicDataUBO.ViewPos);
            ray.direction = rayDir;
            sampleRadiance += TracePath(ray);
        }
        if (totalSPP > 0)
            sampleRadiance /= float(totalSPP);
        sampleRadiance = ClampMaxLuminance(sampleRadiance, fireflyClampMaxLum);
        imageStore(ImgCurrent, imgCoord, vec4(sampleRadiance, float(totalSPP)));
        return;
    }

    if (pass == 1)
    {
        vec4 cur = imageLoad(ImgCurrent, imgCoord);
        vec3 currentRadiance = cur.rgb;
        float currentW = max(cur.a, 1.0);
        currentRadiance = ClampMaxLuminance(currentRadiance, fireflyClampMaxLum);

        vec3 history = vec3(0.0);
        float historyW = 0.0;
        vec2 prevUv;
        float sampledPrevDepth = 1.0;
        bool valid = false;

        if (!shouldReset && cameraMovedSignificantly == 0)
        {
            prevUv = uv;
            valid = true;
            sampledPrevDepth = texture(PrevDepthTexture, prevUv).r;
            float depthThreshold = 0.02 + depth * 0.10;
            if (abs(sampledPrevDepth - depth) > depthThreshold)
                valid = false;
        }

        if (!shouldReset && !valid && hasVelocityTexture != 0)
        {
            vec2 vel = texture(VelocityTexture, uv).xy;
            prevUv = uv - vel;
            valid = prevUv.x > 0.0 && prevUv.x < 1.0 && prevUv.y > 0.0 && prevUv.y < 1.0;
            if (valid)
            {
                sampledPrevDepth = texture(PrevDepthTexture, prevUv).r;
                float depthThreshold = 0.01 + depth * 0.05;
                if (cameraMovedSignificantly != 0)
                    depthThreshold *= 1.5;
                if (abs(sampledPrevDepth - depth) > depthThreshold)
                    valid = false;
            }
        }

        if (!shouldReset && !valid)
        {
            float prevDepthProj;
            valid = ReprojectToPrev(position, prevUv, prevDepthProj);
            if (valid)
            {
                sampledPrevDepth = texture(PrevDepthTexture, prevUv).r;
                float depthThreshold = 0.012 + prevDepthProj * 0.06;
                if (cameraMovedSignificantly != 0)
                    depthThreshold *= 2.0;
                if (abs(sampledPrevDepth - prevDepthProj) > depthThreshold)
                    valid = false;
            }
        }

        vec4 prevMoments = vec4(0.0);
        if (valid)
        {
            ivec2 prevCoord = ivec2(prevUv * vec2(imgResultSize));
            prevCoord = clamp(prevCoord, ivec2(0), imgResultSize - ivec2(1));
            vec4 h = imageLoad(ImgHistoryIn, prevCoord);
            history = h.rgb;
            historyW = h.a;
            prevMoments = imageLoad(ImgMomentsIn, prevCoord);
        }

        vec3 minC = vec3(1e30);
        vec3 maxC = vec3(-1e30);
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                ivec2 sc = imgCoord + ivec2(dx, dy);
                sc = clamp(sc, ivec2(0), imgResultSize - ivec2(1));
                vec3 s = imageLoad(ImgCurrent, sc).rgb;
                minC = min(minC, s);
                maxC = max(maxC, s);
            }
        }
        vec3 expand = (maxC - minC) * 0.05;
        minC -= expand;
        maxC += expand;
        history = clamp(history, minC, maxC);

        float curLum = Luminance(currentRadiance);
        float histLum = Luminance(history);
        history = ClampFireflies(history, curLum);
        if (histLum > max(25.0, curLum * 6.0 + 1.0))
        {
            history *= max(25.0, curLum * 6.0 + 1.0) / max(histLum, 1e-6);
        }

        float m1 = prevMoments.x;
        float m2 = prevMoments.y;
        float variance = max(m2 - m1 * m1, 0.0);

        float baseAlpha = currentW / max(historyW + currentW, currentW);
        float minAlpha = anyMovement ? 0.06 : 0.01;
        float maxAlpha = anyMovement ? 0.22 : 0.08;
        float alpha = clamp(baseAlpha, minAlpha, maxAlpha);

        float lumFactor = clamp(Luminance(currentRadiance), 0.0, 10.0);
        float shadowFactor = 1.0 - smoothstep(0.08, 0.45, lumFactor);
        alpha *= mix(0.35, 1.0, 1.0 - shadowFactor);

        float varianceBoost = clamp(sqrt(variance) / max(lumFactor, 0.15), 0.0, 1.0);
        float alphaHi = anyMovement ? 0.30 : 0.14;
        alpha = mix(alpha, alphaHi, varianceBoost);

        if (!valid)
        {
            history = currentRadiance;
            historyW = 0.0;
            m1 = curLum;
            m2 = curLum * curLum;
            variance = 0.0;
            alpha = 1.0;
        }

        vec3 blended = mix(history, currentRadiance, alpha);
        float newW = min(historyW + currentW, float(maxAccumulatedSamples));

        float lumBlended = Luminance(blended);
        float momentsAlpha = alpha;
        float newM1 = mix(m1, lumBlended, momentsAlpha);
        float newM2 = mix(m2, lumBlended * lumBlended, momentsAlpha);

        imageStore(ImgHistoryOut, imgCoord, vec4(blended, newW));
        imageStore(ImgMomentsOut, imgCoord, vec4(newM1, newM2, 0.0, 0.0));
        imageStore(ImgCurrent, imgCoord, vec4(blended, newW));
        return;
    }

    if (pass == 2)
    {
        vec4 hist = imageLoad(ImgCurrent, imgCoord);
        vec4 mo = imageLoad(ImgMomentsOut, imgCoord);
        float variance = max(mo.y - mo.x * mo.x, 0.0);
        float sigma = sqrt(variance);
        vec3 filtered = AtrousFilter(imgCoord, max(atrousStepSize, 1), centerNormal, depth, position, sigma);
        imageStore(ImgCurrent, imgCoord, vec4(filtered, hist.a));
        return;
    }

    if (pass == 3)
    {
        if (anyMovement)
        {
            vec3 c = imageLoad(ImgCurrent, imgCoord).rgb;
            c = ClampMaxLuminance(c, fireflyClampMaxLum);
            c *= max(Exposure, 0.0);
            vec3 mapped = ACESToneMapping(c);
            mapped = pow(mapped, vec3(1.0 / 2.2));
            mapped += vec3(GetRandomFloat01() - 0.5) * (1.0 / 255.0);
            mapped = clamp(mapped, 0.0, 1.0);
            imageStore(ImgOutput, imgCoord, vec4(mapped, 1.0));
            return;
        }
        vec3 c = imageLoad(ImgCurrent, imgCoord).rgb;
        c = ClampMaxLuminance(c, fireflyClampMaxLum);
        c *= max(Exposure, 0.0);
        vec3 mapped = ACESToneMapping(c);
        mapped = pow(mapped, vec3(1.0 / 2.2));
        imageStore(ImgOutput, imgCoord, vec4(mapped, 1.0));
        return;
    }

    imageStore(ImgOutput, imgCoord, vec4(originalColor, 1.0));
}
";

string traceSource = computeShaderSource.Replace("uniform int pass;", "const int pass = 0;");
string temporalSource = computeShaderSource.Replace("uniform int pass;", "const int pass = 1;");
string atrousSource = computeShaderSource.Replace("uniform int pass;", "const int pass = 2;");
string compositeSource = computeShaderSource.Replace("uniform int pass;", "const int pass = 3;");

_traceShader = new Shader(traceSource);
_temporalShader = new Shader(temporalSource);
_atrousShader = new Shader(atrousSource);
_compositeShader = new Shader(compositeSource);
}

public void ResetRenderer()
{
    _needsFullReset = true;
    _hasPrevViewProjection = false;
}

public override void Apply(uint sourceTexture, uint targetFramebuffer, int width, int height)
{
    if (!Enabled || _traceShader == null || _temporalShader == null || _atrousShader == null || _compositeShader == null || !_settings.Enabled || _camera == null)
        return;

    if (_currentScene != null)
    {
        UpdateScene(_currentScene);
    }

    if (_width != width || _height != height)
    {
        Resize(width, height);
    }

    UpdateBasicDataUBO();
            bool cameraMoved = _cameraMovedSignificantly || _cameraStillFrames < 3;
            int effectiveRayDepth = cameraMoved ? System.Math.Min(System.Math.Max(1, _settings.RayDepth), 2) : _settings.RayDepth;
            int effectiveSpp = cameraMoved ? 1 : System.Math.Clamp(_settings.SamplesPerPixel, 1, 8);

            if (_needsFullReset)
            {
                _frameCount = 0;
                _hasPrevViewProjection = false;

                float[] clearColor = { 0f, 0f, 0f, 0f };
                if (_diffuseAccumTexture != 0)
                    GL.ClearTexImage(_diffuseAccumTexture, 0, PixelFormat.Rgba, PixelType.Float, clearColor);
                if (_diffuseAccumTextureB != 0)
                    GL.ClearTexImage(_diffuseAccumTextureB, 0, PixelFormat.Rgba, PixelType.Float, clearColor);
                if (_diffuseMomentsTexture != 0)
                    GL.ClearTexImage(_diffuseMomentsTexture, 0, PixelFormat.Rgba, PixelType.Float, clearColor);
                if (_diffuseMomentsTextureB != 0)
                    GL.ClearTexImage(_diffuseMomentsTextureB, 0, PixelFormat.Rgba, PixelType.Float, clearColor);
                if (_diffuseCurrentTexture != 0)
                    GL.ClearTexImage(_diffuseCurrentTexture, 0, PixelFormat.Rgba, PixelType.Float, clearColor);

                if (_specularAccumTexture != 0)
                    GL.ClearTexImage(_specularAccumTexture, 0, PixelFormat.Rgba, PixelType.Float, clearColor);
                if (_specularAccumTextureB != 0)
                    GL.ClearTexImage(_specularAccumTextureB, 0, PixelFormat.Rgba, PixelType.Float, clearColor);
                if (_specularMomentsTexture != 0)
                    GL.ClearTexImage(_specularMomentsTexture, 0, PixelFormat.Rgba, PixelType.Float, clearColor);
                if (_specularMomentsTextureB != 0)
                    GL.ClearTexImage(_specularMomentsTextureB, 0, PixelFormat.Rgba, PixelType.Float, clearColor);
                if (_specularCurrentTexture != 0)
                    GL.ClearTexImage(_specularCurrentTexture, 0, PixelFormat.Rgba, PixelType.Float, clearColor);

        if (_albedoTexture != 0)
            GL.ClearTexImage(_albedoTexture, 0, PixelFormat.Rgba, PixelType.Float, clearColor);
        if (_normalRoughnessTexture != 0)
            GL.ClearTexImage(_normalRoughnessTexture, 0, PixelFormat.Rgba, PixelType.Float, clearColor);
        if (_hitDistanceTexture != 0)
            GL.ClearTexImage(_hitDistanceTexture, 0, PixelFormat.Rgba, PixelType.Float, clearColor);
    }

    var validLights = new List<(Light light, float weight)>(_lights.Length);
    for (int i = 0; i < _lights.Length; i++)
    {
        var l = _lights[i];
        if (l == null || !l.Enabled || l.GameObject?.Active != true)
            continue;
        float w = ComputeLightWeight(l);
        if (w <= 0.0f)
            continue;
        validLights.Add((l, w));
    }

    int lightCount = System.Math.Min(validLights.Count, MAX_LIGHTS);
    EnsureLightCdfCapacity(lightCount);

    int[] lightTypes = lightCount > 0 ? new int[lightCount] : Array.Empty<int>();
    float[] lightDirections = lightCount > 0 ? new float[lightCount * 3] : Array.Empty<float>();
    float[] lightPositions = lightCount > 0 ? new float[lightCount * 3] : Array.Empty<float>();
    float[] lightColors = lightCount > 0 ? new float[lightCount * 3] : Array.Empty<float>();
    float[] lightRanges = lightCount > 0 ? new float[lightCount] : Array.Empty<float>();
    float[] spotCosAngles = lightCount > 0 ? new float[lightCount] : Array.Empty<float>();

    float lightWeightSum = 0.0f;
    for (int i = 0; i < lightCount; i++)
    {
        var l = validLights[i].light;
        float w = validLights[i].weight;
        _lightWeights[i] = w;
        lightWeightSum += w;

        lightTypes[i] = (int)l.Type;

        Vector3 dir = l.WorldDirection;
        float dirLen = dir.Length;
        if (dirLen > 0.0001f)
            dir /= dirLen;

        int o3 = i * 3;
        lightDirections[o3 + 0] = dir.X;
        lightDirections[o3 + 1] = dir.Y;
        lightDirections[o3 + 2] = dir.Z;
        lightPositions[o3 + 0] = l.WorldPosition.X;
        lightPositions[o3 + 1] = l.WorldPosition.Y;
        lightPositions[o3 + 2] = l.WorldPosition.Z;
        lightColors[o3 + 0] = l.LightColor.X;
        lightColors[o3 + 1] = l.LightColor.Y;
        lightColors[o3 + 2] = l.LightColor.Z;
        lightRanges[i] = l.Range;
        spotCosAngles[i] = l.SpotCosAngle;
    }

    float cumulative = 0.0f;
    for (int i = 0; i < lightCount; i++)
    {
        cumulative += _lightWeights[i];
        _lightCdf[i] = cumulative;
    }

    uint diffuseHistoryA = _diffuseAccumTexture;
    uint diffuseHistoryB = _diffuseAccumTextureB;
    uint diffuseMomentsA = _diffuseMomentsTexture;
    uint diffuseMomentsB = _diffuseMomentsTextureB;
    uint diffuseHistoryIn = _historyPing ? diffuseHistoryB : diffuseHistoryA;
    uint diffuseHistoryOut = _historyPing ? diffuseHistoryA : diffuseHistoryB;
    uint diffuseMomentsIn = _historyPing ? diffuseMomentsB : diffuseMomentsA;
    uint diffuseMomentsOut = _historyPing ? diffuseMomentsA : diffuseMomentsB;

    uint specularHistoryA = _specularAccumTexture;
    uint specularHistoryB = _specularAccumTextureB;
    uint specularMomentsA = _specularMomentsTexture;
    uint specularMomentsB = _specularMomentsTextureB;
    uint specularHistoryIn = _historyPing ? specularHistoryB : specularHistoryA;
    uint specularHistoryOut = _historyPing ? specularHistoryA : specularHistoryB;
    uint specularMomentsIn = _historyPing ? specularMomentsB : specularMomentsA;
    uint specularMomentsOut = _historyPing ? specularMomentsA : specularMomentsB;

    if (_triangleSSBO != 0)
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 1, _triangleSSBO);
    if (_bvhSSBO != 0)
        GL.BindBufferBase(BufferRangeTarget.ShaderStorageBuffer, 2, _bvhSSBO);

    GL.BindImageTexture(0, _resultTexture, 0, false, 0, TextureAccess.WriteOnly, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(1, _diffuseCurrentTexture, 0, false, 0, TextureAccess.ReadWrite, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(2, diffuseHistoryIn, 0, false, 0, TextureAccess.ReadOnly, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(3, diffuseHistoryOut, 0, false, 0, TextureAccess.ReadWrite, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(4, diffuseMomentsIn, 0, false, 0, TextureAccess.ReadOnly, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(5, diffuseMomentsOut, 0, false, 0, TextureAccess.ReadWrite, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(6, _specularCurrentTexture, 0, false, 0, TextureAccess.ReadWrite, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(7, specularHistoryIn, 0, false, 0, TextureAccess.ReadOnly, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(8, specularHistoryOut, 0, false, 0, TextureAccess.ReadWrite, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(9, specularMomentsIn, 0, false, 0, TextureAccess.ReadOnly, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(10, specularMomentsOut, 0, false, 0, TextureAccess.ReadWrite, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(11, _albedoTexture, 0, false, 0, TextureAccess.WriteOnly, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(12, _normalRoughnessTexture, 0, false, 0, TextureAccess.WriteOnly, (SizedInternalFormat)PixelInternalFormat.Rgba32f);
    GL.BindImageTexture(13, _hitDistanceTexture, 0, false, 0, TextureAccess.WriteOnly, (SizedInternalFormat)PixelInternalFormat.Rgba32f);

    GL.ActiveTexture(TextureUnit.Texture0);
    GL.BindTexture(TextureTarget.Texture2D, _depthTexture);
    GL.ActiveTexture(TextureUnit.Texture1);
    GL.BindTexture(TextureTarget.Texture2D, _colorTexture);
    GL.ActiveTexture(TextureUnit.Texture2);
    GL.BindTexture(TextureTarget.Texture2D, _prevDepthTexture);
    GL.ActiveTexture(TextureUnit.Texture3);
    GL.BindTexture(TextureTarget.Texture2D, _normalTexture);
    GL.ActiveTexture(TextureUnit.Texture4);
    GL.BindTexture(TextureTarget.Texture2D, _velocityTexture);

    void UseAndSetCommon(Shader shader)
    {
        shader.Use();
        shader.SetInt("rayDepth", effectiveRayDepth);
        shader.SetInt("SPP", effectiveSpp);
        shader.SetInt("thisRendererFrame", _frameCount);
        shader.SetVector2("screenSize", new Vector2(_width, _height));
        shader.SetInt("triangleCount", _triangleCount);
        shader.SetInt("bvhNodeCount", _bvhNodeCount);
        shader.SetInt("sceneHash", _sceneHash);
        shader.SetInt("lastSceneHash", _lastSceneHash);
        shader.SetInt("enableDirectLight", _settings.EnableDirectLight ? 1 : 0);
        shader.SetInt("enableShadows", _settings.EnableShadows ? 1 : 0);
        shader.SetInt("enableReflections", _settings.EnableReflections ? 1 : 0);
        shader.SetInt("cameraMovedSignificantly", cameraMoved ? 1 : 0);
        shader.SetInt("maxAccumulatedSamples", System.Math.Max(1, _settings.MaxSamples));
        shader.SetInt("resetAccum", _needsFullReset ? 1 : 0);
        shader.SetFloat("Exposure", 1.0f);

        int effectiveDirectLightSamples = cameraMoved ? 1 : System.Math.Clamp(_settings.DirectLightSamples, 1, 2);
        shader.SetInt("directLightSamples", effectiveDirectLightSamples);
        shader.SetFloat("specularProbability", System.Math.Clamp(_settings.SpecularProbability, 0.0f, 1.0f));
        shader.SetFloat("fireflyClampMaxLum", System.Math.Max(1.0f, _settings.FireflyClampMaxLuminance));

        bool shouldUpdateReflections = (_sceneHash != _lastSceneHash) || _frameCount < 2 || _needsFullReset;
        shader.SetInt("shouldUpdateReflections", shouldUpdateReflections ? 1 : 0);
        shader.SetFloat("reflectionDistanceThreshold", 5.0f);

        shader.SetInt("lightType", _lightType);
        shader.SetVector3("lightPosition", _lightPosition);
        shader.SetFloat("lightRange", _lightRange);
        shader.SetFloat("spotCosAngle", _spotCosAngle);
        shader.SetFloat("lightWeightSum", lightWeightSum);
        shader.SetInt("lightCount", lightCount);

        int GetArrayLoc(string name)
        {
            int loc = shader.GetUniformLocation(name);
            if (loc >= 0)
                return loc;
            return shader.GetUniformLocation(name + "[0]");
        }

        if (lightCount > 0)
        {
            int ltLoc = GetArrayLoc("lightTypes");
            if (ltLoc >= 0) GL.Uniform1(ltLoc, lightCount, lightTypes);
            int ldLoc = GetArrayLoc("lightDirections");
            if (ldLoc >= 0) GL.Uniform3(ldLoc, lightCount, lightDirections);
            int lpLoc = GetArrayLoc("lightPositions");
            if (lpLoc >= 0) GL.Uniform3(lpLoc, lightCount, lightPositions);
            int lcLoc = GetArrayLoc("lightColors");
            if (lcLoc >= 0) GL.Uniform3(lcLoc, lightCount, lightColors);
            int lrLoc = GetArrayLoc("lightRanges");
            if (lrLoc >= 0) GL.Uniform1(lrLoc, lightCount, lightRanges);
            int scLoc = GetArrayLoc("spotCosAngles");
            if (scLoc >= 0) GL.Uniform1(scLoc, lightCount, spotCosAngles);
            int cdfLoc = GetArrayLoc("lightCdf");
            if (cdfLoc >= 0) GL.Uniform1(cdfLoc, lightCount, _lightCdf);
            int lwLoc = GetArrayLoc("lightWeights");
            if (lwLoc >= 0) GL.Uniform1(lwLoc, lightCount, _lightWeights);
        }

        shader.SetMatrix4("PrevViewProjection", _prevViewProjectionMatrix);
        shader.SetInt("hasNormalTexture", _normalTexture != 0 ? 1 : 0);
        shader.SetInt("hasVelocityTexture", _velocityTexture != 0 ? 1 : 0);

        int depthLoc = shader.GetUniformLocation("DepthTexture");
        if (depthLoc >= 0) GL.Uniform1(depthLoc, 0);
        int colorLoc = shader.GetUniformLocation("ColorTexture");
        if (colorLoc >= 0) GL.Uniform1(colorLoc, 1);
        int prevDepthLoc = shader.GetUniformLocation("PrevDepthTexture");
        if (prevDepthLoc >= 0) GL.Uniform1(prevDepthLoc, 2);
        int normalLoc = shader.GetUniformLocation("NormalTexture");
        if (normalLoc >= 0) GL.Uniform1(normalLoc, 3);
        int velLoc = shader.GetUniformLocation("VelocityTexture");
        if (velLoc >= 0) GL.Uniform1(velLoc, 4);
    }

    int groupsX = (_width + LOCAL_SIZE_X - 1) / LOCAL_SIZE_X;
    int groupsY = (_height + LOCAL_SIZE_Y - 1) / LOCAL_SIZE_Y;

    UseAndSetCommon(_traceShader);
    GL.DispatchCompute(groupsX, groupsY, 1);
    GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit | MemoryBarrierFlags.TextureFetchBarrierBit);

    if (!cameraMoved)
    {
        UseAndSetCommon(_temporalShader);
        GL.DispatchCompute(groupsX, groupsY, 1);
        GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit | MemoryBarrierFlags.TextureFetchBarrierBit);
        _historyPing = !_historyPing;

        UseAndSetCommon(_atrousShader);
        _atrousShader.SetInt("atrousStepSize", 1);
        GL.DispatchCompute(groupsX, groupsY, 1);
        GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit | MemoryBarrierFlags.TextureFetchBarrierBit);

        if (_frameCount < 32)
        {
            UseAndSetCommon(_atrousShader);
            _atrousShader.SetInt("atrousStepSize", 2);
            GL.DispatchCompute(groupsX, groupsY, 1);
            GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit | MemoryBarrierFlags.TextureFetchBarrierBit);
        }
    }

    UseAndSetCommon(_compositeShader);
    GL.DispatchCompute(groupsX, groupsY, 1);
    GL.MemoryBarrier(MemoryBarrierFlags.ShaderImageAccessBarrierBit | MemoryBarrierFlags.TextureFetchBarrierBit);

    GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _depthCopyReadFbo);
    GL.FramebufferTexture2D(FramebufferTarget.ReadFramebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, _depthTexture, 0);
    GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _depthCopyDrawFbo);
    GL.FramebufferTexture2D(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, _prevDepthTexture, 0);
    GL.BlitFramebuffer(0, 0, _width, _height, 0, 0, _width, _height, ClearBufferMask.DepthBufferBit, BlitFramebufferFilter.Nearest);
    GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, 0);
    GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, 0);

    _prevViewProjectionMatrix = _camera.ViewProjectionMatrix;
    _hasPrevViewProjection = true;
    _cameraMovedSignificantly = false;
    _frameCount++;
    _needsFullReset = false;
}

public void Resize(int width, int height)
{
    if (_width == width && _height == height)
        return;

    _width = width;
    _height = height;

    GL.BindTexture(TextureTarget.Texture2D, _resultTexture);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _diffuseAccumTexture);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _diffuseAccumTextureB);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _diffuseMomentsTexture);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _diffuseMomentsTextureB);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _diffuseCurrentTexture);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _specularAccumTexture);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _specularAccumTextureB);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _specularMomentsTexture);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _specularMomentsTextureB);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _specularCurrentTexture);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _albedoTexture);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _normalRoughnessTexture);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _hitDistanceTexture);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba32f, _width, _height, 0, PixelFormat.Rgba, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    GL.BindTexture(TextureTarget.Texture2D, _prevDepthTexture);
    GL.TexImage2D(TextureTarget.Texture2D, 0, PixelInternalFormat.DepthComponent32f, _width, _height, 0, PixelFormat.DepthComponent, PixelType.Float, IntPtr.Zero);
    GL.BindTexture(TextureTarget.Texture2D, 0);

    _needsFullReset = true;
    _hasPrevViewProjection = false;
    _historyPing = false;
}

protected override void DisposeEffect(bool disposing)
{
    if (disposing)
    {
        GL.DeleteTexture(_resultTexture);
        GL.DeleteTexture(_diffuseAccumTexture);
        GL.DeleteTexture(_diffuseAccumTextureB);
        GL.DeleteTexture(_diffuseMomentsTexture);
        GL.DeleteTexture(_diffuseMomentsTextureB);
        GL.DeleteTexture(_diffuseCurrentTexture);
        GL.DeleteTexture(_specularAccumTexture);
        GL.DeleteTexture(_specularAccumTextureB);
        GL.DeleteTexture(_specularMomentsTexture);
        GL.DeleteTexture(_specularMomentsTextureB);
        GL.DeleteTexture(_specularCurrentTexture);
        GL.DeleteTexture(_albedoTexture);
        GL.DeleteTexture(_normalRoughnessTexture);
        GL.DeleteTexture(_hitDistanceTexture);
        GL.DeleteTexture(_prevDepthTexture);
        GL.DeleteBuffer(_basicDataUBO);
        GL.DeleteBuffer(_triangleSSBO);
        GL.DeleteBuffer(_bvhSSBO);
        if (_depthCopyReadFbo != 0) GL.DeleteFramebuffer(_depthCopyReadFbo);
        if (_depthCopyDrawFbo != 0) GL.DeleteFramebuffer(_depthCopyDrawFbo);
        _traceShader?.Dispose();
        _temporalShader?.Dispose();
        _atrousShader?.Dispose();
        _compositeShader?.Dispose();
    }
}

private struct Triangle
{
    public Vector3 V0, V1, V2;
    public Vector3 N0, N1, N2;
    public Vector3 Albedo;
    public float Metallic;
    public float Roughness;
    public float Specular;
    public Vector3 Emission;
}

private struct BVHNode
{
    public Vector3 Min;
    public Vector3 Max;
    public int LeftChild;
    public int RightChild;
    public int TriangleIndex;
}
}
