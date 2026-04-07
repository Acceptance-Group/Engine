using Engine.Editor;
using Engine.Core;
using System.Runtime.CompilerServices;

namespace Engine.Editor;

class Program
{
    [ModuleInitializer]
    internal static void BootstrapAll()
    {
        // Initialize macOS MoltenVK support FIRST, before any Vulkan calls
        if (OperatingSystem.IsMacOS())
        {
            MacOSInitializer.Initialize();
        }
        
        ImGuiController.BootstrapNative();
    }

    [STAThread]
    static void Main(string[] args)
    {
        foreach (var arg in args)
        {
            if (arg == "--devmode" || arg == "-devmode")
            {
                Engine.Core.System.DevMode = true;
                break;
            }
        }

        using var editor = new EditorApplication();
        editor.Run();
    }
}
