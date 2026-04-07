using System;
using ImGuiNET;
using Engine.Core;
using Engine.Math;
using Engine.Graphics;

namespace Engine.Editor;

public sealed class ViewportWindow
{
    private readonly EditorApplication _editor;
    private bool _isHovered;
    private nint _textureId;
    private readonly GizmoRenderer _gizmoRenderer = new();
    private bool _gizmoInitialized;
    private TransformGizmoMode _gizmoMode = TransformGizmoMode.Position;
    private bool _isDraggingGizmo;
    private int _selectedGizmoAxis = -1;
    private int _hoveredGizmoAxis = -1;
    private bool _blockViewportMouse;
    private System.Numerics.Vector2 _viewportImageMin;
    private System.Numerics.Vector2 _viewportImageMax;
    private System.Numerics.Vector2 _dragStartPosition;
    private Vector3 _objectStartWorldPosition;
    private Vector3 _objectStartPosition;
    private Quaternion _objectStartRotation;
    private Vector3 _objectStartScale;
    private Vector3 _dragAxisDirection;
    private Vector3 _dragPlaneNormal;
    private float _dragStartAxisParam;
    private bool _hasDragPlane;
    private Vector3 _rotationBasisU;
    private Vector3 _rotationBasisV;
    private float _rotationStartAngle;
    private bool _hasRotationDrag;
    private const float GizmoArrowLength = 0.8f;
    private const float GizmoRotationRadius = 0.7f;
    private const float GizmoBaseScale = 0.45f;

