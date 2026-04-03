using System;
using System.Collections.Generic;
using System.Linq;
using ImGuiNET;
using Engine.Core;
using Engine.Graphics;
using Engine.Physics;
using Engine.Math;
using System.Reflection;

namespace Engine.Editor;

public class InspectorWindow
{
    private readonly EditorApplication _editor;
    private System.Numerics.Vector3? _lastEulerAngles;
    private string _componentSearchText = "";
    private readonly byte[] _componentSearchBuffer = new byte[256];

    private bool _componentTypesInitialized;
    private readonly List<Type> _availableComponentTypes = new List<Type>();

    public InspectorWindow(EditorApplication editor)
    {
        _editor = editor;
    }

    private GameObject? _lastSelectedObject;

    public void Render()
    {
        if (ImGui.Begin("Inspector"))
        {
            var selected = _editor.SelectedObject;
            if (selected != _lastSelectedObject)
            {
                _lastEulerAngles = null;
                _lastSelectedObject = selected;
            }
            
            if (selected != null)
            {
                RenderGameObject(selected);
            }
            else
            {
                ImGui.Text("No object selected");
            }
        }
        ImGui.End();
    }

    private void RenderGameObject(GameObject gameObject)
    {
        bool active = gameObject.Active;
        if (ImGui.Checkbox("Active", ref active))
        {
            gameObject.Active = active;
        }

        byte[] nameBuffer = new byte[256];
        int nameLength = gameObject.Name.Length > 255 ? 255 : gameObject.Name.Length;
        System.Text.Encoding.UTF8.GetBytes(gameObject.Name, 0, nameLength, nameBuffer, 0);
        if (ImGui.InputText("Name", nameBuffer, 256))
        {
            int nullIndex = Array.IndexOf(nameBuffer, (byte)0);
            if (nullIndex < 0) nullIndex = 256;
            gameObject.Name = System.Text.Encoding.UTF8.GetString(nameBuffer, 0, nullIndex);
        }

        ImGui.Separator();

        RenderTransform(gameObject.Transform);

        ImGui.Separator();

        var components = gameObject.GetComponents<Component>();
        foreach (var component in components)
        {
            if (component is Transform)
                continue;

            RenderComponent(component);
        }

        ImGui.Separator();

        if (ImGui.Button("Add Component"))
        {
            _componentSearchText = "";
            Array.Clear(_componentSearchBuffer, 0, _componentSearchBuffer.Length);
            ImGui.OpenPopup("AddComponentPopup");
        }

        if (ImGui.BeginPopup("AddComponentPopup"))
        {
            EnsureComponentTypesInitialized();

            ImGui.SetNextItemWidth(-1);
            if (ImGui.InputText("##Search", _componentSearchBuffer, 256))
            {
                int nullIndex = Array.IndexOf(_componentSearchBuffer, (byte)0);
                if (nullIndex < 0) nullIndex = 256;
                _componentSearchText = System.Text.Encoding.UTF8.GetString(_componentSearchBuffer, 0, nullIndex).ToLowerInvariant();
            }

            ImGui.Separator();

            string? currentCategory = null;
            int shown = 0;
            foreach (var type in _availableComponentTypes)
            {
                string category = type.Namespace ?? "Components";
                string name = type.Name;

                bool matches = string.IsNullOrEmpty(_componentSearchText) ||
                               name.ToLowerInvariant().Contains(_componentSearchText) ||
                               category.ToLowerInvariant().Contains(_componentSearchText);
                if (!matches)
                    continue;

                if (currentCategory != category)
                {
                    if (currentCategory != null)
                    {
                        ImGui.Separator();
                    }
                    currentCategory = category;
                    ImGui.TextDisabled(category);
                }

                if (ImGui.MenuItem(name))
                {
                    AddComponentByType(gameObject, type);
                }

                shown++;
            }

            if (shown == 0)
            {
                ImGui.TextDisabled("No components found");
            }

            ImGui.EndPopup();
        }
    }

