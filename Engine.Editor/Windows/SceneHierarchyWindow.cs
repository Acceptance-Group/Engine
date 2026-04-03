using System.Linq;
using Engine.Core;
using ImGuiNET;

namespace Engine.Editor;

public sealed class SceneHierarchyWindow
{
    private readonly EditorApplication _editor;

    public bool Visible { get; set; } = true;

    public SceneHierarchyWindow(EditorApplication editor)
    {
        _editor = editor;
    }

    public void Render()
    {
        if (!Visible)
            return;

        bool visible = Visible;
        if (ImGui.Begin("Hierarchy", ref visible))
        {
            Visible = visible;

            var scene = _editor.CurrentScene;
            if (scene != null)
            {
                ImGui.Text($"Scene: {scene.Name}");

                if (ImGui.Button("+"))
                {
                    scene.CreateGameObject("GameObject");
                }

                ImGui.Separator();

                foreach (var gameObject in scene.GameObjects.ToArray())
                {
                    if (gameObject.Transform.Parent != null)
                        continue;
                    RenderGameObject(gameObject);
                }
            }
            else
            {
                ImGui.Text("No scene loaded");
            }
        }
        ImGui.End();
    }

    private void RenderGameObject(GameObject gameObject)
    {
        ImGuiTreeNodeFlags flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.SpanAvailWidth;
        if (_editor.SelectedObject == gameObject)
            flags |= ImGuiTreeNodeFlags.Selected;

        bool hasChildren = gameObject.Transform.Children.Count > 0;
        if (!hasChildren)
            flags |= ImGuiTreeNodeFlags.Leaf;

        bool isOpen = ImGui.TreeNodeEx($"{gameObject.Name}##{gameObject.ID}", flags);

        if (ImGui.IsItemClicked())
        {
            _editor.SelectedObject = gameObject;
        }

        if (ImGui.BeginPopupContextItem())
        {
            if (ImGui.MenuItem("Delete"))
            {
                gameObject.Destroy();
                if (_editor.SelectedObject == gameObject)
                    _editor.SelectedObject = null;
            }
            ImGui.EndPopup();
        }

        if (isOpen)
        {
            foreach (var child in gameObject.Transform.Children.ToArray())
            {
                if (child.GameObject != null)
                    RenderGameObject(child.GameObject);
            }
            ImGui.TreePop();
        }
    }
}