    private int _lastViewportWidth;
    private int _lastViewportHeight;
    public bool IsHovered => _isHovered;
    public bool IsFocused => ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows);
    public RenderingMode CurrentRenderingMode => RenderingMode.Default;
    public TransformGizmoMode CurrentGizmoMode => _gizmoMode;
    public bool IsDraggingGizmo => _isDraggingGizmo;
    public int HighlightedGizmoAxis => _isDraggingGizmo ? _selectedGizmoAxis : _hoveredGizmoAxis;
    public Transform? GizmoTransform => _editor.SelectedObject?.Transform;

    public ViewportWindow(EditorApplication editor)
    {
        _editor = editor;
    }

    public void SetRenderTargetTexture(nint textureId)
    {
        _textureId = textureId;
    }

    public void Render()
    {
        ImGui.Begin("Viewport");
        _isHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        _blockViewportMouse = false;

        var size = ImGui.GetContentRegionAvail();
        if (size.X > 1 && size.Y > 1)
        {
            int w = global::System.Math.Max(1, (int)size.X);
            int h = global::System.Math.Max(1, (int)size.Y);
            if (w != _lastViewportWidth || h != _lastViewportHeight)
            {
                _lastViewportWidth = w;
                _lastViewportHeight = h;
                _editor.ViewportContentSize = new System.Numerics.Vector2(w, h);
            }
            if (_textureId != 0)
                ImGui.Image(_textureId, size, new System.Numerics.Vector2(0, 1), new System.Numerics.Vector2(1, 0));
            else
                ImGui.Dummy(size);

            _viewportImageMin = ImGui.GetItemRectMin();
            _viewportImageMax = ImGui.GetItemRectMax();

            if (!_gizmoInitialized)
            {
                _gizmoRenderer.Initialize();
                _gizmoInitialized = true;
            }
            HandleGizmoShortcuts();
            RenderGizmoOverlay();
            HandleGizmoInteraction();
        }

        ImGui.End();
    }

    private void HandleGizmoShortcuts()
    {
        if (!_isHovered)
            return;

        if (ImGui.IsKeyPressed(ImGuiKey.W))
            _gizmoMode = TransformGizmoMode.Position;
        if (ImGui.IsKeyPressed(ImGuiKey.E))
            _gizmoMode = TransformGizmoMode.Rotation;
        if (ImGui.IsKeyPressed(ImGuiKey.R))
            _gizmoMode = TransformGizmoMode.Scale;
    }

    private void RenderGizmoOverlay()
    {
        var windowPos = ImGui.GetWindowPos();
        var imageMin = _viewportImageMin;
        var imageMax = _viewportImageMax;

        float buttonSize = 28.0f;
        float buttonSpacing = 4.0f;
        float padding = 12.0f;

        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new System.Numerics.Vector2(0, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new System.Numerics.Vector2(buttonSpacing, 0));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 4.0f);

        var leftPos = new System.Numerics.Vector2(imageMin.X + padding, imageMin.Y + padding);
        ImGui.SetCursorPos(new System.Numerics.Vector2(leftPos.X - windowPos.X, leftPos.Y - windowPos.Y));

        bool isPosition = _gizmoMode == TransformGizmoMode.Position;
        bool isRotation = _gizmoMode == TransformGizmoMode.Rotation;
        bool isScale = _gizmoMode == TransformGizmoMode.Scale;

        if (isPosition)
            ImGui.PushStyleColor(ImGuiCol.Button, new System.Numerics.Vector4(0.26f, 0.59f, 0.98f, 1.0f));
        else
            ImGui.PushStyleColor(ImGuiCol.Button, new System.Numerics.Vector4(0.2f, 0.2f, 0.2f, 0.8f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new System.Numerics.Vector4(0.3f, 0.3f, 0.3f, 0.9f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new System.Numerics.Vector4(0.35f, 0.35f, 0.35f, 1.0f));
        if (ImGui.Button("P", new System.Numerics.Vector2(buttonSize, buttonSize)))
            _gizmoMode = TransformGizmoMode.Position;
        if (ImGui.IsItemHovered() || ImGui.IsItemActive())
            _blockViewportMouse = true;
        ImGui.PopStyleColor(3);

        ImGui.SameLine();
        if (isRotation)
            ImGui.PushStyleColor(ImGuiCol.Button, new System.Numerics.Vector4(0.26f, 0.59f, 0.98f, 1.0f));
        else
            ImGui.PushStyleColor(ImGuiCol.Button, new System.Numerics.Vector4(0.2f, 0.2f, 0.2f, 0.8f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new System.Numerics.Vector4(0.3f, 0.3f, 0.3f, 0.9f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new System.Numerics.Vector4(0.35f, 0.35f, 0.35f, 1.0f));
        if (ImGui.Button("R", new System.Numerics.Vector2(buttonSize, buttonSize)))
            _gizmoMode = TransformGizmoMode.Rotation;
        if (ImGui.IsItemHovered() || ImGui.IsItemActive())
            _blockViewportMouse = true;
        ImGui.PopStyleColor(3);

        ImGui.SameLine();
        if (isScale)
            ImGui.PushStyleColor(ImGuiCol.Button, new System.Numerics.Vector4(0.26f, 0.59f, 0.98f, 1.0f));
        else
            ImGui.PushStyleColor(ImGuiCol.Button, new System.Numerics.Vector4(0.2f, 0.2f, 0.2f, 0.8f));
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, new System.Numerics.Vector4(0.3f, 0.3f, 0.3f, 0.9f));
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, new System.Numerics.Vector4(0.35f, 0.35f, 0.35f, 1.0f));
        if (ImGui.Button("S", new System.Numerics.Vector2(buttonSize, buttonSize)))
            _gizmoMode = TransformGizmoMode.Scale;
        if (ImGui.IsItemHovered() || ImGui.IsItemActive())
            _blockViewportMouse = true;
        ImGui.PopStyleColor(3);

        ImGui.PopStyleVar(3);

        _ = imageMax;
    }

    private void RenderGizmo()
    {
        var transform = GizmoTransform;
        if (transform == null)
            return;

        Camera camera = _editor.GetEditorCamera();
        Matrix4 viewProjection = _editor.GetEditorViewProjection();
        int selectedAxis = HighlightedGizmoAxis;

        if (_gizmoMode == TransformGizmoMode.Position)
            _gizmoRenderer.RenderPositionGizmo(transform, camera, viewProjection, selectedAxis);
        else if (_gizmoMode == TransformGizmoMode.Rotation)
            _gizmoRenderer.RenderRotationGizmo(transform, camera, viewProjection, selectedAxis);
        else
            _gizmoRenderer.RenderScaleGizmo(transform, camera, viewProjection, selectedAxis);
    }

    private void HandleGizmoInteraction()
    {
        if (!_isHovered && !_isDraggingGizmo)
            return;

        if (!_isDraggingGizmo && _blockViewportMouse && (ImGui.IsMouseDown(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Left)))
        {
            _hoveredGizmoAxis = -1;
            return;
        }

        if (Input.GetMouseButton(1) || Input.GetMouseButtonDown(1))
        {
            _isDraggingGizmo = false;
            _selectedGizmoAxis = -1;
            return;
        }

        var camera = _editor.GetEditorCamera();

        var imageMin = _viewportImageMin;
        var imageMax = _viewportImageMax;
        var mousePos = ImGui.GetMousePos();

        bool inside = mousePos.X >= imageMin.X && mousePos.Y >= imageMin.Y && mousePos.X <= imageMax.X && mousePos.Y <= imageMax.Y;
        if (!inside && !_isDraggingGizmo)
        {
            _hoveredGizmoAxis = -1;
            if (ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                _isDraggingGizmo = false;
                _selectedGizmoAxis = -1;
            }
            return;
        }

        ScreenToWorldRay(mousePos, imageMin, imageMax, _editor.GetEditorViewProjection(), out Vector3 rayOrigin, out Vector3 rayDirection);

        bool isMouseDown = ImGui.IsMouseDown(ImGuiMouseButton.Left);
        bool isMouseClicked = ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        bool isMouseReleased = ImGui.IsMouseReleased(ImGuiMouseButton.Left);

        bool hitGizmo = false;

        var selected = _editor.SelectedObject;
        var transform = selected?.Transform;

        if (!_isDraggingGizmo && transform != null)
        {
            if (_gizmoRenderer.RayIntersectsGizmo(rayOrigin, rayDirection, transform, _gizmoMode, camera, out int hoverAxis))
                _hoveredGizmoAxis = hoverAxis;
            else
                _hoveredGizmoAxis = -1;
        }

        if (isMouseClicked)
        {
            if (transform != null && _hoveredGizmoAxis >= 0)
            {
                hitGizmo = true;
                _isDraggingGizmo = true;
                _selectedGizmoAxis = _hoveredGizmoAxis;
                _dragStartPosition = mousePos;
                _objectStartWorldPosition = transform.WorldPosition;
                _objectStartPosition = transform.Position;
                _objectStartRotation = transform.Rotation;
                _objectStartScale = transform.Scale;

                _dragAxisDirection = _selectedGizmoAxis == 0 ? Vector3.Right : (_selectedGizmoAxis == 1 ? Vector3.Up : Vector3.Backward);
                if (_gizmoMode == TransformGizmoMode.Rotation)
                {
                    _hasRotationDrag = TryInitRotationDrag(mousePos, _objectStartWorldPosition, _dragAxisDirection, _editor.GetEditorCamera(), _editor.GetEditorViewProjection(), _viewportImageMin, _viewportImageMax, out _rotationBasisU, out _rotationBasisV, out _rotationStartAngle);
                    _hasDragPlane = false;
                }
                else
                {
                    _hasDragPlane = TryInitAxisDragPlane(mousePos, _objectStartWorldPosition, _dragAxisDirection, _editor.GetEditorCamera(), _editor.GetEditorViewProjection(), _viewportImageMin, _viewportImageMax, out _dragPlaneNormal, out _dragStartAxisParam);
                    _hasRotationDrag = false;
                }
            }
            else
            {
                _isDraggingGizmo = false;
                _selectedGizmoAxis = -1;
            }
        }

        if (_isDraggingGizmo && isMouseDown && transform != null)
        {
            HandleGizmoDrag(transform, mousePos);
        }

        if (isMouseReleased)
        {
            _isDraggingGizmo = false;
            _selectedGizmoAxis = -1;
            _hasDragPlane = false;
            _hasRotationDrag = false;
        }

        if (isMouseClicked && !_isDraggingGizmo && !hitGizmo)
        {
            GameObject? closestObject = null;
            float closestDistance = float.MaxValue;

            var scene = _editor.CurrentScene;
            if (scene != null)
            {
                var renderers = scene.FindObjectsOfType<MeshRenderer>();
                foreach (var r in renderers)
                {
                    if (!r.Enabled || r.GameObject?.Active != true || r.Mesh == null || r.Transform == null)
                        continue;

                    Matrix4 world = r.Transform.WorldMatrix;
                    (Vector3 localMin, Vector3 localMax) = r.Mesh.GetBoundingBox();
                    GetWorldAabb(world, localMin, localMax, out Vector3 worldMin, out Vector3 worldMax);

                    if (RayIntersectsAabb(rayOrigin, rayDirection, worldMin, worldMax, out float t) && t < closestDistance)
                    {
                        closestDistance = t;
                        closestObject = r.GameObject;
                    }
                }
            }

            _editor.SelectedObject = closestObject;
        }
    }

    private static bool RayIntersectsAabb(Vector3 rayOrigin, Vector3 rayDirection, Vector3 aabbMin, Vector3 aabbMax, out float t)
    {
        t = 0;
        float tmin = 0.0f;
        float tmax = float.MaxValue;

        if (!IntersectSlab(rayOrigin.X, rayDirection.X, aabbMin.X, aabbMax.X, ref tmin, ref tmax))
            return false;
        if (!IntersectSlab(rayOrigin.Y, rayDirection.Y, aabbMin.Y, aabbMax.Y, ref tmin, ref tmax))
            return false;
        if (!IntersectSlab(rayOrigin.Z, rayDirection.Z, aabbMin.Z, aabbMax.Z, ref tmin, ref tmax))
            return false;

        t = tmin;
        return tmax >= tmin && tmax >= 0.0f;
    }

    private static bool IntersectSlab(float ro, float rd, float min, float max, ref float tmin, ref float tmax)
    {
        if (MathF.Abs(rd) < 0.000001f)
        {
            return ro >= min && ro <= max;
        }

        float inv = 1.0f / rd;
        float t1 = (min - ro) * inv;
        float t2 = (max - ro) * inv;
        if (t1 > t2)
        {
            float tmp = t1;
            t1 = t2;
            t2 = tmp;
        }

        if (t1 > tmin) tmin = t1;
        if (t2 < tmax) tmax = t2;
        return tmax >= tmin;
    }

    private static void GetWorldAabb(Matrix4 world, Vector3 localMin, Vector3 localMax, out Vector3 worldMin, out Vector3 worldMax)
    {
        Vector3[] corners = new Vector3[8]
        {
            new Vector3(localMin.X, localMin.Y, localMin.Z),
            new Vector3(localMax.X, localMin.Y, localMin.Z),
            new Vector3(localMin.X, localMax.Y, localMin.Z),
            new Vector3(localMax.X, localMax.Y, localMin.Z),
            new Vector3(localMin.X, localMin.Y, localMax.Z),
            new Vector3(localMax.X, localMin.Y, localMax.Z),
            new Vector3(localMin.X, localMax.Y, localMax.Z),
            new Vector3(localMax.X, localMax.Y, localMax.Z)
        };

        worldMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
        worldMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);

        for (int i = 0; i < corners.Length; i++)
        {
            Vector3 c = corners[i];
            Engine.Math.Vector4 w = world * new Engine.Math.Vector4(c.X, c.Y, c.Z, 1.0f);
            Vector3 p = new Vector3(w.X, w.Y, w.Z);
            worldMin = new Vector3(MathF.Min(worldMin.X, p.X), MathF.Min(worldMin.Y, p.Y), MathF.Min(worldMin.Z, p.Z));
            worldMax = new Vector3(MathF.Max(worldMax.X, p.X), MathF.Max(worldMax.Y, p.Y), MathF.Max(worldMax.Z, p.Z));
        }
    }

    private void HandleGizmoDrag(Transform transform, System.Numerics.Vector2 mousePos)
    {
        if (_selectedGizmoAxis < 0)
            return;

        Vector3 objectWorldPos = _objectStartWorldPosition;
        Vector3 axisDirection = _dragAxisDirection;

        var imageMin = _viewportImageMin;
        var imageMax = _viewportImageMax;
        System.Numerics.Vector2 viewportSize = new System.Numerics.Vector2(imageMax.X - imageMin.X, imageMax.Y - imageMin.Y);

        Matrix4 viewProjection = _editor.GetEditorViewProjection();

        float gizmoScale = CalculateGizmoScale(objectWorldPos, _editor.GetEditorCamera());
        float arrowLen = GizmoArrowLength * gizmoScale;
        float rotationRadius = GizmoRotationRadius * gizmoScale;

        if (_gizmoMode == TransformGizmoMode.Position)
        {
            if (!_hasDragPlane)
                return;

            if (!TryGetAxisParamFromMouse(mousePos, objectWorldPos, axisDirection, _dragPlaneNormal, viewProjection, imageMin, imageMax, out float axisParam))
                return;

            float worldMovement = axisParam - _dragStartAxisParam;

            if (transform.Parent == null)
            {
                Vector3 newPosition = _objectStartPosition;
                if (_selectedGizmoAxis == 0)
                    newPosition.X += worldMovement;
                else if (_selectedGizmoAxis == 1)
                    newPosition.Y += worldMovement;
                else
                    newPosition.Z += worldMovement;
                transform.Position = newPosition;
            }
            else
            {
                Vector3 worldMovementVec = axisDirection * worldMovement;
                Matrix4 parentInverse = transform.Parent.WorldMatrix.Inverse();
                Engine.Math.Vector4 localMovement4 = parentInverse * new Engine.Math.Vector4(worldMovementVec.X, worldMovementVec.Y, worldMovementVec.Z, 0);
                Vector3 localMovement = new Vector3(localMovement4.X, localMovement4.Y, localMovement4.Z);
                transform.Position = _objectStartPosition + localMovement;
            }
        }
        else if (_gizmoMode == TransformGizmoMode.Scale)
        {
            if (!_hasDragPlane)
                return;

            if (!TryGetAxisParamFromMouse(mousePos, objectWorldPos, axisDirection, _dragPlaneNormal, viewProjection, imageMin, imageMax, out float axisParam))
                return;

            float delta = axisParam - _dragStartAxisParam;
            float scaleFactor = 1.0f + (delta / MathF.Max(0.0001f, arrowLen));

            Vector3 newScale = _objectStartScale;
            if (_selectedGizmoAxis == 0)
                newScale.X = MathF.Max(0.01f, _objectStartScale.X * scaleFactor);
            else if (_selectedGizmoAxis == 1)
                newScale.Y = MathF.Max(0.01f, _objectStartScale.Y * scaleFactor);
            else
                newScale.Z = MathF.Max(0.01f, _objectStartScale.Z * scaleFactor);

            transform.Scale = newScale;
        }
        else if (_gizmoMode == TransformGizmoMode.Rotation)
        {
            if (!_hasRotationDrag)
                return;

            if (!TryGetRotationAngleFromMouse(mousePos, objectWorldPos, axisDirection, _rotationBasisU, _rotationBasisV, viewProjection, imageMin, imageMax, out float angle))
                return;

            float angleDelta = angle - _rotationStartAngle;
            Quaternion rotationDelta = Quaternion.FromAxisAngle(axisDirection, -angleDelta);
            transform.Rotation = (_objectStartRotation * rotationDelta).Normalized();
        }
    }

    private static bool TryInitRotationDrag(System.Numerics.Vector2 mousePos, Vector3 gizmoOrigin, Vector3 axisDirection, Camera camera, Matrix4 viewProjection, System.Numerics.Vector2 imageMin, System.Numerics.Vector2 imageMax, out Vector3 basisU, out Vector3 basisV, out float startAngle)
    {
        basisU = Vector3.Zero;
        basisV = Vector3.Zero;
        startAngle = 0;

        Vector3 axis = axisDirection.Normalized();
        Vector3 u = Vector3.Cross(axis, camera.Forward);
        if (u.LengthSquared < 0.000001f)
            u = Vector3.Cross(axis, camera.Up);
        if (u.LengthSquared < 0.000001f)
            u = Vector3.Cross(axis, camera.Right);
        if (u.LengthSquared < 0.000001f)
            return false;
        u = u.Normalized();
        Vector3 v = Vector3.Cross(axis, u).Normalized();

        if (!TryGetRotationAngleFromMouse(mousePos, gizmoOrigin, axis, u, v, viewProjection, imageMin, imageMax, out float angle))
            return false;

        basisU = u;
        basisV = v;
        startAngle = angle;
        return true;
    }

    private static bool TryGetRotationAngleFromMouse(System.Numerics.Vector2 mousePos, Vector3 gizmoOrigin, Vector3 axis, Vector3 basisU, Vector3 basisV, Matrix4 viewProjection, System.Numerics.Vector2 imageMin, System.Numerics.Vector2 imageMax, out float angle)
    {
        angle = 0;

        ScreenToWorldRay(mousePos, imageMin, imageMax, viewProjection, out Vector3 ro, out Vector3 rd);
        if (!TryRayPlane(ro, rd, gizmoOrigin, axis, out Vector3 hit))
            return false;

        Vector3 v = hit - gizmoOrigin;
        v -= axis * Vector3.Dot(v, axis);
        if (v.LengthSquared < 0.000001f)
            return false;
        v = v.Normalized();

        float x = Vector3.Dot(v, basisU);
        float y = Vector3.Dot(v, basisV);
        angle = MathF.Atan2(y, x);
        return true;
    }

    private static bool TryInitAxisDragPlane(System.Numerics.Vector2 mousePos, Vector3 gizmoOrigin, Vector3 axisDirection, Camera camera, Matrix4 viewProjection, System.Numerics.Vector2 imageMin, System.Numerics.Vector2 imageMax, out Vector3 planeNormal, out float startAxisParam)
    {
        planeNormal = Vector3.Zero;
        startAxisParam = 0;

        Vector3 fwd = camera.Forward;
        float d = Vector3.Dot(fwd, axisDirection);
        Vector3 n = fwd - axisDirection * d;
        if (n.LengthSquared < 0.000001f)
        {
            Vector3 up = camera.Up;
            d = Vector3.Dot(up, axisDirection);
            n = up - axisDirection * d;
            if (n.LengthSquared < 0.000001f)
            {
                Vector3 right = camera.Right;
                d = Vector3.Dot(right, axisDirection);
                n = right - axisDirection * d;
            }
        }

        if (n.LengthSquared < 0.000001f)
            return false;

        planeNormal = n.Normalized();

        ScreenToWorldRay(mousePos, imageMin, imageMax, viewProjection, out Vector3 ro, out Vector3 rd);
        if (!TryRayPlane(ro, rd, gizmoOrigin, planeNormal, out Vector3 hit))
            return false;

        startAxisParam = Vector3.Dot(hit - gizmoOrigin, axisDirection);
        return true;
    }

    private static bool TryGetAxisParamFromMouse(System.Numerics.Vector2 mousePos, Vector3 gizmoOrigin, Vector3 axisDirection, Vector3 planeNormal, Matrix4 viewProjection, System.Numerics.Vector2 imageMin, System.Numerics.Vector2 imageMax, out float axisParam)
    {
        axisParam = 0;
        ScreenToWorldRay(mousePos, imageMin, imageMax, viewProjection, out Vector3 ro, out Vector3 rd);
        if (!TryRayPlane(ro, rd, gizmoOrigin, planeNormal, out Vector3 hit))
            return false;
        axisParam = Vector3.Dot(hit - gizmoOrigin, axisDirection);
        return true;
    }

    private static bool TryRayPlane(Vector3 rayOrigin, Vector3 rayDir, Vector3 planePoint, Vector3 planeNormal, out Vector3 hit)
    {
        hit = Vector3.Zero;
        float denom = Vector3.Dot(planeNormal, rayDir);
        if (MathF.Abs(denom) < 0.000001f)
            return false;
        float t = Vector3.Dot(planeNormal, (planePoint - rayOrigin)) / denom;
        if (t < 0)
            return false;
        hit = rayOrigin + rayDir * t;
        return true;
    }

    private static void ScreenToWorldRay(System.Numerics.Vector2 mousePos, System.Numerics.Vector2 imageMin, System.Numerics.Vector2 imageMax, Matrix4 viewProjection, out Vector3 rayOrigin, out Vector3 rayDirection)
    {
        float normalizedX = (mousePos.X - imageMin.X) / (imageMax.X - imageMin.X);
        float normalizedY = 1.0f - (mousePos.Y - imageMin.Y) / (imageMax.Y - imageMin.Y);

        float clipX = normalizedX * 2.0f - 1.0f;
        float clipY = normalizedY * 2.0f - 1.0f;

        Engine.Math.Vector4 nearClip = new Engine.Math.Vector4(clipX, clipY, 1.0f, 1.0f);
        Engine.Math.Vector4 farClip = new Engine.Math.Vector4(clipX, clipY, 0.0f, 1.0f);

        Matrix4 invVP = viewProjection.Inverse();
        Engine.Math.Vector4 nearWorld = invVP * nearClip;
        Engine.Math.Vector4 farWorld = invVP * farClip;

        if (MathF.Abs(nearWorld.W) > 0.0001f)
            nearWorld = new Engine.Math.Vector4(nearWorld.X / nearWorld.W, nearWorld.Y / nearWorld.W, nearWorld.Z / nearWorld.W, 1.0f);
        if (MathF.Abs(farWorld.W) > 0.0001f)
            farWorld = new Engine.Math.Vector4(farWorld.X / farWorld.W, farWorld.Y / farWorld.W, farWorld.Z / farWorld.W, 1.0f);

        rayOrigin = new Vector3(nearWorld.X, nearWorld.Y, nearWorld.Z);
        rayDirection = (new Vector3(farWorld.X, farWorld.Y, farWorld.Z) - rayOrigin).Normalized();
    }

    private static Vector3 WorldToScreen(Vector3 worldPos, Matrix4 viewProjection, System.Numerics.Vector2 viewportSize)
    {
        Engine.Math.Vector4 clipPos = viewProjection * new Engine.Math.Vector4(worldPos.X, worldPos.Y, worldPos.Z, 1.0f);
        if (MathF.Abs(clipPos.W) < 0.0001f)
            return Vector3.Zero;

        float ndcX = clipPos.X / clipPos.W;
        float ndcY = clipPos.Y / clipPos.W;

        float screenX = (ndcX + 1.0f) * 0.5f * viewportSize.X;
        float screenY = (1.0f - ndcY) * 0.5f * viewportSize.Y;

        return new Vector3(screenX, screenY, clipPos.Z / clipPos.W);
    }

    private static float CalculateGizmoScale(Vector3 position, Camera camera)
    {
        float distance = Vector3.Distance(camera.Position, position);
        float tanHalfFov = MathF.Tan(camera.FOV * 0.5f);
        float scale = distance * tanHalfFov * GizmoBaseScale;
        return MathF.Max(0.01f, scale);
    }
}

public enum RenderingMode
{
    Default,
    Wireframe,
    ShadedWireframe
}

public enum TransformGizmoMode
{
    Position,
    Rotation,
    Scale
}