    private void RenderTransform(Transform transform)
    {
        if (ImGui.CollapsingHeader("Transform", ImGuiTreeNodeFlags.DefaultOpen))
        {
            System.Numerics.Vector3 position = new System.Numerics.Vector3(transform.Position.X, transform.Position.Y, transform.Position.Z);
            if (ImGui.DragFloat3("Position", ref position, 0.1f))
            {
                transform.Position = new Vector3(position.X, position.Y, position.Z);
            }

            Vector3 currentEuler = transform.EulerAngles;
            System.Numerics.Vector3 currentEulerDegrees = new System.Numerics.Vector3(
                currentEuler.X * 180.0f / MathF.PI,
                currentEuler.Y * 180.0f / MathF.PI,
                currentEuler.Z * 180.0f / MathF.PI
            );
            
            if (!_lastEulerAngles.HasValue || _lastSelectedObject != _editor.SelectedObject)
            {
                _lastEulerAngles = currentEulerDegrees;
            }
            
            System.Numerics.Vector3 euler = _lastEulerAngles.Value;
            System.Numerics.Vector3 lastEuler = _lastEulerAngles.Value;
            
            if (MathF.Abs(euler.X - currentEulerDegrees.X) > 0.1f || 
                MathF.Abs(euler.Y - currentEulerDegrees.Y) > 0.1f || 
                MathF.Abs(euler.Z - currentEulerDegrees.Z) > 0.1f)
            {
                _lastEulerAngles = currentEulerDegrees;
                euler = currentEulerDegrees;
                lastEuler = currentEulerDegrees;
            }
            
            if (ImGui.DragFloat3("Rotation", ref euler, 1.0f))
            {
                Quaternion currentRotation = transform.Rotation;
                Vector3 right = transform.Right;
                Vector3 up = transform.Up;
                Vector3 forward = transform.Forward;
                
                System.Numerics.Vector3 newLastEuler = lastEuler;
                
                if (MathF.Abs(euler.X - lastEuler.X) > 0.001f)
                {
                    float deltaX = (euler.X - lastEuler.X) * MathF.PI / 180.0f;
                    currentRotation = currentRotation * Quaternion.FromAxisAngle(right, deltaX);
                    newLastEuler.X = euler.X;
                }
                
                if (MathF.Abs(euler.Y - lastEuler.Y) > 0.001f)
                {
                    float deltaY = (euler.Y - lastEuler.Y) * MathF.PI / 180.0f;
                    currentRotation = currentRotation * Quaternion.FromAxisAngle(up, deltaY);
                    newLastEuler.Y = euler.Y;
                }
                
                if (MathF.Abs(euler.Z - lastEuler.Z) > 0.001f)
                {
                    float deltaZ = (euler.Z - lastEuler.Z) * MathF.PI / 180.0f;
                    currentRotation = currentRotation * Quaternion.FromAxisAngle(forward, deltaZ);
                    newLastEuler.Z = euler.Z;
                }
                
                transform.Rotation = currentRotation.Normalized();
                _lastEulerAngles = newLastEuler;
            }
            else
            {
                _lastEulerAngles = euler;
            }

            System.Numerics.Vector3 scale = new System.Numerics.Vector3(transform.Scale.X, transform.Scale.Y, transform.Scale.Z);
            if (ImGui.DragFloat3("Scale", ref scale, 0.1f))
            {
                transform.Scale = new Vector3(scale.X, scale.Y, scale.Z);
                transform.GameObject?.GetComponent<MeshCollider>()?.RefreshSize(force: true);
            }
        }
    }

    private void RenderComponent(Component component)
    {
        bool enabled = component.Enabled;
        string headerName = $"{component.GetType().Name}##{component.GetHashCode()}";

        if (ImGui.CollapsingHeader(headerName))
        {
            if (ImGui.Checkbox("Enabled", ref enabled))
            {
                component.Enabled = enabled;
            }

            RenderComponentFields(component);

            if (ImGui.Button("Remove"))
            {
                component.GameObject?.RemoveComponent(component);
            }
        }
    }

    private void RenderComponentFields(Component component)
    {
        var type = component.GetType();
        var flags = BindingFlags.Instance | BindingFlags.Public;

        foreach (var field in type.GetFields(flags))
        {
            if (field.IsInitOnly)
                continue;

            if (field.Name == nameof(Component.GameObject) || field.Name == nameof(Component.Transform) || field.Name == nameof(Component.Enabled))
                continue;

            var value = field.GetValue(component);
            if (RenderValue(field.Name, field.FieldType, value, v => field.SetValue(component, v)))
                continue;
        }
    }

