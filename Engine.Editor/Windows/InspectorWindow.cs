using System;
using System.Linq;
using System.Reflection;
using Engine.Core;
using Engine.Math;
using ImGuiNET;

namespace Engine.Editor;

public sealed class InspectorWindow
{
    private readonly EditorApplication _editor;

    public bool Visible { get; set; } = true;

    private GameObject? _lastSelected;
    private System.Numerics.Vector3 _eulerDegreesCache;

    private bool _componentTypesInitialized;
    private readonly System.Collections.Generic.List<Type> _availableComponentTypes = new();
    private string _componentSearchText = string.Empty;

    private sealed record CachedMembers(FieldInfo[] Fields, PropertyInfo[] Properties);
    private static readonly System.Collections.Generic.Dictionary<Type, CachedMembers> _memberCache = new();

    public InspectorWindow(EditorApplication editor)
    {
        _editor = editor;
    }

    public void Render()
    {
        if (!Visible)
            return;

        bool visible = Visible;
        if (ImGui.Begin("Inspector", ref visible))
        {
            Visible = visible;

            var selected = _editor.SelectedObject;
            if (selected == null)
            {
                ImGui.Text("No object selected");
            }
            else
            {
                if (!ReferenceEquals(selected, _lastSelected))
                {
                    _lastSelected = selected;
                    var e = selected.Transform.EulerAngles;
                    _eulerDegreesCache = new System.Numerics.Vector3(
                        e.X * 180.0f / MathF.PI,
                        e.Y * 180.0f / MathF.PI,
                        e.Z * 180.0f / MathF.PI);
                }

                RenderGameObject(selected);
            }
        }
        ImGui.End();
    }

    private void RenderGameObject(GameObject gameObject)
    {
        bool active = gameObject.Active;
        if (ImGui.Checkbox("Active", ref active))
            gameObject.Active = active;

        string name = gameObject.Name;
        if (ImGui.InputText("Name", ref name, 256))
            gameObject.Name = name;

        ImGui.Separator();

        RenderTransform(gameObject.Transform);

        ImGui.Separator();

        var components = gameObject.GetComponents<Component>();
        for (int i = 0; i < components.Length; i++)
        {
            var comp = components[i];
            if (comp is Transform)
                continue;

            ImGui.PushID(i);
            RenderComponent(comp);
            ImGui.PopID();
        }

        ImGui.Separator();
        RenderAddComponent(gameObject);
    }