    private void EnsureComponentTypesInitialized()
    {
        if (_componentTypesInitialized)
            return;

        _componentTypesInitialized = true;
        _availableComponentTypes.Clear();

        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try
            {
                types = asm.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                types = ex.Types.Where(t => t != null).ToArray()!;
            }
            catch
            {
                continue;
            }

            foreach (var t in types)
            {
                if (t == null)
                    continue;
                if (t.IsAbstract)
                    continue;
                if (!typeof(Component).IsAssignableFrom(t))
                    continue;
                if (t == typeof(Transform))
                    continue;
                if (t.GetConstructor(Type.EmptyTypes) == null)
                    continue;

                _availableComponentTypes.Add(t);
            }
        }

        _availableComponentTypes.Sort(static (a, b) =>
        {
            int cat = string.Compare(a.Namespace, b.Namespace, StringComparison.OrdinalIgnoreCase);
            if (cat != 0)
                return cat;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });
    }

    private void AddComponentByType(GameObject gameObject, Type type)
    {
        object? obj;
        try
        {
            obj = Activator.CreateInstance(type);
        }
        catch
        {
            return;
        }

        if (obj is not Component component)
            return;

        try
        {
            gameObject.AddComponent(component);
        }
        catch
        {
            return;
        }

        if (component is MeshRenderer renderer && _editor.DefaultShader != null)
        {
            renderer.SetDefaultShader(_editor.DefaultShader);
        }
    }

    private bool RenderValue(string name, Type type, object? value, Action<object?> setter)
    {
        if (type == typeof(bool))
        {
            bool v = value is bool b && b;
            if (ImGui.Checkbox(name, ref v))
            {
                setter(v);
            }
            return true;
        }

        if (type == typeof(int))
        {
            int v = value is int i ? i : 0;
            if (ImGui.DragInt(name, ref v))
            {
                setter(v);
            }
            return true;
        }

        if (type == typeof(float))
        {
            float v = value is float f ? f : 0f;
            if (ImGui.DragFloat(name, ref v, 0.1f))
            {
                setter(v);
            }
            return true;
        }

        if (type == typeof(double))
        {
            float v = value is double d ? (float)d : 0f;
            if (ImGui.DragFloat(name, ref v, 0.1f))
            {
                setter((double)v);
            }
            return true;
        }

        if (type == typeof(string))
        {
            string s = value as string ?? string.Empty;
            byte[] buffer = new byte[256];
            int len = s.Length > 255 ? 255 : s.Length;
            System.Text.Encoding.UTF8.GetBytes(s, 0, len, buffer, 0);
            if (ImGui.InputText(name, buffer, (uint)buffer.Length))
            {
                int nullIndex = Array.IndexOf(buffer, (byte)0);
                if (nullIndex < 0) nullIndex = buffer.Length;
                string newValue = System.Text.Encoding.UTF8.GetString(buffer, 0, nullIndex);
                setter(newValue);
            }
            return true;
        }

        if (type == typeof(Vector2))
        {
            Vector2 v = value is Vector2 vv ? vv : Vector2.Zero;
            var nv = new System.Numerics.Vector2(v.X, v.Y);
            if (ImGui.DragFloat2(name, ref nv, 0.1f))
            {
                setter(new Vector2(nv.X, nv.Y));
            }
            return true;
        }

        if (type == typeof(Vector3))
        {
            Vector3 v = value is Vector3 vv ? vv : Vector3.Zero;
            var nv = new System.Numerics.Vector3(v.X, v.Y, v.Z);
            if (ImGui.DragFloat3(name, ref nv, 0.1f))
            {
                setter(new Vector3(nv.X, nv.Y, nv.Z));
            }
            return true;
        }

        if (type == typeof(Vector4))
        {
            Vector4 v = value is Vector4 vv ? vv : Vector4.Zero;
            var nv = new System.Numerics.Vector4(v.X, v.Y, v.Z, v.W);
            if (ImGui.DragFloat4(name, ref nv, 0.1f))
            {
                setter(new Vector4(nv.X, nv.Y, nv.Z, nv.W));
            }
            return true;
        }

        if (type.IsEnum)
        {
            var names = Enum.GetNames(type);
            if (names.Length == 0)
                return true;

            int current = 0;
            if (value != null)
            {
                var idx = Array.IndexOf(names, value.ToString());
                if (idx >= 0)
                    current = idx;
            }

            if (ImGui.Combo(name, ref current, names, names.Length))
            {
                var parsed = Enum.Parse(type, names[current]);
                setter(parsed);
            }
            return true;
        }

        string text = value != null ? value.ToString() ?? string.Empty : "null";
        ImGui.Text($"{name}: {text}");
        return true;
    }
}