    private void RenderAddComponent(GameObject gameObject)
    {
        if (ImGui.Button("Add Component"))
        {
            _componentSearchText = string.Empty;
            ImGui.OpenPopup("AddComponentPopup");
        }

        if (!ImGui.BeginPopup("AddComponentPopup"))
            return;

        EnsureComponentTypesInitialized();

        ImGui.SetNextItemWidth(-1);
        ImGui.InputText("##Search", ref _componentSearchText, 256);
        ImGui.Separator();

        string query = _componentSearchText.Trim();
        bool hasQuery = !string.IsNullOrEmpty(query);

        string? currentCategory = null;
        int shown = 0;

        for (int i = 0; i < _availableComponentTypes.Count; i++)
        {
            var type = _availableComponentTypes[i];

            string category = type.Namespace ?? "Components";
            string name = type.Name;

            if (hasQuery)
            {
                if (name.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0 &&
                    category.IndexOf(query, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
            }

            if (!string.Equals(currentCategory, category, StringComparison.Ordinal))
            {
                if (currentCategory != null)
                    ImGui.Separator();
                currentCategory = category;
                ImGui.TextDisabled(category);
            }

            if (ImGui.Selectable(name))
            {
                AddComponentByType(gameObject, type);
                ImGui.CloseCurrentPopup();
            }

            shown++;
        }

        if (shown == 0)
            ImGui.TextDisabled("No components found");

        ImGui.EndPopup();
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

            for (int i = 0; i < types.Length; i++)
            {
                var t = types[i];
                if (t == null)
                    continue;
                if (t.IsAbstract)
                    continue;
                if (t.IsGenericTypeDefinition)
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

    private static void AddComponentByType(GameObject gameObject, Type type)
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
    }

    private void RenderTransform(Transform transform)
    {
        if (!ImGui.CollapsingHeader("Transform", ImGuiTreeNodeFlags.DefaultOpen))
            return;

        var p = transform.Position;
        var position = new System.Numerics.Vector3(p.X, p.Y, p.Z);
        if (ImGui.DragFloat3("Position", ref position, 0.05f))
            transform.Position = new Vector3(position.X, position.Y, position.Z);

        var euler = _eulerDegreesCache;
        if (ImGui.DragFloat3("Rotation", ref euler, 0.5f))
        {
            _eulerDegreesCache = euler;
            transform.EulerAngles = new Vector3(
                euler.X * MathF.PI / 180.0f,
                euler.Y * MathF.PI / 180.0f,
                euler.Z * MathF.PI / 180.0f);
        }

        var s = transform.Scale;
        var scale = new System.Numerics.Vector3(s.X, s.Y, s.Z);
        if (ImGui.DragFloat3("Scale", ref scale, 0.05f))
            transform.Scale = new Vector3(scale.X, scale.Y, scale.Z);
    }

    private static void RenderComponent(Component component)
    {
        if (!ImGui.CollapsingHeader(component.GetType().Name, ImGuiTreeNodeFlags.DefaultOpen))
            return;

        bool enabled = component.Enabled;
        if (ImGui.Checkbox("Enabled", ref enabled))
            component.Enabled = enabled;

        RenderReflectedMembers(component);

        component.RenderInspector();

        if (component.GameObject != null)
        {
            if (ImGui.Button("Remove"))
                component.GameObject.RemoveComponent(component);
        }
    }

    private static void RenderReflectedMembers(Component component)
    {
        Type t = component.GetType();

        if (!_memberCache.TryGetValue(t, out CachedMembers? cached))
        {
            var flags = BindingFlags.Public | BindingFlags.Instance;

            var allFields = t.GetFields(flags);
            var allProps = t.GetProperties(flags);

            var fieldsList = new System.Collections.Generic.List<FieldInfo>(allFields.Length);
            for (int i = 0; i < allFields.Length; i++)
            {
                var f = allFields[i];
                if (f.IsInitOnly)
                    continue;
                if (f.GetCustomAttribute<HideAttribute>() != null || f.GetCustomAttribute<HideInInspectorAttribute>() != null)
                    continue;
                fieldsList.Add(f);
            }

            var propsList = new System.Collections.Generic.List<PropertyInfo>(allProps.Length);
            for (int i = 0; i < allProps.Length; i++)
            {
                var p = allProps[i];
                if (p.DeclaringType == typeof(Component))
                    continue;
                if (!p.CanRead || !p.CanWrite)
                    continue;
                if (p.GetIndexParameters().Length != 0)
                    continue;

                MethodInfo? set = p.SetMethod;
                if (set == null || !set.IsPublic)
                    continue;

                if (p.GetCustomAttribute<HideAttribute>() != null || p.GetCustomAttribute<HideInInspectorAttribute>() != null)
                    continue;

                propsList.Add(p);
            }

            cached = new CachedMembers(fieldsList.ToArray(), propsList.ToArray());
            _memberCache[t] = cached;
        }

        var fields = cached.Fields;
        var props = cached.Properties;

        for (int i = 0; i < fields.Length; i++)
        {
            var f = fields[i];

            RenderHeaderAndSpace(f);

            object? v = f.GetValue(component);
            bool readOnly = f.GetCustomAttribute<ReadOnlyAttribute>() != null;
            if (readOnly)
                ImGui.BeginDisabled();

            if (TryDrawValue(f.Name, f.FieldType, v, f.GetCustomAttribute<RangeAttribute>(), out object? newValue))
                f.SetValue(component, newValue);

            if (readOnly)
                ImGui.EndDisabled();
        }

        for (int i = 0; i < props.Length; i++)
        {
            var p = props[i];
            RenderHeaderAndSpace(p);

            object? v = null;
            try { v = p.GetValue(component); } catch { }

            bool readOnly = p.GetCustomAttribute<ReadOnlyAttribute>() != null;
            if (readOnly)
                ImGui.BeginDisabled();

            if (TryDrawValue(p.Name, p.PropertyType, v, p.GetCustomAttribute<RangeAttribute>(), out object? newValue))
            {
                try { p.SetValue(component, newValue); } catch { }
            }

            if (readOnly)
                ImGui.EndDisabled();
        }
    }

    private static void RenderHeaderAndSpace(MemberInfo member)
    {
        var header = member.GetCustomAttribute<HeaderAttribute>();
        if (header != null && !string.IsNullOrWhiteSpace(header.Text))
            ImGui.TextDisabled(header.Text);

        var space = member.GetCustomAttribute<SpaceAttribute>();
        if (space != null)
            ImGui.Dummy(new System.Numerics.Vector2(0, space.Pixels));
    }

    private static bool TryDrawValue(string label, Type type, object? value, RangeAttribute? range, out object? newValue)
    {
        newValue = value;

        if (type == typeof(bool))
        {
            bool v = value is bool b && b;
            if (ImGui.Checkbox(label, ref v))
            {
                newValue = v;
                return true;
            }
            return false;
        }

        if (type == typeof(int))
        {
            int v = value is int i ? i : 0;
            if (range != null)
            {
                float vf = v;
                if (ImGui.SliderFloat(label, ref vf, range.Min, range.Max))
                {
                    newValue = (int)MathF.Round(vf);
                    return true;
                }
                return false;
            }
            if (ImGui.DragInt(label, ref v))
            {
                newValue = v;
                return true;
            }
            return false;
        }

        if (type == typeof(float))
        {
            float v = value is float f ? f : 0f;
            if (range != null)
            {
                if (ImGui.SliderFloat(label, ref v, range.Min, range.Max))
                {
                    newValue = v;
                    return true;
                }
                return false;
            }
            if (ImGui.DragFloat(label, ref v, 0.05f))
            {
                newValue = v;
                return true;
            }
            return false;
        }

        if (type == typeof(string))
        {
            string v = value as string ?? string.Empty;
            if (ImGui.InputText(label, ref v, 1024))
            {
                newValue = v;
                return true;
            }
            return false;
        }

        if (type.IsEnum)
        {
            Array values = Enum.GetValues(type);
            string[] names = Enum.GetNames(type);

            int current = 0;
            if (value != null)
            {
                try { current = Array.IndexOf(values, value); } catch { current = 0; }
            }

            if (current < 0) current = 0;
            if (ImGui.Combo(label, ref current, names, names.Length))
            {
                newValue = values.GetValue(current);
                return true;
            }
            return false;
        }

        if (type == typeof(Vector2))
        {
            Vector2 v = value is Vector2 vv ? vv : Vector2.Zero;
            var nv = new System.Numerics.Vector2(v.X, v.Y);
            if (ImGui.DragFloat2(label, ref nv, 0.05f))
            {
                newValue = new Vector2(nv.X, nv.Y);
                return true;
            }
            return false;
        }

        if (type == typeof(Vector3))
        {
            Vector3 v = value is Vector3 vv ? vv : Vector3.Zero;
            var nv = new System.Numerics.Vector3(v.X, v.Y, v.Z);
            if (ImGui.DragFloat3(label, ref nv, 0.05f))
            {
                newValue = new Vector3(nv.X, nv.Y, nv.Z);
                return true;
            }
            return false;
        }

        if (type == typeof(Vector4))
        {
            Vector4 v = value is Vector4 vv ? vv : Vector4.Zero;
            var nv = new System.Numerics.Vector4(v.X, v.Y, v.Z, v.W);
            if (ImGui.DragFloat4(label, ref nv, 0.05f))
            {
                newValue = new Vector4(nv.X, nv.Y, nv.Z, nv.W);
                return true;
            }
            return false;
        }

        return false;
    }
}
